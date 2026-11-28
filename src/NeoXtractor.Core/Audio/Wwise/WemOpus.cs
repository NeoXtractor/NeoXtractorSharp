using System.Buffers.Binary;

namespace NeoXtractor.Core.Audio.Wwise;

/// <summary>
/// Wwise Opus WEM handling (WwiseRiffOpus.cs). Wwise Opus WEMs already embed a
/// complete, standards-compliant Ogg Opus bitstream in the RIFF 'data' chunk,
/// so conversion is a pure extraction.
/// </summary>
public static class WemOpus
{
    private static ushort Read16(byte[] data, int offset, bool littleEndian) =>
        littleEndian
            ? BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(offset, 2))
            : BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(offset, 2));

    private static uint Read32(byte[] data, int offset, bool littleEndian) =>
        littleEndian
            ? BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset, 4))
            : BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(offset, 4));

    private static bool ContainsOpusHead(byte[] data, int offset = 0, int count = -1)
    {
        if (count < 0)
        {
            count = data.Length - offset;
        }
        var end = Math.Min(data.Length, offset + count);
        var pos = offset + 27;
        while (pos + 8 <= end)
        {
            if (data.AsSpan(pos, 8).SequenceEqual("OpusHead"u8))
            {
                return true;
            }
            pos++;
        }
        return false;
    }

    /// <summary>Port of WwiseRiffOpus.IsOpusWem: data chunk carries an Ogg Opus stream.</summary>
    public static bool IsOpusWem(byte[]? data)
    {
        try
        {
            if (data is null || data.Length < 48)
            {
                return false;
            }

            bool littleEndian;
            if (data.AsSpan(0, 4).SequenceEqual("RIFF"u8))
            {
                littleEndian = true;
            }
            else if (data.AsSpan(0, 4).SequenceEqual("RIFX"u8))
            {
                littleEndian = false;
            }
            else
            {
                return false;
            }

            var riffSize = (long)Read32(data, 4, littleEndian) + 8;
            if (riffSize > data.Length)
            {
                return false;
            }

            var chunkOffset = 12;
            while (chunkOffset <= riffSize - 8)
            {
                var chunkSize = Read32(data, chunkOffset + 4, littleEndian);
                var fourcc = data.AsSpan(chunkOffset, 4);
                var nextChunk = WemRiffBounds.NextChunk(chunkOffset, chunkSize, riffSize);

                if (fourcc.SequenceEqual("data"u8))
                {
                    var payload = chunkOffset + 8;
                    if (chunkSize < 8)
                    {
                        return false;
                    }
                    if (!data.AsSpan(payload, 4).SequenceEqual("OggS"u8))
                    {
                        return false;
                    }
                    return ContainsOpusHead(data, payload, (int)Math.Min(4096u, chunkSize));
                }

                chunkOffset = nextChunk;
            }
        }
        catch
        {
            return false;
        }

        return false;
    }

    public sealed class WwiseRiffOpusStream
    {
        public byte[] OggData { get; }

        public WwiseRiffOpusStream(byte[] inputData, string name = "")
        {
            Name = name;
            if (inputData.Length == 0 || inputData.Length < 12)
            {
                throw new ParseErrorStr("missing RIFF");
            }

            bool littleEndian;
            if (inputData.AsSpan(0, 4).SequenceEqual("RIFF"u8))
            {
                littleEndian = true;
            }
            else if (inputData.AsSpan(0, 4).SequenceEqual("RIFX"u8))
            {
                littleEndian = false;
            }
            else
            {
                throw new ParseErrorStr("missing RIFF");
            }

            var riffSize = (long)Read32(inputData, 4, littleEndian) + 8;
            if (riffSize > inputData.Length)
            {
                throw new ParseErrorStr("RIFF truncated");
            }

            var fmtOffset = -1;
            var dataOffset = -1;
            var fmtSize = 0L;
            var dataSize = 0L;

            var chunkOffset = 12;
            while (chunkOffset <= riffSize - 8)
            {
                var fourcc = inputData.AsSpan(chunkOffset, 4);
                var chunkSize = Read32(inputData, chunkOffset + 4, littleEndian);

                var nextChunk = WemRiffBounds.NextChunk(chunkOffset, chunkSize, riffSize);
                if (fourcc.SequenceEqual("fmt "u8))
                {
                    fmtOffset = chunkOffset + 8;
                    fmtSize = chunkSize;
                }
                else if (fourcc.SequenceEqual("data"u8))
                {
                    dataOffset = chunkOffset + 8;
                    dataSize = chunkSize;
                }

                chunkOffset = nextChunk;
            }

            if (fmtOffset < 0 || dataOffset < 0 || fmtSize < 16)
            {
                throw new ParseErrorStr("expected fmt, data chunks");
            }

            Channels = Read16(inputData, fmtOffset + 2, littleEndian);
            SampleRate = Read32(inputData, fmtOffset + 4, littleEndian);

            if (dataOffset + dataSize > inputData.Length)
            {
                throw new ParseErrorStr("data chunk truncated");
            }
            if (dataSize < 27 + 8)
            {
                throw new ParseErrorStr("data chunk is not an Ogg Opus stream");
            }

            if (!inputData.AsSpan(dataOffset, 4).SequenceEqual("OggS"u8))
            {
                throw new ParseErrorStr("data chunk is not an Ogg Opus stream");
            }

            OggData = inputData[dataOffset..(int)(dataOffset + dataSize)];

            if (!ContainsOpusHead(OggData))
            {
                throw new ParseErrorStr("Ogg stream is missing OpusHead");
            }
        }

        public string Name { get; }
        public ushort Channels { get; }
        public uint SampleRate { get; }

        public byte[] GetOggData() => OggData;

        public byte[] GenerateOgg() => OggData;
    }

    /// <summary>Return (channels, pre_skip, input_sample_rate) from a BOS page.</summary>
    public static (int Channels, int PreSkip, int InputRate) ParseOpusHead(byte[] oggData)
    {
        var pos = oggData.AsSpan().IndexOf("OpusHead"u8);
        if (pos < 0 || pos + 19 > oggData.Length)
        {
            return (0, 0, 0);
        }
        var channels = oggData[pos + 9];
        var preSkip = BinaryPrimitives.ReadUInt16LittleEndian(oggData.AsSpan(pos + 10, 2));
        var inputRate = BinaryPrimitives.ReadUInt32LittleEndian(oggData.AsSpan(pos + 12, 4));
        return (channels, preSkip, (int)inputRate);
    }

    /// <summary>Best-effort final granule position by walking the Ogg pages.</summary>
    public static ulong LastGranule(byte[] oggData)
    {
        var pos = 0;
        ulong granule = 0;
        var dataLen = oggData.Length;
        while (pos + 27 <= dataLen)
        {
            if (!oggData.AsSpan(pos, 4).SequenceEqual("OggS"u8))
            {
                break;
            }
            var segments = oggData[pos + 26];
            if (pos + 27 + segments > dataLen)
            {
                break;
            }
            var payload = 0;
            for (var i = 0; i < segments; i++)
            {
                payload += oggData[pos + 27 + i];
            }
            var pageEnd = pos + 27 + segments + payload;
            if (pageEnd > dataLen)
            {
                break;
            }
            var pageGranule = BinaryPrimitives.ReadUInt64LittleEndian(oggData.AsSpan(pos + 6, 8));
            if (pageGranule != 0xFFFFFFFFFFFFFFFF)
            {
                granule = pageGranule;
            }
            pos = pageEnd;
        }
        return granule;
    }
}
