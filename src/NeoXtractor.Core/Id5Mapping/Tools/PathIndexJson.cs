using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace NeoXtractor.Core.Id5Mapping.Tools;

/// <summary>Decoded contents of an NXTR path index.</summary>
public sealed class PathIndexContents
{
    public uint Keys { get; init; }
    public uint BuildTime { get; init; }
    public List<string> Paths { get; init; } = [];
}

/// <summary>
/// Reader and JSON conversion of the NXTR path index
/// (id5mapping/tools/path_index_bin2json.py and path_index_json2bin.py).
/// </summary>
public static class PathIndexJson
{
    public const string Format = "neoxtractor-id5-path-index";
    public const int Version = 1;

    private const uint Empty = 0xFFFFFFFF;
    private const int HeaderLength = 8 + 18 * 4; // "<8s18I"

    /// <summary>Read every path stored in an NXTR index, sorted like the Python tool.</summary>
    public static PathIndexContents Read(byte[] data)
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

        return new PathIndexContents
        {
            Keys = n,
            BuildTime = buildTime,
            Paths = found.ToList(),
        };
    }

    /// <summary>Convert an NXTR index to the compact JSON dump (bin to json).</summary>
    public static string BuildJsonText(byte[] data) => BuildJsonText(Read(data));

    /// <summary>Render decoded index contents as the compact JSON dump.</summary>
    public static string BuildJsonText(PathIndexContents contents)
    {
        var built = DateTimeOffset.FromUnixTimeSeconds(contents.BuildTime)
            .ToLocalTime()
            .ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture);

        var builder = new StringBuilder(contents.Paths.Count * 48 + 160);
        builder.Append('{');
        builder.Append("\"format\":").Append(PyJson.Quote(Format)).Append(',');
        builder.Append("\"version\":").Append(Version).Append(',');
        builder.Append("\"count\":").Append(contents.Paths.Count).Append(',');
        builder.Append("\"keys\":").Append(contents.Keys).Append(',');
        builder.Append("\"built\":").Append(PyJson.Quote(built)).Append(',');
        builder.Append("\"paths\":[");
        for (var i = 0; i < contents.Paths.Count; i++)
        {
            if (i > 0)
            {
                builder.Append(',');
            }
            builder.Append(PyJson.Quote(contents.Paths[i]));
        }
        builder.Append("]}");
        return builder.ToString();
    }

    /// <summary>Convert an NXTR index file to JSON.</summary>
    public static int BinToJson(string binPath, string outPath)
    {
        var contents = Read(File.ReadAllBytes(binPath));
        var text = BuildJsonText(contents);
        var full = Path.GetFullPath(outPath);
        var directory = Path.GetDirectoryName(full);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }
        File.WriteAllText(full, text, new UTF8Encoding(false));
        Console.WriteLine($"paths {contents.Paths.Count} (bin keys {contents.Keys})");
        Console.WriteLine($"output {full} {new FileInfo(full).Length} bytes");
        return contents.Paths.Count;
    }

    /// <summary>Read the path list of a JSON dump (object with "paths" or a bare array/object).</summary>
    public static List<string> LoadPaths(string jsonPath)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(jsonPath, Encoding.UTF8));
        var root = document.RootElement;
        JsonElement list;
        if (root.ValueKind == JsonValueKind.Object)
        {
            if (!root.TryGetProperty("paths", out list))
            {
                list = default;
            }
        }
        else
        {
            list = root;
        }

        var paths = new List<string>();
        if (list.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in list.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String)
                {
                    var value = item.GetString();
                    if (!string.IsNullOrEmpty(value))
                    {
                        paths.Add(value);
                    }
                }
            }
            return paths;
        }

        if (root.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in root.EnumerateObject())
            {
                if (property.Value.ValueKind == JsonValueKind.String
                    && property.Value.GetString() is { Length: > 0 } value)
                {
                    paths.Add(value);
                }
            }
            return paths;
        }

        throw new InvalidDataException($"No path list found in {jsonPath}");
    }

    /// <summary>Rebuild an NXTR index from its JSON dump (json to bin).</summary>
    public static byte[] JsonToBinBytes(string json, uint? buildTime = null)
    {
        using var document = JsonDocument.Parse(json);
        var paths = new List<string>();
        var root = document.RootElement;
        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("paths", out var list)
            && list.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in list.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String && item.GetString() is { Length: > 0 } value)
                {
                    paths.Add(value);
                }
            }
        }
        else
        {
            throw new InvalidDataException("No path list found in JSON input");
        }
        return PathIndexBuilder.BuildIndex(paths,
            buildTime ?? (uint)DateTimeOffset.UtcNow.ToUnixTimeSeconds());
    }

    /// <summary>Rebuild an NXTR index file from JSON.</summary>
    public static int JsonToBin(string jsonPath, string outPath, uint? buildTime = null)
    {
        var data = JsonToBinBytes(File.ReadAllText(jsonPath, Encoding.UTF8), buildTime);
        var full = Path.GetFullPath(outPath);
        var directory = Path.GetDirectoryName(full);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }
        File.WriteAllBytes(full, data);
        Console.WriteLine($"output {full} {data.Length} bytes");
        return data.Length;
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
