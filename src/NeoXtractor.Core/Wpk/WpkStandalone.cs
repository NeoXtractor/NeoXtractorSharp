using System.Buffers.Binary;
using NeoXtractor.Core.Infrastructure;
using NeoXtractor.Core.Npk;

namespace NeoXtractor.Core.Wpk;

/// <summary>Standalone FKPW WPK scanning helpers (core/wpk/standalone.py).</summary>
public static class WpkStandalone
{
    public static long ReadHeader(Stream file)
    {
        Span<byte> magic = stackalloc byte[4];
        file.ReadExactly(magic);
        if (!magic.SequenceEqual(WpkConstants.WpkMagic))
        {
            throw new InvalidDataException("Not a valid WPKF (.wpk) file");
        }
        var size = file.Length;
        file.Seek(0, SeekOrigin.Begin);
        Log.Info("Archive type: WPKF standalone .wpk");
        Log.Info($"WPK size: {size} bytes");
        return size;
    }

    private const int ScanBlockSize = 64 * 1024;

    private readonly record struct EmbeddedHeader(ulong HashLow, ulong HashHigh, ushort Size, uint PayloadSize);

    public static List<NpkIndex> ScanIndices(Stream file)
    {
        var indices = new List<NpkIndex>();
        const int overlap = WpkConstants.MinEmbeddedHeaderSize - 1;
        var buffer = new byte[ScanBlockSize + overlap];
        var buffered = 0;
        long bufferOffset = 0;
        long previousOffset = -1;
        EmbeddedHeader previousHeader = default;

        while (true)
        {
            var count = file.ReadAtLeast(buffer.AsSpan(buffered, ScanBlockSize), ScanBlockSize, throwOnEndOfStream: false);
            var data = buffer.AsSpan(0, buffered + count);
            var endOfStream = count < ScanBlockSize;
            // Keep a full candidate header available for every marker handled in this block.
            var scanLength = endOfStream ? data.Length : data.Length - overlap;
            var position = 0;

            while (position < scanLength)
            {
                var found = data[position..].IndexOf(WpkConstants.EmbeddedMagic);
                if (found < 0 || position + found >= scanLength)
                {
                    break;
                }

                var localOffset = position + found;
                var offset = bufferOffset + localOffset;
                if (previousOffset >= 0)
                {
                    indices.Add(BuildIndex(previousHeader, previousOffset, offset, indices.Count));
                }
                previousOffset = offset;
                previousHeader = ParseEmbeddedHeader(data[localOffset..]);
                position = localOffset + 1;
            }

            if (endOfStream)
            {
                if (previousOffset >= 0)
                {
                    indices.Add(BuildIndex(previousHeader, previousOffset, bufferOffset + data.Length, indices.Count));
                }
                break;
            }

            data[scanLength..].CopyTo(buffer);
            buffered = overlap;
            bufferOffset += scanLength;
        }

        if (indices.Count == 0)
        {
            Log.Warning("No embedded 1DPW entries found in WPK");
        }
        else
        {
            Log.Info($"Scanned {indices.Count} embedded entries from standalone WPK");
        }
        return indices;
    }

    public static NpkIndex BuildIndexFromEmbeddedHeader(byte[] data, int off, int nextOff, int ordinal)
    {
        var header = data.Length - off >= WpkConstants.MinEmbeddedHeaderSize
            ? ParseEmbeddedHeader(data.AsSpan(off))
            : default;
        return BuildIndex(header, off, nextOff, ordinal);
    }

    private static EmbeddedHeader ParseEmbeddedHeader(ReadOnlySpan<byte> data)
    {
        if (data.Length < WpkConstants.MinEmbeddedHeaderSize)
        {
            return default;
        }

        return new EmbeddedHeader(
            BinaryPrimitives.ReadUInt64LittleEndian(data[0x08..]),
            BinaryPrimitives.ReadUInt64LittleEndian(data[0x10..]),
            BinaryPrimitives.ReadUInt16LittleEndian(data[0x24..]),
            BinaryPrimitives.ReadUInt32LittleEndian(data[0x20..]));
    }

    private static NpkIndex BuildIndex(EmbeddedHeader header, long off, long nextOff, int ordinal)
    {
        if (off < 0 || off > uint.MaxValue)
        {
            throw new InvalidDataException($"Standalone WPK entry offset is outside the supported range: {off}");
        }

        var hdrSize = header.Size;
        var payloadSize = header.PayloadSize;
        long guessedTotal = hdrSize > 0 ? (long)hdrSize + payloadSize : 0;
        var maxPossible = Math.Max(0, nextOff - off);
        if (hdrSize < WpkConstants.MinEmbeddedHeaderSize || hdrSize > maxPossible)
        {
            hdrSize = (ushort)Math.Min(WpkConstants.MinEmbeddedHeaderSize, maxPossible);
        }

        var useGuessedTotal = guessedTotal > 0 && guessedTotal <= maxPossible;
        var totalSize = useGuessedTotal ? guessedTotal : maxPossible;
        if (totalSize > uint.MaxValue)
        {
            throw new InvalidDataException($"Standalone WPK entry size is outside the supported range: {totalSize}");
        }
        if (!useGuessedTotal)
        {
            payloadSize = (uint)(totalSize - hdrSize);
        }

        var hasHash = header.HashLow != 0 || header.HashHigh != 0;
        var hashLow = hasHash ? header.HashLow : (ulong)off;
        var hashHigh = hasHash ? header.HashHigh : (ulong)ordinal;
        Span<byte> rawHash = stackalloc byte[16];
        BinaryPrimitives.WriteUInt64LittleEndian(rawHash, hashLow);
        BinaryPrimitives.WriteUInt64LittleEndian(rawHash[8..], hashHigh);
        var hashHex = Convert.ToHexStringLower(rawHash);
        Log.Debug($"WPK scan record {ordinal}: off=0x{off:X} hdr={hdrSize} payload={payloadSize} total={totalSize} name={hashHex}");

        return new NpkIndex
        {
            FileSignature = hashLow,
            FileOffset = (uint)off,
            FileLength = (uint)totalSize,
            FileOriginalLength = (uint)totalSize,
            Filename = hashHex,
            HdrSize = hdrSize,
            PayloadSize = payloadSize,
            RawHashHex = hashHex,
        };
    }
}
