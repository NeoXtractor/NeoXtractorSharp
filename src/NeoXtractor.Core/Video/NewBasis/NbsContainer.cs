using System.Buffers.Binary;
using System.Text.Json;

namespace NeoXtractor.Core.Video.NewBasis;

/// <summary>
/// NewBasis (.nbs) container: VP9 video frames (first byte XOR 0xB0) plus an
/// optional MP3 track (core/newbasis/nbs.py). Pure parser/writer — playback and
/// export both go through ToIvf() / ToMkv() without any external tool.
/// </summary>
public sealed record NbsAudio(int Channels, int SampleRate, ulong SampleCount, byte[] Mp3)
{
    public double Seconds => SampleRate != 0 ? SampleCount / (double)SampleRate : 0.0;
}

public sealed class NbsVideoData
{
    public required int Width { get; init; }
    public required int Height { get; init; }
    public required int Fps { get; init; }
    public required IReadOnlyList<byte[]> Frames { get; init; }
    public NbsAudio? Audio { get; init; }
    public Dictionary<string, JsonElement> Meta { get; init; } = [];
    public List<string> Warnings { get; init; } = [];

    public int FrameCount => Frames.Count;

    public int DurationMs => (int)(FrameCount * 1000L / (Fps != 0 ? Fps : 30));
}

