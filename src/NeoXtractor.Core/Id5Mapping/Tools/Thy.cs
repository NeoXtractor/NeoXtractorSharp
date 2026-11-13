using System.Buffers.Binary;
using NeoXtractor.Core.Infrastructure;

namespace NeoXtractor.Core.Id5Mapping.Tools;

/// <summary>
/// Reader for the game's THFB (.thy) name tables
/// (id5mapping/wwise/thy.py).
///
/// .thy records are 32 bytes: stored_size, content_xxh32, flag, orig_size,
/// md5[16]. The key table holds xxh32(path, seed 163) values, which lets us
/// resolve a wwise/&lt;WwiseShortID&gt;.wem vfs path to the md5 name used inside
/// the .idx / .wpk.
/// </summary>
public static class Thy
{
    public const int RecordSize = 32;

    private static ushort U16(byte[] data, int offset) =>
        BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(offset, 2));

    private static uint U32(byte[] data, int offset) =>
        BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset, 4));

    private static int I32(byte[] data, int offset) =>
        BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(offset, 4));

    private static List<int> Fields(byte[] data, int node)
    {
        var attr = node - I32(data, node);
        var count = Math.Max(0, (U16(data, attr) - 4) / 2);
        var result = new List<int>(count);
        for (var i = 0; i < count; i++)
        {
            result.Add(U16(data, attr + 4 + 2 * i));
        }
        return result;
    }

    private static int Target(byte[] data, int bas, List<int> fields, int index)
    {
        var address = bas + fields[index];
        return address + (int)U32(data, address);
    }

    private static (byte[] Data, int RecordOffset, uint RecordCount, int KeyOffset, uint KeyCount) LoadTable(
        string path)
    {
        var data = File.ReadAllBytes(path);
        var root = 8 + (int)U32(data, 8);
        var parent = Target(data, root, Fields(data, root), 1);
        var fields = Fields(data, parent);
        var records = Target(data, parent, fields, 0);
        var count = U32(data, records);
        var keysNode = Target(data, parent, fields, 1);
        var keys = Target(data, keysNode, Fields(data, keysNode), 0);
        return (data, records + 4, count, keys + 4, U32(data, keys));
    }

    /// <summary>Return {vfs key hash: md5 hex} for a .thy table.</summary>
    public static Dictionary<uint, string> LoadThyKeys(string thyPath)
    {
        var (data, recordOff, count, keyOff, keyCount) = LoadTable(thyPath);
        var keys = new Dictionary<uint, int>((int)keyCount);
        for (var i = 0; i < keyCount; i++)
        {
            keys[U32(data, keyOff + 4 * i)] = i; // later duplicates win
        }

        var output = new Dictionary<uint, string>(keys.Count);
        foreach (var (key, recordIndex) in keys)
        {
            if (recordIndex >= count)
            {
                continue;
            }
            var start = recordOff + RecordSize * (int)recordIndex;
            var record = data.AsSpan(start, RecordSize);
            output[key] = Convert.ToHexString(record[16..32]).ToLowerInvariant();
        }
        return output;
    }

    /// <summary>Guess the matching .thy for an opened .idx (res/wwise.idx -> thd/wwise.thy).</summary>
    public static string? GuessThyPath(string idxPath)
    {
        if (string.IsNullOrEmpty(idxPath))
        {
            return null;
        }

        idxPath = Path.GetFullPath(idxPath);
        var stem = Path.GetFileNameWithoutExtension(idxPath);
        var resDir = Path.GetDirectoryName(idxPath)!;
        var root = Path.GetDirectoryName(resDir)!;
        var candidates = new[]
        {
            Path.Combine(root, "thd", stem + ".thy"),
            Path.Combine(resDir, "thd", stem + ".thy"),
            Path.Combine(root, "Documents", "thd", stem + ".thy"),
            Path.Combine(Path.GetDirectoryName(root)!, "thd", stem + ".thy"),
        };
        foreach (var candidate in candidates)
        {
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }
        Log.Warning($"Wwise: could not auto-detect .thy for {idxPath}");
        return null;
    }
}
