using System.Buffers.Binary;
using System.Text;

namespace NeoXtractor.Core.Mapping.Nxtr;

public sealed record NxtrPathIndexContents(uint Keys, uint BuildTime, List<string> Paths);

/// <summary>Enumerates the original paths from the NXTR binary path pools.</summary>
public static class NxtrPathIndexReader
{
    private const uint Empty = 0xFFFFFFFF;
    private const int HeaderLength = 8 + 18 * 4; // "<8s18I"

    /// <summary>Read every path in ordinal order.</summary>
    public static NxtrPathIndexContents Read(byte[] data)
    {
        if (data.Length < HeaderLength || !data.AsSpan(0, 4).SequenceEqual("NXTR"u8))
        {
            throw new InvalidDataException("Unsupported path index format");
        }

        uint U32(int field) => BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(8 + field * 4, 4));

        var n = U32(0);
        var m = (int)U32(1);
        var overflowCount = (int)U32(7);
        var slotOff = (int)U32(9);
        var gidOff = (int)U32(10);
        var dirOff = (int)U32(11);
        var ngtOff = (int)U32(12);
        var didxOff = (int)U32(13);
        var pbufOff = (int)U32(14);
        var ebufOff = (int)U32(15);
        var ovfOff = (int)U32(16);
        var buildTime = U32(17);

        var slotRec = ReadUInt32(data, slotOff, gidOff);
        var slotGid = ReadUInt16(data, gidOff, dirOff);
        var slotDir = ReadUInt16(data, dirOff, ngtOff);
        var ngtab = ReadUInt32(data, ngtOff, didxOff);
        var didx = ReadUInt32(data, didxOff, pbufOff);
        var pbuf = data.AsSpan(pbufOff, ebufOff - pbufOff);
        var ebuf = data.AsSpan(ebufOff, ovfOff - ebufOff);

        var end = ovfOff + 4 * overflowCount;
        var ovfDir = ReadUInt16(data, end, end + 2 * overflowCount);
        var ovfOffsets = ReadUInt32(data, end + 2 * overflowCount, end + 6 * overflowCount);

        var found = new SortedSet<string>(StringComparer.Ordinal);
        for (var slot = 0; slot < m; slot++)
        {
            var offset = slotRec[slot];
            if (offset == Empty)
            {
                continue;
            }
            found.Add(BuildPath(pbuf, ebuf, didx, ngtab, slotDir[slot], slotGid[slot], offset));
        }
        for (var i = 0; i < overflowCount; i++)
        {
            found.Add(BuildPath(pbuf, ebuf, didx, ngtab, ovfDir[i], OverflowGid(ngtab, ovfOffsets[i]), ovfOffsets[i]));
        }

        return new NxtrPathIndexContents(n, buildTime, found.ToList());
    }

    private static string BuildPath(ReadOnlySpan<byte> pbuf, ReadOnlySpan<byte> ebuf, uint[] didx,
        uint[] ngtab, uint dirId, uint gid, uint offset)
    {
        var dir = CString(pbuf, (int)didx[dirId]);
        var name = Name(ebuf, ngtab, gid, offset);
        var path = new byte[dir.Length + name.Length];
        dir.CopyTo(path);
        name.CopyTo(path.AsSpan(dir.Length));
        return Encoding.UTF8.GetString(path);
    }

    private static byte[] CString(ReadOnlySpan<byte> buffer, int offset)
    {
        if (offset < 0 || offset >= buffer.Length)
        {
            return [];
        }
        var end = buffer[offset..].IndexOf((byte)0);
        return (end < 0 ? buffer[offset..] : buffer.Slice(offset, end)).ToArray();
    }

    private static byte[] Name(ReadOnlySpan<byte> ebuf, uint[] ngtab, uint gid, uint offset)
    {
        var first = CString(ebuf, (int)ngtab[gid] + 1);
        var prefix = (int)ebuf[(int)offset];
        var length = Math.Min(prefix, first.Length);
        var tail = CString(ebuf, (int)offset + 1);
        var result = new byte[length + tail.Length];
        Array.Copy(first, result, length);
        Array.Copy(tail, 0, result, length, tail.Length);
        return result;
    }

    private static uint OverflowGid(uint[] ngtab, uint offset)
    {
        int low = 0, high = ngtab.Length - 1;
        while (low < high)
        {
            var mid = (low + high + 1) / 2;
            if (ngtab[mid] <= offset)
            {
                low = mid;
            }
            else
            {
                high = mid - 1;
            }
        }
        return (uint)low;
    }

    private static uint[] ReadUInt32(byte[] data, int start, int end)
    {
        var count = (end - start) / 4;
        var result = new uint[count];
        for (var i = 0; i < count; i++)
        {
            result[i] = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(start + i * 4, 4));
        }
        return result;
    }

    private static ushort[] ReadUInt16(byte[] data, int start, int end)
    {
        var count = (end - start) / 2;
        var result = new ushort[count];
        for (var i = 0; i < count; i++)
        {
            result[i] = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(start + i * 2, 2));
        }
        return result;
    }
}
