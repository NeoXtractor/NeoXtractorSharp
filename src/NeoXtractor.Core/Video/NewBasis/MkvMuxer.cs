using System.Buffers.Binary;

namespace NeoXtractor.Core.Video.NewBasis;

/// <summary>
/// Minimal Matroska (.mkv) muxer: VP9 video plus an optional MP3 track
/// (core/newbasis/mkv.py). No ffmpeg: NBS already stores raw VP9 frames and a
/// ready-made MP3 stream, so both can be remuxed without re-encoding.
/// </summary>
public static class MkvMuxer
{
    private static readonly byte[] KeyframeSync = [0x49, 0x83, 0x42];

    // MP3 Layer III tables, indexed by header version bits (3 = MPEG-1, 2 = MPEG-2).
    private static readonly int[][] Bitrates =
    [
        [0, 32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320, 0], // MPEG-1
        [0, 8, 16, 24, 32, 40, 48, 56, 64, 80, 96, 112, 128, 144, 160, 0],    // MPEG-2
    ];

    private static readonly int[][] SampleRates =
    [
        [44100, 48000, 32000],  // MPEG-1
        [22050, 24000, 16000],  // MPEG-2
        [11025, 12000, 8000],   // MPEG-2.5 (version bits = 0)
    ];

    private static int SkipId3V2(byte[] data)
    {
        var pos = 0;
        while (pos + 10 <= data.Length && data.AsSpan(pos, 3).SequenceEqual("ID3"u8))
        {
            var size = ((data[pos + 6] & 0x7F) << 21)
                       | ((data[pos + 7] & 0x7F) << 14)
                       | ((data[pos + 8] & 0x7F) << 7)
                       | (data[pos + 9] & 0x7F);
            pos += 10 + size;
        }
        return pos;
    }

    /// <summary>Split an MP3 stream into Layer III frames as (frame, samples, rate).</summary>
    public static List<(byte[] Frame, int Samples, int Rate)> ParseMp3Frames(byte[] data)
    {
        var frames = new List<(byte[], int, int)>();
        var pos = SkipId3V2(data);
        while (pos + 4 <= data.Length)
        {
            if (data[pos] != 0xFF || (data[pos + 1] & 0xE0) != 0xE0)
            {
                pos++;
                continue;
            }
            var version = (data[pos + 1] >> 3) & 3;
            var layer = (data[pos + 1] >> 1) & 3;
            var bitrateIndex = (data[pos + 2] >> 4) & 0xF;
            var rateIndex = (data[pos + 2] >> 2) & 3;
            var padding = (data[pos + 2] >> 1) & 1;
            if (layer != 1 || version == 1 || bitrateIndex is 0 or 15 || rateIndex == 3)
            {
                pos++;
                continue;
            }
            var bitrate = Bitrates[version == 3 ? 0 : 1][bitrateIndex] * 1000;
            var rate = SampleRates[version == 3 ? 0 : version == 2 ? 1 : 2][rateIndex];
            var samples = version == 3 ? 1152 : 576;
            var size = (version == 3 ? 144 : 72) * bitrate / rate + padding;
            if (size < 4 || pos + size > data.Length)
            {
                break;
            }
            frames.Add((data[pos..(pos + size)], samples, rate));
            pos += size;
        }
        return frames;
    }

    /// <summary>Encode an EBML size as the shortest data size descriptor.</summary>
    private static byte[] SizeVint(long value)
    {
        var length = 0;
        for (var candidate = 1; candidate <= 8; candidate++)
        {
            length = candidate;
            if (value < (1L << (7 * candidate)) - 1)
            {
                break;
            }
        }
        if (length > 8 || value >= (1L << (7 * length)) - 1)
        {
            throw new InvalidDataException("matroska element is too large");
        }
        var data = new byte[length];
        for (var index = length - 1; index > 0; index--)
        {
            data[index] = (byte)(value & 0xFF);
            value >>= 8;
        }
        data[0] = (byte)(value | (uint)(1 << (8 - length)));
        return data;
    }

