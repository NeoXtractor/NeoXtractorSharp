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
    private static uint U32(byte[] data, int offset) =>
        BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset, 4));

    private static (int Width, int Height) Vp9KeyframeSize(byte[] frame)
    {
        // Read width/height from a restored VP9 keyframe (profile 0 only).
        if ((frame[0] >> 4) != 0x8 || !frame.AsSpan(1, 3).SequenceEqual(new byte[] { 0x49, 0x83, 0x42 }))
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

    private static (NbsAudio? Audio, Dictionary<string, JsonElement> Meta) ParseAudio(
        byte[] data, IReadOnlyDictionary<int, uint> sections)
    {
        if (!sections.TryGetValue(3, out var section3))
        {
            return (null, []);
        }

        var meta = new Dictionary<string, JsonElement>();
        if (sections.TryGetValue(21, out var pos21))
        {
            var length = (int)U32(data, (int)pos21);
            try
            {
                var json = System.Text.Encoding.UTF8.GetString(
                    data, (int)pos21 + 4, length);
                using var document = JsonDocument.Parse(json);
                foreach (var property in document.RootElement.EnumerateObject())
                {
                    meta[property.Name] = property.Value.Clone();
                }
            }
            catch
            {
                // Metadata is optional; ignore malformed JSON.
            }
        }

        var start = (int)section3;
        var channels = data[start + 1];
        var sampleRate = (int)U32(data, start + 2);
        var sampleCount = BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(start + 6, 8));
        var mp3Length = (int)U32(data, start + 14);
        if (start + 18 + mp3Length > data.Length)
        {
            throw new InvalidDataException("audio block is malformed (bad length or MP3 sync word)");
        }
        var mp3 = data[(start + 18)..(start + 18 + mp3Length)];
        if (mp3.Length != mp3Length || mp3[0] != 0xFF || (mp3[1] & 0xE0) != 0xE0)
        {
            throw new InvalidDataException("audio block is malformed (bad length or MP3 sync word)");
        }
        return (new NbsAudio(channels, sampleRate, sampleCount, mp3), meta);
    }

    /// <summary>Parse a .nbs file. Raises InvalidDataException when malformed.</summary>
    public static NbsVideoData Parse(byte[] data)
    {
        if (data.Length < 64)
        {
            throw new InvalidDataException("file too small to be a .nbs archive");
        }
        var sectionCount = data[2];
        if (sectionCount is < 3 or > 32 || 3 + 5 * sectionCount + 26 > data.Length)
        {
            throw new InvalidDataException("bad header, not a valid .nbs archive");
        }
        var sections = new Dictionary<int, uint>();
        for (var i = 0; i < sectionCount; i++)
        {
            sections[data[3 + 5 * i]] = U32(data, 4 + 5 * i);
        }
        if (!sections.ContainsKey(0) || !sections.ContainsKey(1) || !sections.ContainsKey(2)
            || sections[0] < 3 + 5 * sectionCount)
        {
            throw new InvalidDataException("bad section table, not a valid .nbs archive");
        }

        var warnings = new List<string>();
        var bas = (int)sections[0];
        var clipCount = data[bas];
        var headerValues = new uint[5];
        for (var i = 0; i < 5; i++)
        {
            headerValues[i] = U32(data, bas + 2 + 4 * i);
        }
        var headerW = (int)headerValues[0];
        var headerH = (int)headerValues[1];
        var frameCount = (int)headerValues[2];
        var fps = headerValues[3] != 0 ? (int)headerValues[3] : 30;
        var videoStart = (int)headerValues[4];

        if (clipCount != 1)
        {
            warnings.Add($"clip count is {clipCount} (samples use 1), treating as one sequence");
        }
        if (videoStart != sections[2])
        {
            warnings.Add($"BaseInfo video offset {videoStart} != section {sections[2]}, using section table");
        }

        var key = (int)sections[1];
        var keyCount = (int)U32(data, key);
        if (keyCount is <= 0 or > 1_000_000 || key + 4 + 8L * keyCount > data.Length)
        {
            throw new InvalidDataException("bad keyframe index, not a valid .nbs archive");
        }
        var index = new List<(uint Offset, uint Time)>();
        for (var i = 0; i < keyCount; i++)
        {
            index.Add((U32(data, key + 4 + 8 * i), U32(data, key + 8 + 8 * i)));
        }

        var pos = (int)sections[2];
        var frames = new List<byte[]>(frameCount);
        var starts = new HashSet<int>();
        for (var i = 0; i < frameCount; i++)
        {
            if (pos + 4 > data.Length)
            {
                throw new InvalidDataException($"frame {i}: data ends early");
            }
            var size = (int)U32(data, pos);
            var end = pos + 4 + size;
            if (size == 0 || end > data.Length)
            {
                throw new InvalidDataException($"frame {i}: bad size field ({size})");
            }
            var frame = (byte[])data[(pos + 4)..end].Clone();
            frame[0] ^= 0xB0;
            if (frame[0] >> 6 != 2)
            {
                throw new InvalidDataException($"frame {i}: restored VP9 frame marker mismatch");
            }
            frames.Add(frame);
            starts.Add(pos);
            pos = end;
        }

        // Frames may be followed by further sections (e.g. type 4); the video
        // block ends where the next section starts, not necessarily at section 20.
        var following = sections
            .Where(kv => kv.Key != 2 && kv.Value > (uint)sections[2])
            .Select(kv => (int)kv.Value)
            .ToList();
        if (following.Count > 0 && pos != following.Min())
        {
            warnings.Add($"video data ends at {pos}, next section starts at {following.Min()}");
        }
        var hit = index.Count(e => starts.Contains((int)e.Offset));
        if (hit != index.Count)
        {
            warnings.Add($"only {hit}/{index.Count} keyframe index entries point at frame starts");
        }

        var (width, height) = Vp9KeyframeSize(frames[0]);
        if ((width, height) != (headerW, headerH))
        {
            warnings.Add($"header size {headerW}x{headerH} != bitstream {width}x{height}, using bitstream");
        }

        var (audio, meta) = ParseAudio(data, sections);
        return new NbsVideoData
        {
            Width = width,
            Height = height,
            Fps = fps,
            Frames = frames,
            Audio = audio,
            Meta = meta,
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
