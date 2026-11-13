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

    public static List<NpkIndex> ScanIndices(Stream file)
    {
        using var ms = new MemoryStream();
        file.CopyTo(ms);
        var data = ms.ToArray();

        var offsets = new List<int>();
        var pos = 0;
        while (pos < data.Length)
        {
            var found = data.AsSpan(pos).IndexOf(WpkConstants.EmbeddedMagic);
            if (found < 0)
            {
                break;
            }
            var absolute = pos + found;
            offsets.Add(absolute);
            pos = absolute + 1;
        }

        if (offsets.Count == 0)
        {
            Log.Warning("No embedded 1DPW entries found in WPK");
            return [];
        }

        var indices = new List<NpkIndex>(offsets.Count);
        for (var i = 0; i < offsets.Count; i++)
        {
            var off = offsets[i];
            var nextOff = i + 1 < offsets.Count ? offsets[i + 1] : data.Length;
            indices.Add(BuildIndexFromEmbeddedHeader(data, off, nextOff, i));
        }
        Log.Info($"Scanned {indices.Count} embedded entries from standalone WPK");
        return indices;
    }

    public static NpkIndex BuildIndexFromEmbeddedHeader(byte[] data, int off, int nextOff, int ordinal)
    {
        var index = new NpkIndex();
        ushort hdrSize = 0;
        uint payloadSize = 0;
        byte[] rawHash = [];

        var available = data.Length - off;
        if (available >= WpkConstants.MinEmbeddedHeaderSize)
        {
            rawHash = data[(off + 0x08)..(off + 0x18)];
            payloadSize = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(off + 0x20, 4));
            hdrSize = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(off + 0x24, 2));
        }

        long guessedTotal = hdrSize > 0 ? (long)hdrSize + payloadSize : 0;
        var maxPossible = Math.Max(0, nextOff - off);

        if (hdrSize < WpkConstants.MinEmbeddedHeaderSize || hdrSize > maxPossible)
        {
            hdrSize = (ushort)(maxPossible >= WpkConstants.MinEmbeddedHeaderSize
                ? WpkConstants.MinEmbeddedHeaderSize
                : maxPossible);
        }

        long totalSize;
        if (guessedTotal <= 0 || guessedTotal > maxPossible)
        {
            totalSize = maxPossible;
            if (totalSize >= hdrSize)
            {
                payloadSize = (uint)(totalSize - hdrSize);
            }
            else
            {
                hdrSize = (ushort)totalSize;
                payloadSize = 0;
            }
        }
        else
        {
            totalSize = guessedTotal;
        }

        if (rawHash.Length == 0 || rawHash.All(b => b == 0))
        {
            rawHash = new byte[16];
            BinaryPrimitives.WriteUInt64LittleEndian(rawHash.AsSpan(0, 8), (ulong)off);
            BinaryPrimitives.WriteUInt64LittleEndian(rawHash.AsSpan(8, 8), (ulong)ordinal);
        }

        var hashHex = Convert.ToHexString(rawHash).ToLowerInvariant();
        index.FileSignature = BinaryPrimitives.ReadUInt64LittleEndian(rawHash);
        index.FileOffset = (uint)off;
        index.FileLength = (uint)totalSize;
        index.FileOriginalLength = (uint)totalSize;
        index.Zcrc = 0;
        index.Crc = 0;
        index.FileStructure = null;
        index.Filename = hashHex;
        index.PkgId = 0;
        index.HdrSize = hdrSize;
        index.PayloadSize = payloadSize;
        index.RawHashHex = hashHex;

        Log.Debug($"WPK scan record {ordinal}: off=0x{off:X} hdr={hdrSize} payload={payloadSize} " +
                  $"total={totalSize} name={hashHex}");
        return index;
    }
}