public static class Nbs
{
    private static uint U32(ReadOnlySpan<byte> data, int offset) =>
        BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(offset, 4));

    private static (int Width, int Height) Vp9KeyframeSize(byte[] frame)
    {
        // Read width/height from a restored VP9 keyframe (profile 0 only).
        if (frame.Length < 9 || (frame[0] >> 4) != 0x8
            || !frame.AsSpan(1, 3).SequenceEqual(new byte[] { 0x49, 0x83, 0x42 }))
        {
            throw new InvalidDataException("not a profile 0 VP9 keyframe");
        }
        var value = 0UL;
        for (var i = 4; i < 9; i++)
        {
            value = (value << 8) | frame[i];
        }
        if (((value >> 37) & 7) == 7)
        {
            throw new InvalidDataException("RGB VP9 is not supported");
        }
        return ((int)((value >> 20) & 0xFFFF) + 1, (int)((value >> 4) & 0xFFFF) + 1);
    }

    private static NbsAudio ParseAudio(ReadOnlySpan<byte> section)
    {
        if (section.Length < 18)
        {
            throw new InvalidDataException("truncated NBS audio header");
        }

        var channels = section[1];
        var sampleRate = U32(section, 2);
        var sampleCount = BinaryPrimitives.ReadUInt64LittleEndian(section.Slice(6, 8));
        var mp3Length = U32(section, 14);
        var payload = section[18..];
        if (sampleRate > int.MaxValue || mp3Length < 2 || mp3Length > payload.Length
            || payload[0] != 0xFF || (payload[1] & 0xE0) != 0xE0)
        {
            throw new InvalidDataException("audio block is malformed (bad header, length or MP3 sync word)");
        }

        return new NbsAudio(channels, (int)sampleRate, sampleCount, payload[..(int)mp3Length].ToArray());
    }

    private static Dictionary<string, JsonElement> ParseMeta(ReadOnlyMemory<byte> section)
    {
        var meta = new Dictionary<string, JsonElement>();
        if (section.Length < 4)
        {
            return meta;
        }

        var length = U32(section.Span, 0);
        if (length > section.Length - 4)
        {
            return meta;
        }

        try
        {
            using var document = JsonDocument.Parse(section.Slice(4, (int)length));
            if (document.RootElement.ValueKind == JsonValueKind.Object)
            {
                foreach (var property in document.RootElement.EnumerateObject())
                {
                    meta[property.Name] = property.Value.Clone();
                }
            }
        }
        catch (JsonException)
        {
            // Optional metadata can be skipped without affecting the media tracks.
        }

        return meta;
    }

    /// <summary>Parse a directory-based .nbs file.</summary>
    /// <exception cref="InvalidDataException">The media data is malformed or uses an unsupported layout.</exception>
    public static NbsVideoData Parse(byte[] data)
    {
        if (data.Length < 3)
        {
            throw new InvalidDataException("file too small to be a .nbs archive");
        }
        if (data[0] <= 1)
        {
            throw new InvalidDataException($"legacy NBS version {data[0]} is not supported");
        }

        var sectionCount = data[2];
        var directoryEnd = 3 + 5 * sectionCount;
        if (sectionCount is < 3 or > 32 || directoryEnd > data.Length)
        {
            throw new InvalidDataException("bad header, not a valid .nbs archive");
        }

        var sections = new Dictionary<int, int>();
        for (var i = 0; i < sectionCount; i++)
        {
            var type = data[3 + 5 * i];
            var offset = U32(data, 4 + 5 * i);
            if (offset < directoryEnd || offset >= data.Length || !sections.TryAdd(type, (int)offset))
            {
                throw new InvalidDataException($"invalid or duplicate NBS section {type}");
            }
        }
        if (!sections.TryGetValue(0, out var baseStart) || !sections.TryGetValue(1, out var keyStart)
            || !sections.TryGetValue(2, out var videoStart))
        {
            throw new InvalidDataException("missing required NBS sections");
        }

        int SectionEnd(int start) =>
            sections.Values.Where(offset => offset > start).DefaultIfEmpty(data.Length).Min();

        var baseInfo = data.AsSpan(baseStart, SectionEnd(baseStart) - baseStart);
        if (baseInfo.Length < 26)
        {
            throw new InvalidDataException("truncated NBS base info");
        }
        var clipCount = baseInfo[0];
        var headerW = U32(baseInfo, 2);
        var headerH = U32(baseInfo, 6);
        var frameCount = U32(baseInfo, 10);
        var headerFps = U32(baseInfo, 14);
        var declaredVideoStart = U32(baseInfo, 18);
        var videoLength = U32(baseInfo, 22);
        var sectionLimit = SectionEnd(videoStart);
        if (videoLength > sectionLimit - videoStart || headerFps > int.MaxValue)
        {
            throw new InvalidDataException("invalid NBS video length or frame rate");
        }

        var warnings = new List<string>();
        if (clipCount != 1)
        {
            warnings.Add($"clip count is {clipCount} (samples use 1), treating as one sequence");
        }
        if (declaredVideoStart != videoStart)
        {
            warnings.Add($"BaseInfo video offset {declaredVideoStart} != section {videoStart}, using section table");
        }

        // A zero size leaves the following directory entry (or EOF) as the read limit.
        var videoEnd = videoLength != 0 ? videoStart + (int)videoLength : sectionLimit;
        if (frameCount == 0 || frameCount > (videoEnd - videoStart) / 5)
        {
            throw new InvalidDataException("invalid NBS frame count");
        }

        var keyInfo = data.AsSpan(keyStart, SectionEnd(keyStart) - keyStart);
        if (keyInfo.Length < 4)
        {
            throw new InvalidDataException("truncated NBS keyframe index");
        }
        var keyCount = U32(keyInfo, 0);
        if (keyCount > 1_000_000 || keyCount > (keyInfo.Length - 4) / 8)
        {
            throw new InvalidDataException("bad keyframe index, not a valid .nbs archive");
        }

        var pos = videoStart;
        var frames = new List<byte[]>();
        var frameStarts = new List<int>();
        for (var i = 0; i < (int)frameCount; i++)
        {
            if (videoEnd - pos < 4)
            {
                throw new InvalidDataException($"frame {i}: video section ends early");
            }
            var size = U32(data, pos);
            if (size == 0 || size > videoEnd - pos - 4)
            {
                throw new InvalidDataException($"frame {i}: bad size field ({size})");
            }

            var frame = data.AsSpan(pos + 4, (int)size).ToArray();
            frame[0] ^= 0xB0;
            if (frame[0] >> 6 != 2)
            {
                throw new InvalidDataException($"frame {i}: restored VP9 frame marker mismatch");
            }
            frames.Add(frame);
            frameStarts.Add(pos);
            pos += 4 + (int)size;
        }
        if (videoLength != 0 && pos != videoEnd)
        {
            throw new InvalidDataException($"video packets end at {pos}, expected {videoEnd}");
        }
        if (sectionLimit < data.Length && pos != sectionLimit)
        {
            warnings.Add($"video data ends at {pos}, next section starts at {sectionLimit}");
        }

        var hit = 0;
        for (var i = 0; i < (int)keyCount; i++)
        {
            var frameNumber = U32(keyInfo, 4 + 8 * i);
            var fileOffset = U32(keyInfo, 8 + 8 * i);
            if (frameNumber < frameStarts.Count && fileOffset == frameStarts[(int)frameNumber])
            {
                hit++;
            }
        }
        if (hit != keyCount)
        {
            warnings.Add($"only {hit}/{keyCount} keyframe index entries point at the indexed frame starts");
        }

        var (width, height) = Vp9KeyframeSize(frames[0]);
        if (width != headerW || height != headerH)
        {
            warnings.Add($"header size {headerW}x{headerH} != bitstream {width}x{height}, using bitstream");
        }

        return new NbsVideoData
        {
            Width = width,
            Height = height,
            Fps = headerFps != 0 ? (int)headerFps : 30,
            Frames = frames,
            Audio = sections.TryGetValue(3, out var audioStart)
                ? ParseAudio(data.AsSpan(audioStart, SectionEnd(audioStart) - audioStart))
                : null,
            Meta = sections.TryGetValue(21, out var metaStart)
                ? ParseMeta(data.AsMemory(metaStart, SectionEnd(metaStart) - metaStart))
                : [],
            Warnings = warnings,
        };
    }

    /// <summary>Serialise frames as an IVF stream (no audio; see NbsAudio.Mp3).</summary>
    public static byte[] ToIvf(NbsVideoData video)
    {
        using var output = new MemoryStream();
        // The Python writer emits a 28-byte header plus 4 zero bytes (32 total)
        // even though the header length field says 32; keep byte-for-byte parity.
        Span<byte> header = stackalloc byte[32];
        header.Clear();
        "DKIF"u8.CopyTo(header);
        BinaryPrimitives.WriteUInt16LittleEndian(header.Slice(4, 2), 0);
        BinaryPrimitives.WriteUInt16LittleEndian(header.Slice(6, 2), 32);
        "VP90"u8.CopyTo(header.Slice(8, 4));
        BinaryPrimitives.WriteUInt16LittleEndian(header.Slice(12, 2), (ushort)video.Width);
        BinaryPrimitives.WriteUInt16LittleEndian(header.Slice(14, 2), (ushort)video.Height);
        BinaryPrimitives.WriteUInt32LittleEndian(header.Slice(16, 4), (uint)video.Fps);  // rate
        BinaryPrimitives.WriteUInt32LittleEndian(header.Slice(20, 4), 1);                // scale
        BinaryPrimitives.WriteUInt32LittleEndian(header.Slice(24, 4), (uint)video.FrameCount);
        output.Write(header);

        Span<byte> frameHeader = stackalloc byte[12];
        for (var i = 0; i < video.Frames.Count; i++)
        {
            var frame = video.Frames[i];
            BinaryPrimitives.WriteUInt32LittleEndian(frameHeader.Slice(0, 4), (uint)frame.Length);
            BinaryPrimitives.WriteUInt64LittleEndian(frameHeader.Slice(4, 8), (ulong)i);
            output.Write(frameHeader);
            output.Write(frame);
        }
        return output.ToArray();
    }

    /// <summary>Pack video frames and the optional MP3 track into one Matroska file.</summary>
    public static byte[] ToMkv(NbsVideoData video) =>
        MkvMuxer.BuildMkv(
            video.Frames,
            video.Fps,
            video.Width,
            video.Height,
            video.Audio?.Mp3,
            video.Audio?.Channels ?? 0,
            video.Audio?.SampleRate ?? 0);
}
