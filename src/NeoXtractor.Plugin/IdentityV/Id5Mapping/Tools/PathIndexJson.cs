using System.Globalization;
using System.Text;
using System.Text.Json;
using NeoXtractor.Core.Formats;
using NeoXtractor.Core.Infrastructure;
using NeoXtractor.Core.Mapping.Nxtr;

namespace NeoXtractor.Plugin.IdentityV.Id5Mapping.Tools;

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

    public static PathIndexContents Read(byte[] data)
    {
        var contents = NxtrPathIndexReader.Read(NxzContainer.Decompress(data));
        return new PathIndexContents
        {
            Keys = contents.Keys,
            BuildTime = contents.BuildTime,
            Paths = contents.Paths,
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
        builder.Append("\"format\":").Append(PythonJsonText.Quote(Format)).Append(',');
        builder.Append("\"version\":").Append(Version).Append(',');
        builder.Append("\"count\":").Append(contents.Paths.Count).Append(',');
        builder.Append("\"keys\":").Append(contents.Keys).Append(',');
        builder.Append("\"built\":").Append(PythonJsonText.Quote(built)).Append(',');
        builder.Append("\"paths\":[");
        for (var i = 0; i < contents.Paths.Count; i++)
        {
            if (i > 0)
            {
                builder.Append(',');
            }
            builder.Append(PythonJsonText.Quote(contents.Paths[i]));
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
}
