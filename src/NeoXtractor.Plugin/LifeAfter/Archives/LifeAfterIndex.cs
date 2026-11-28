using System.Security.Cryptography;
using static NeoXtractor.Plugin.LifeAfter.Archives.LifeAfterFormat;

namespace NeoXtractor.Plugin.LifeAfter.Archives;

internal readonly record struct LifeAfterEntry(
    ulong Id, long Offset, uint StoredLength, uint DecodedLength, uint StoredHash,
    uint DecodedHash, uint CompressionField, bool HasGpkFileHeader)
{
    public byte Compression => (byte)CompressionField;
    public string Name => Id.ToString("X16");

    public string CompressionName => Compression switch
    {
        0 => "NONE",
        1 => "ZLIB",
        2 => "LZ4",
        12 => "ZSTANDARD",
        _ => $"UNKNOWN({Compression})",
    };
}

internal static class LifeAfterIndex
{
    public const uint GpkMagic = 0x4647504B;
    private const int NxpkRecordSize = 48;
    private const int GpkRecordSize = 32;
    public const int GpkFileHeaderSize = 20;

    public static List<LifeAfterEntry> ReadNxpk(FileStream stream, Aes aes, ReadOnlySpan<byte> header)
    {
        var version = UInt32(header, 12);
        if (version != 3)
        {
            throw new InvalidDataException($"Unsupported LifeAfter NXPK version {version}.");
        }

        var offset = (long)UInt32(header, 16);
        var count = UInt32(header, 20);
        var indexLength = (long)count * NxpkRecordSize;
        ValidateRange(offset, indexLength, 32, stream.Length, "NXPK index");
        if (count == 0)
        {
            throw new InvalidDataException("LifeAfter NXPK has an empty index.");
        }

        var entries = new List<LifeAfterEntry>();
        ReadRecords(stream, aes, offset, count, NxpkRecordSize, record =>
        {
            var entry = ReadEntry(record[8..], UInt64(record, 0), hasGpkHeader: false);
            ValidateRange(entry.Offset, entry.StoredLength, 32, stream.Length, "NXPK payload");
            if (entry.StoredLength > 0 && entry.Offset < offset + indexLength &&
                entry.Offset + entry.StoredLength > offset)
            {
                throw new InvalidDataException($"LifeAfter NXPK entry {entry.Id:X16} overlaps the index.");
            }

            entries.Add(entry);
        });
        return entries;
    }

    public static List<LifeAfterEntry> ReadGpk(FileStream stream, Aes aes, uint version, uint blockCount)
    {
        if (version != 2)
        {
            throw new InvalidDataException($"Unsupported LifeAfter GPK version {version}.");
        }

        var entries = new List<LifeAfterEntry>();
        Span<byte> encrypted = stackalloc byte[16];
        Span<byte> header = stackalloc byte[16];
        var blockStart = 16L;
        for (uint block = 0; block < blockCount; block++)
        {
            ValidateRange(blockStart, header.Length, 16, stream.Length, "GPK block header");
            ReadExactly(stream.SafeFileHandle, encrypted, blockStart);
            aes.DecryptEcb(encrypted, header, PaddingMode.None);
            var count = UInt32(header, 4);
            var usedSpan = UInt32(header, 8);
            var nextSpan = UInt32(header, 12);
            if (UInt32(header, 0) != (GpkMagic ^ count ^ usedSpan ^ nextSpan))
            {
                throw new InvalidDataException($"Invalid LifeAfter GPK block signature at 0x{blockStart:X}.");
            }

            var indexStart = blockStart + header.Length;
            var indexLength = (long)count * GpkRecordSize;
            var blockEnd = blockStart + usedSpan;
            ValidateRange(blockStart, usedSpan, 16, stream.Length, "GPK block");
            ValidateRange(indexStart, indexLength, blockStart, blockEnd, "GPK block index");
            var indexEnd = indexStart + indexLength;
            if (count == 0 || (block + 1 < blockCount && (nextSpan == 0 || nextSpan < usedSpan)))
            {
                throw new InvalidDataException($"Invalid LifeAfter GPK block count or stride at 0x{blockStart:X}.");
            }

            var first = true;
            ReadRecords(stream, aes, indexStart, count, GpkRecordSize, record =>
            {
                var recordOffset = UInt32(record, 0);
                var id = UInt64(record, 24);
                if (first)
                {
                    first = false;
                    if (recordOffset != 2 || id != GpkMagic)
                    {
                        throw new InvalidDataException("Invalid LifeAfter GPK control record.");
                    }
                    return;
                }

                if (recordOffset is 1 or 3)
                {
                    return;
                }

                var fileHeaderOffset = blockStart + recordOffset;
                var entry = ReadEntry(record, id, hasGpkHeader: true, blockStart);
                var sizeWithPadding = ((long)entry.StoredLength + 3) & ~3L;
                ValidateRange(fileHeaderOffset, GpkFileHeaderSize + sizeWithPadding, indexEnd, blockEnd, "GPK payload");
                entries.Add(entry);
            });
            blockStart += nextSpan;
        }
        return entries;
    }

    private static LifeAfterEntry ReadEntry(ReadOnlySpan<byte> record, ulong id, bool hasGpkHeader, long blockStart = 0)
    {
        var offset = blockStart + UInt32(record, 0) + (hasGpkHeader ? GpkFileHeaderSize : 0);
        return new LifeAfterEntry(id, offset, UInt32(record, 4), UInt32(record, 8),
            UInt32(record, 12), UInt32(record, 16), UInt32(record, 20), hasGpkHeader);
    }

    private static void ReadRecords(FileStream stream, Aes aes, long offset, uint count, int stride,
        Action<ReadOnlySpan<byte>> read)
    {
        const int recordsPerBatch = 1024;
        var encrypted = new byte[Math.Min(count, recordsPerBatch) * stride];
        var decoded = new byte[encrypted.Length];
        while (count > 0)
        {
            var batchCount = (int)Math.Min(count, recordsPerBatch);
            var length = batchCount * stride;
            ReadExactly(stream.SafeFileHandle, encrypted.AsSpan(0, length), offset);
            aes.DecryptEcb(encrypted.AsSpan(0, length), decoded, PaddingMode.None);
            for (var position = 0; position < length; position += stride)
            {
                read(decoded.AsSpan(position, stride));
            }

            count -= (uint)batchCount;
            offset += length;
        }
    }
}
