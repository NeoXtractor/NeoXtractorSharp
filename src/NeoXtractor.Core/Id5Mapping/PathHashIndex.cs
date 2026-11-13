using System.Buffers.Binary;
using NeoXtractor.Core.Hashing;

namespace NeoXtractor.Core.Id5Mapping;

/// <summary>
/// Reader for the bundled ``NXTR`` path index (id5mapping/paths/path_restore.py).
/// Index format: xxh32(relative path, seed 163) -> original vfs path.
/// </summary>
public sealed class PathHashIndex
{
    private const uint Empty = 0xFFFFFFFF;
    private const int HeaderLength = 8 + 18 * 4; // "<8s18I"
    public const uint SeedKey = 163;
    public const uint SeedItem = 16361;

    private readonly byte[] _data;
    private readonly ushort[] _dtab;
    private readonly uint[] _slotRec;
    private readonly ushort[] _slotGid;
    private readonly ushort[] _slotDir;
    private readonly uint[] _ngtab;
    private readonly uint[] _didx;
    private readonly byte[] _pbuf;
    private readonly byte[] _ebuf;
    private readonly uint[] _ovfKey;
    private readonly ushort[] _ovfDir;
    private readonly uint[] _ovfOff;

    public uint N { get; }
    public uint M { get; }
    public uint BucketCount { get; }
    public uint SeedG { get; }
    public uint SeedF { get; }
    public uint OverflowCount { get; }
    public uint BuildTime { get; }

    public PathHashIndex(string path)
    {
        _data = File.ReadAllBytes(path);
        var header = _data.AsSpan(0, HeaderLength);
        if (!header[..4].SequenceEqual("NXTR"u8))
        {
            throw new InvalidDataException($"Unsupported path index format: {path}");
        }

        static uint U32(byte[] data, int field) =>
            BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(8 + field * 4, 4));
        N = U32(_data, 0);
        M = U32(_data, 1);
        BucketCount = U32(_data, 2);
        SeedG = U32(_data, 3);
        SeedF = U32(_data, 4);
        // 5: groups, 6: dir_count
        OverflowCount = U32(_data, 7);
        var dtabOff = U32(_data, 8);
        var slotOff = U32(_data, 9);
        var gidOff = U32(_data, 10);
        var dirOff = U32(_data, 11);
        var ngtOff = U32(_data, 12);
        var didxOff = U32(_data, 13);
        var pbufOff = U32(_data, 14);
        var ebufOff = U32(_data, 15);
        var ovfOff = U32(_data, 16);
        BuildTime = U32(_data, 17);

        _dtab = ReadUInt16Array(_data, dtabOff, slotOff);
        _slotRec = ReadUInt32Array(_data, slotOff, gidOff);
        _slotGid = ReadUInt16Array(_data, gidOff, dirOff);
        _slotDir = ReadUInt16Array(_data, dirOff, ngtOff);
        _ngtab = ReadUInt32Array(_data, ngtOff, didxOff);
        _didx = ReadUInt32Array(_data, didxOff, pbufOff);
        _pbuf = _data[(int)pbufOff..(int)ebufOff];
        _ebuf = _data[(int)ebufOff..(int)ovfOff];

        var end = ovfOff + 4 * OverflowCount;
        _ovfKey = ReadUInt32Array(_data, ovfOff, end);
        _ovfDir = ReadUInt16Array(_data, end, end + 2 * OverflowCount);
        _ovfOff = ReadUInt32Array(_data, end + 2 * OverflowCount, end + 6 * OverflowCount);
    }

    private static uint[] ReadUInt32Array(byte[] data, uint start, uint end)
    {
        var count = (int)(end - start) / 4;
        var result = new uint[count];
        for (var i = 0; i < count; i++)
        {
            result[i] = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan((int)start + i * 4, 4));
        }
        return result;
    }

    private static ushort[] ReadUInt16Array(byte[] data, uint start, uint end)
    {
        var count = (int)(end - start) / 2;
        var result = new ushort[count];
        for (var i = 0; i < count; i++)
        {
            result[i] = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan((int)start + i * 2, 2));
        }
        return result;
    }

    private static byte[] CString(byte[] buf, int offset)
    {
        if (offset < 0 || offset >= buf.Length)
        {
            return [];
        }
        var end = Array.IndexOf(buf, (byte)0, offset);
        if (end < 0)
        {
            end = buf.Length;
        }
        return buf[offset..end];
    }

    private static string RelOf(string path)
    {
        var slash = path.IndexOf('/');
        return slash >= 0 ? path[(slash + 1)..] : path;
    }

    public static uint Xxh32(byte[] data, uint seed) =>
        XxHash.Hash32(data, seed);

    private byte[] Name(uint gid, uint offset)
    {
        var first = CString(_ebuf, (int)_ngtab[gid] + 1);
        var prefixLen = Math.Min(first.Length, _ebuf[(int)offset]);
        var tail = CString(_ebuf, (int)offset + 1);
        var result = new byte[prefixLen + tail.Length];
        Array.Copy(first, 0, result, 0, prefixLen);
        Array.Copy(tail, 0, result, prefixLen, tail.Length);
        return result;
    }

    private string PathOf(uint dirId, uint gid, uint offset)
    {
        var dir = CString(_pbuf, (int)_didx[dirId]);
        var name = Name(gid, offset);
        var full = new byte[dir.Length + name.Length];
        Array.Copy(dir, full, dir.Length);
        Array.Copy(name, 0, full, dir.Length, name.Length);
        return System.Text.Encoding.UTF8.GetString(full);
    }

    private uint OverflowGid(int index)
    {
        var offset = _ovfOff[index];
        int lo = 0, hi = _ngtab.Length - 1;
        while (lo < hi)
        {
            var mid = (lo + hi + 1) / 2;
            if (_ngtab[mid] <= offset)
            {
                lo = mid;
            }
            else
            {
                hi = mid - 1;
            }
        }
        return (uint)lo;
    }

    /// <summary>Return the path whose double hash is (key, item), else null.</summary>
    public string? Lookup(uint key, uint? item)
    {
        Span<byte> keyBytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(keyBytes, key);
        var g = XxHash.Hash32(keyBytes, SeedG);
        var f = XxHash.Hash32(keyBytes, SeedF);
        var bucket = g % BucketCount;
        var slot = (g % M + _dtab[bucket] * (f % M) % M) % M;
        var offset = _slotRec[slot];
        if (offset != Empty)
        {
            var path = PathOf(_slotDir[slot], _slotGid[slot], offset);
            if (item is null || XxHash.Hash32(System.Text.Encoding.UTF8.GetBytes(RelOf(path)), SeedItem) == item)
            {
                return path;
            }
        }

        int low = 0, high = (int)OverflowCount;
        while (low < high)
        {
            var mid = (low + high) / 2;
            if (_ovfKey[mid] < key)
            {
                low = mid + 1;
            }
            else
            {
                high = mid;
            }
        }
        while (low < OverflowCount && _ovfKey[low] == key)
        {
            var path = PathOf(_ovfDir[low], OverflowGid(low), _ovfOff[low]);
            if (item is null || XxHash.Hash32(System.Text.Encoding.UTF8.GetBytes(RelOf(path)), SeedItem) == item)
            {
                return path;
            }
            low += 1;
        }
        return null;
    }
}