    private static byte[] Element(byte[] elementId, byte[] payload)
    {
        var size = SizeVint(payload.Length);
        var output = new byte[elementId.Length + size.Length + payload.Length];
        elementId.CopyTo(output, 0);
        size.CopyTo(output, elementId.Length);
        payload.CopyTo(output, elementId.Length + size.Length);
        return output;
    }

    /// <summary>Big-endian minimal-width unsigned integer (Python value.to_bytes).</summary>
    private static byte[] Uint(long value)
    {
        if (value < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(value));
        }
        var count = 0;
        var v = value;
        do
        {
            count++;
            v >>= 8;
        } while (v > 0);
        var result = new byte[Math.Max(1, count)];
        for (var i = 0; i < count; i++)
        {
            result[count - 1 - i] = (byte)(value >> (8 * i) & 0xFF);
        }
        return result;
    }

    private static byte[] ElementUint(byte[] elementId, long value) => Element(elementId, Uint(value));

    private static byte[] ElementFloat64(byte[] elementId, double value) =>
        Element(elementId, BitConverter.GetBytes(value).Reverse().ToArray());

    private static byte[] ElementStr(byte[] elementId, string value) =>
        Element(elementId, System.Text.Encoding.ASCII.GetBytes(value));

    private static byte[] Track(int number, int trackType, string codecId, byte[]? settings = null)
    {
        var payload = new List<byte>();
        payload.AddRange(ElementUint([0xD7], number));
        payload.AddRange(ElementUint([0x73, 0xC5], number)); // TrackUID
        payload.AddRange(ElementUint([0x83], trackType));
        payload.AddRange(ElementStr([0x86], codecId));
        if (settings is not null)
        {
            payload.AddRange(settings);
        }
        return Element([0xAE], payload.ToArray());
    }

    private static byte[] Block(int track, int relative, bool keyframe, byte[] payload)
    {
        var flags = keyframe ? (byte)0x80 : (byte)0x00;
        var header = new byte[4];
        header[0] = (byte)(0x80 | track);
        BinaryPrimitives.WriteInt16BigEndian(header.AsSpan(1, 2), (short)relative);
        header[3] = flags;
        var output = new byte[header.Length + payload.Length];
        header.CopyTo(output, 0);
        payload.CopyTo(output, header.Length);
        return output;
    }

    /// <summary>Remux VP9 frames and an optional MP3 stream into one Matroska file.</summary>
    public static byte[] BuildMkv(
        IReadOnlyList<byte[]> videoFrames,
        int fps,
        int width,
        int height,
        byte[]? mp3 = null,
        int channels = 0,
        int sampleRate = 0)
    {
        if (videoFrames.Count == 0)
        {
            throw new ArgumentException("cannot build a Matroska file without video frames");
        }
        if (fps == 0)
        {
            fps = 30;
        }

        // (timecode, track, keyframe, payload); videos come first for equal times.
        var items = new List<(int Timecode, int Track, bool Keyframe, byte[] Payload)>();
        for (var index = 0; index < videoFrames.Count; index++)
        {
            var frame = videoFrames[index];
            var keyframe = frame.Length >= 4 && frame.AsSpan(1, 3).SequenceEqual(KeyframeSync);
            items.Add(((int)(index * 1000L / fps), 1, keyframe, frame));
        }

        double audioSeconds = 0;
        if (mp3 is not null)
        {
            // 64-bit maths: a few minutes of audio already overflows Int32 once
            // the sample count is scaled to milliseconds.
            long samplesDone = 0;
            foreach (var (frame, samples, frameRate) in ParseMp3Frames(mp3))
            {
                items.Add(((int)(samplesDone * 1000L / frameRate), 2, true, frame));
                samplesDone += samples;
            }
            if (sampleRate != 0)
            {
                audioSeconds = (double)samplesDone / sampleRate;
            }
        }
        // Stable sort so equal timecodes keep video-before-audio insertion order,
        // matching the Python list.sort behaviour.
        items = items.OrderBy(x => x.Timecode).ToList();

        var videoSeconds = videoFrames.Count / (double)fps;
        // Duration is expressed in TimecodeScale units (1 ms), not in seconds.
        var durationMs = Math.Max(videoSeconds, audioSeconds) * 1000;
        var info = Element([0x15, 0x49, 0xA9, 0x66],
        [
            .. ElementUint([0x2A, 0xD7, 0xB1], 1_000_000), // TimecodeScale: 1 ms
            .. ElementStr([0x4D, 0x80], "NeoXtractor"),
            .. ElementStr([0x57, 0x41], "NeoXtractor"),
            .. ElementFloat64([0x44, 0x89], durationMs),
        ]);

        var videoSettings = Element([0xE0],
        [
            .. ElementUint([0xB0], width),
            .. ElementUint([0xBA], height),
        ]);
        var entries = Track(1, 1, "V_VP9", videoSettings);
        if (mp3 is not null)
        {
            var audioSettings = Element([0xE1],
            [
                .. ElementFloat64([0xB5], sampleRate),
                .. ElementUint([0x9F], channels != 0 ? channels : 2),
            ]);
            entries = [.. entries, .. Track(2, 2, "A_MPEG/L3", audioSettings)];
        }
        var tracks = Element([0x16, 0x54, 0xAE, 0x6B], entries);

        // Cluster grouping: at most one second (or 600 blocks) per cluster.
        var clusters = new List<(int Start, List<(int Track, int Relative, bool Keyframe, byte[] Payload)> Blocks)>();
        int? clusterStart = null;
        var clusterBlocks = new List<(int Track, int Relative, bool Keyframe, byte[] Payload)>();
        foreach (var (timecode, track, keyframe, payload) in items)
        {
            if (clusterStart is null || timecode - clusterStart > 1000 || clusterBlocks.Count >= 600)
            {
                if (clusterStart is not null)
                {
                    clusters.Add((clusterStart.Value, clusterBlocks));
                }
                clusterStart = timecode;
                clusterBlocks = [];
            }
            clusterBlocks.Add((track, timecode - clusterStart.Value, keyframe, payload));
        }
        if (clusterStart is not null)
        {
            clusters.Add((clusterStart.Value, clusterBlocks));
        }

        var segment = new List<byte>(info);
        segment.AddRange(tracks);
        var cuePoints = new List<(int Time, int Position)>();
        foreach (var (start, blocks) in clusters)
        {
            cuePoints.Add((start, segment.Count));
            var body = new List<byte>(ElementUint([0xE7], start));
            foreach (var (track, relative, keyframe, payload) in blocks)
            {
                body.AddRange(Element([0xA3], Block(track, relative, keyframe, payload)));
            }
            segment.AddRange(Element([0x1F, 0x43, 0xB6, 0x75], body.ToArray()));
        }

        var cues = new List<byte>();
        foreach (var (cueTime, position) in cuePoints)
        {
            cues.AddRange(Element([0xBB],
            [
                .. ElementUint([0xB3], cueTime),
                .. Element([0xB7],
                [
                    .. ElementUint([0xF7], 1),
                    .. ElementUint([0xF1], position),
                ]),
            ]));
        }
        segment.AddRange(Element([0x1C, 0x53, 0xBB, 0x6B], cues.ToArray()));

        var ebml = Element([0x1A, 0x45, 0xDF, 0xA3],
        [
            .. ElementUint([0x42, 0x86], 1),   // EBMLVersion
            .. ElementUint([0x42, 0xF7], 1),   // EBMLReadVersion
            .. ElementUint([0x42, 0xF2], 4),   // EBMLMaxIDLength
            .. ElementUint([0x42, 0xF3], 8),   // EBMLMaxSizeLength
            .. ElementStr([0x42, 0x82], "matroska"),
            .. ElementUint([0x42, 0x87], 4),   // DocTypeVersion
            .. ElementUint([0x42, 0x85], 2),   // DocTypeReadVersion
        ]);
        return [.. ebml, .. Element([0x18, 0x53, 0x80, 0x67], segment.ToArray())];
    }
}
