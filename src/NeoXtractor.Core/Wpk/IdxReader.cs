using System.Buffers.Binary;
using NeoXtractor.Core.Infrastructure;
using NeoXtractor.Core.Npk;

namespace NeoXtractor.Core.Wpk;

/// <summary>IDX-specific parsing helpers (core/wpk/idx_reader.py).</summary>
public static class IdxReader
{
    public static int ReadHeader(Stream file)
    {
        Span<byte> magic = stackalloc byte[4];
        file.ReadExactly(magic);
        if (!magic.SequenceEqual(WpkConstants.IdxMagic))
        {
            throw new InvalidDataException("Not a valid WPKS (.idx) file");
        }

        file.Seek(0x0C, SeekOrigin.Begin);
        var count = (int)BinaryReaderEx.ReadUInt32(file);
        Log.Info("Archive type: WPKS (.idx)");
        Log.Info($"Entry count: {count}");
        return count;
    }

    /// <summary>Pick the IDX record size (36 or 28 bytes) from the file size.</summary>
    public static int DetectIdxRecSize(Stream file, int fileCount)
    {
        var total = file.Length;
        foreach (var recSize in new[] { WpkConstants.IdxRecSize, WpkConstants.IdxRecSizeCompact })
        {
            var body = WpkConstants.IdxHeadSize + (long)fileCount * recSize;
            if (total == body || total == body + 4)
            {
                return recSize;
            }
        }
        return WpkConstants.IdxRecSize;
    }

    /// <summary>
    /// Return (rawHash, pkgId, fileOffset, payloadSize, hdrSize).
    /// The trailing u16 means different things per generation, so callers must
    /// resolve the payload window from the bytes (see WpkPayloadWindow).
    /// </summary>
    public static (byte[] RawHash, uint PkgId, uint FileOffset, uint PayloadSize, ushort HdrSize) ParseIdxRecord(
        byte[] rec, int recSize)
    {
        var rawHash = rec[0..0x10];
        if (recSize == WpkConstants.IdxRecSizeCompact)
        {
            // hash16 | payload u32 | offset u32 | pkg u16 | hdr u16
            var payloadSize = BinaryPrimitives.ReadUInt32LittleEndian(rec.AsSpan(0x10, 4));
            var fileOff = BinaryPrimitives.ReadUInt32LittleEndian(rec.AsSpan(0x14, 4));
            var pkgId = BinaryPrimitives.ReadUInt16LittleEndian(rec.AsSpan(0x18, 2));
            var hdrSize = BinaryPrimitives.ReadUInt16LittleEndian(rec.AsSpan(0x1A, 2));
            return (rawHash, pkgId, fileOff, payloadSize, hdrSize);
        }

        var pkg = (uint)rec[0x14];
        var off = BinaryPrimitives.ReadUInt32LittleEndian(rec.AsSpan(0x18, 4));
        var size = BinaryPrimitives.ReadUInt32LittleEndian(rec.AsSpan(0x1C, 4));
        var hdr = BinaryPrimitives.ReadUInt16LittleEndian(rec.AsSpan(0x20, 2));
        return (rawHash, pkg, off, size, hdr);
    }

    public static List<NpkIndex> ReadIdxIndices(Stream file, int fileCount)
    {
        var recSize = DetectIdxRecSize(file, fileCount);
        Log.Info($"IDX record size: {recSize} bytes");
        file.Seek(WpkConstants.IdxHeadSize, SeekOrigin.Begin);

        var indices = new List<NpkIndex>(fileCount);
        for (var i = 0; i < fileCount; i++)
        {
            var rec = new byte[recSize];
            file.ReadExactly(rec);

            var (rawHash, pkgId, fileOff, payloadSize, hdrSize) = ParseIdxRecord(rec, recSize);
            var totalSize = (uint)(hdrSize + payloadSize);

            var index = new NpkIndex
            {
                // Python: int.from_bytes(raw_hash, "little") — a 128-bit value that
                // must be truncated to 64 bits for the C# field.
                FileSignature = BinaryPrimitives.ReadUInt64LittleEndian(rawHash),
                FileOffset = fileOff,
                FileLength = totalSize,
                FileOriginalLength = totalSize,
                Zcrc = 0,
                Crc = 0,
                FileStructure = null,
                Filename = Convert.ToHexString(rawHash).ToLowerInvariant(),
                PkgId = pkgId,
                HdrSize = hdrSize,
                PayloadSize = payloadSize,
                RawHashHex = Convert.ToHexString(rawHash).ToLowerInvariant(),
            };

            indices.Add(index);
            Log.Debug(
                $"IDX record {i}: pkg={pkgId} off=0x{fileOff:X} hdr={hdrSize} payload={payloadSize} name={index.Filename}");
        }
        return indices;
    }
}
