using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using NeoXtractor.Core.Infrastructure;
using NeoXtractor.Core.Hashing;
using NeoXtractor.Plugin.IdentityV.Id5Mapping.Tools;

namespace NeoXtractor.Plugin.IdentityV.Id5Mapping.Wwise;

/// <summary>A distributable Wwise event hash index (index_builder.py).</summary>
public sealed class WwiseIndex
{
    public string Format { get; init; } = IndexBuilder.IndexFormat;
    public int Version { get; init; } = IndexBuilder.IndexVersion;
    public string Built { get; set; } = string.Empty;
    public Dictionary<uint, string> Events { get; set; } = [];
}

/// <summary>
/// Build the distributable Wwise event hash index
/// (id5mapping/wwise/index_builder.py).
///
/// The shipped file only contains stable, machine independent data:
/// FNV-1(event name) -&gt; event name. Event object ids inside .bnk banks are
/// exactly FNV-1(event name), so the index lets the tool turn any event found
/// in a bank into its readable name.
/// </summary>
public static class IndexBuilder
{
    public const string IndexFormat = "neoxtractor-wwise-event-hash-index";
    public const int IndexVersion = 1;
    public const string IndexFileName = "wwise_event_hash_index.bin";

    private const string JsonFileName = "wwise_event_hash_index.json";
    private const string GzFileName = JsonFileName + ".gz";

    /// <summary>magic + zlib'ed sorted u32 hashes, name offsets and pool.</summary>
    private static ReadOnlySpan<byte> BinMagic => "NXWE\0\0\0\0"u8;

    /// <summary>Path of the index bundled with the Identity V mapping folder.</summary>
    public static string? BundledIndexPath()
    {
        foreach (var root in AssetPaths.SearchRoots())
        {
            // Data shipped inside the plugin folder.
            var pluginData = Path.Combine(root, "plugins", "IdentityV", "data");
            foreach (var name in new[] { IndexFileName, GzFileName, JsonFileName })
            {
                var bundled = Path.Combine(pluginData, name);
                if (File.Exists(bundled))
                {
                    return bundled;
                }
            }

            var dataDir = Path.Combine(root, "id5mapping", "wwise");
            foreach (var name in new[] { IndexFileName, GzFileName, JsonFileName })
            {
                var path = Path.Combine(dataDir, name);
                if (File.Exists(path))
                {
                    return path;
                }
            }
            var direct = Path.Combine(root, IndexFileName);
            if (File.Exists(direct))
            {
                return direct;
            }
        }
        return null;
    }

    /// <summary>
    /// Return the bare event name of a possibly prefixed entry (tables such as
    /// wwise_replace_event store names as
    /// amb/Event|P_amb_static_racecourse_horse_vo_hit; banks always hash the
    /// part after the last |).
    /// </summary>
    public static string NormalizeEventName(string name)
    {
        var index = name.LastIndexOf('|');
        return (index >= 0 ? name[(index + 1)..] : name).Trim();
    }

    /// <summary>Load event names from a .json / .json.gz file.</summary>
    public static List<string> LoadEventNames(string path)
    {
        path = Path.GetFullPath(path);
        string text;
        if (path.EndsWith(".gz", StringComparison.OrdinalIgnoreCase))
        {
            using var file = File.OpenRead(path);
            using var gzip = new GZipStream(file, CompressionMode.Decompress);
            using var reader = new StreamReader(gzip, Encoding.UTF8);
            text = reader.ReadToEnd();
        }
        else if (path.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
        {
            text = File.ReadAllText(path, Encoding.UTF8);
        }
        else
        {
            // Decompiled tables are plain literals; read the keys without executing Python.
            var keys = PythonEventTable.ReadKeys(path);
            return keys.Select(NormalizeEventName).ToList();
        }

        using var document = System.Text.Json.JsonDocument.Parse(text);
        if (document.RootElement.ValueKind != System.Text.Json.JsonValueKind.Object)
        {
            throw new InvalidDataException($"No event dict found in {path}");
        }
        var names = new List<string>();
        foreach (var property in document.RootElement.EnumerateObject())
        {
            names.Add(NormalizeEventName(property.Name));
        }
        return names;
    }

    /// <summary>Read the compact binary index (NXWE): zlib'ed hashes + name pool.</summary>
    public static Dictionary<uint, string> LoadBinaryEvents(string path)
    {
        var raw = File.ReadAllBytes(path);
        if (raw.Length < 16 || !raw.AsSpan(0, 8).SequenceEqual(BinMagic))
        {
            throw new InvalidDataException($"Not a NXWE index: {path}");
        }
        var rawLength = BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(12, 4));
        byte[] payload;
        using (var input = new MemoryStream(raw, 16, raw.Length - 16))
        using (var zlib = new ZLibStream(input, CompressionMode.Decompress))
        using (var output = new MemoryStream())
        {
            zlib.CopyTo(output);
            payload = output.ToArray();
        }
        if (payload.Length != rawLength)
        {
            throw new InvalidDataException($"Truncated NXWE index: {path}");
        }

        return ParseBinaryPayload(payload);
    }

    /// <summary>Read the compact binary index from an in-memory NXWE file.</summary>
    public static Dictionary<uint, string> ParseBinary(byte[] raw)
    {
        if (raw.Length < 16 || !raw.AsSpan(0, 8).SequenceEqual(BinMagic))
        {
            throw new InvalidDataException("Not a NXWE index");
        }
        var rawLength = BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(12, 4));
        using var input = new MemoryStream(raw, 16, raw.Length - 16);
        using var zlib = new ZLibStream(input, CompressionMode.Decompress);
        using var output = new MemoryStream();
        zlib.CopyTo(output);
        var payload = output.ToArray();
        if (payload.Length != rawLength)
        {
            throw new InvalidDataException("Truncated NXWE index");
        }
        return ParseBinaryPayload(payload);
    }

    private static Dictionary<uint, string> ParseBinaryPayload(byte[] payload)
    {
        var count = (int)BinaryPrimitives.ReadUInt32LittleEndian(payload.AsSpan(0, 4));
        var body = payload.AsSpan(8);
        var offsetBase = 4 * count;
        var poolStart = offsetBase + 4 * (count + 1);
        var events = new Dictionary<uint, string>(count);
        for (var index = 0; index < count; index++)
        {
            var hash = BinaryPrimitives.ReadUInt32LittleEndian(body[(4 * index)..]);
            var start = (int)BinaryPrimitives.ReadUInt32LittleEndian(body[(offsetBase + 4 * index)..]);
            var end = (int)BinaryPrimitives.ReadUInt32LittleEndian(body[(offsetBase + 4 * (index + 1))..]);
            events[hash] = Encoding.UTF8.GetString(body[(poolStart + start)..(poolStart + end)]);
        }
        return events;
    }

    /// <summary>Write the compressed binary index (sorted hashes + shared name pool).</summary>
    public static int SaveBinaryEvents(IReadOnlyDictionary<uint, string> events, string path, uint? buildTime = null)
    {
        var items = events.OrderBy(pair => pair.Key).ToList();
        using var pool = new MemoryStream();
        var offsets = new List<uint>(items.Count + 1);
        foreach (var (_, name) in items)
        {
            offsets.Add((uint)pool.Length);
            var bytes = Encoding.UTF8.GetBytes(name);
            pool.Write(bytes, 0, bytes.Length);
        }
        offsets.Add((uint)pool.Length);

        using var body = new MemoryStream();
        WriteU32(body, (uint)items.Count);
        WriteU32(body, (uint)pool.Length);
        foreach (var (hash, _) in items)
        {
            WriteU32(body, hash);
        }
        foreach (var offset in offsets)
        {
            WriteU32(body, offset);
        }
        pool.Position = 0;
        pool.CopyTo(body);
        var payload = body.ToArray();

        using var compressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, CompressionLevel.SmallestSize, leaveOpen: true))
        {
            zlib.Write(payload, 0, payload.Length);
        }

        var full = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(full);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }
        using var file = new MemoryStream();
        using (var writer = new BinaryWriter(file, Encoding.UTF8, leaveOpen: true))
        {
            writer.Write(BinMagic);
            writer.Write(buildTime ?? (uint)DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            writer.Write((uint)payload.Length);
        }
        compressed.Position = 0;
        compressed.CopyTo(file);
        File.WriteAllBytes(full, file.ToArray());
        return 16 + (int)compressed.Length;
    }

    /// <summary>Read any supported index file (binary .bin, .json or .json.gz).</summary>
    public static Dictionary<uint, string> LoadIndexEvents(string path)
    {
        path = Path.GetFullPath(path);
        using (var probe = File.OpenRead(path))
        {
            var head = new byte[8];
            var read = probe.Read(head, 0, head.Length);
            if (read == 8 && head.AsSpan().SequenceEqual(BinMagic))
            {
                return LoadBinaryEvents(path);
            }
        }

        string text;
        if (path.EndsWith(".gz", StringComparison.OrdinalIgnoreCase))
        {
            using var file = File.OpenRead(path);
            using var gzip = new GZipStream(file, CompressionMode.Decompress);
            using var reader = new StreamReader(gzip, Encoding.UTF8);
            text = reader.ReadToEnd();
        }
        else
        {
            text = File.ReadAllText(path, Encoding.UTF8);
        }

        using var document = System.Text.Json.JsonDocument.Parse(text);
        var root = document.RootElement;
        if (root.ValueKind != System.Text.Json.JsonValueKind.Object
            || !root.TryGetProperty("format", out var format)
            || format.GetString() != IndexFormat)
        {
            throw new InvalidDataException($"Not a {IndexFormat} file: {path}");
        }

        var events = new Dictionary<uint, string>();
        if (!root.TryGetProperty("events", out var entries)
            || entries.ValueKind != System.Text.Json.JsonValueKind.Object)
        {
            return events;
        }
        foreach (var property in entries.EnumerateObject())
        {
            if (uint.TryParse(property.Name, out var raw))
            {
                events[raw] = property.Value.ValueKind == System.Text.Json.JsonValueKind.String
                    ? property.Value.GetString() ?? string.Empty
                    : property.Value.GetRawText();
            }
        }
        return events;
    }

    /// <summary>
    /// Compute the FNV-1 hash of every event name. Names are sorted first, so a
    /// hash collision keeps the last name in sorted order (like the Python tool).
    /// </summary>
    public static WwiseIndex BuildHashIndex(IEnumerable<string> eventNames)
    {
        var names = eventNames.ToList();
        names.Sort(StringComparer.Ordinal);
        var events = new Dictionary<uint, string>(names.Count);
        foreach (var name in names)
        {
            events[Fnv.Hash1(name)] = name;
        }
        Log.Info($"Wwise hash index: {events.Count} events hashed");
        return new WwiseIndex
        {
            Built = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss'Z'"),
            Events = events,
        };
    }

    /// <summary>Build the index from an event list file (.json / .json.gz).</summary>
    public static WwiseIndex BuildHashIndex(string eventsPath) =>
        BuildHashIndex(LoadEventNames(eventsPath));

    /// <summary>
    /// Merge a freshly built index into an existing file, never dropping names.
    /// Event names can disappear from the game scripts while their banks (and
    /// therefore their hashes) are still shipped, so an update only ever adds.
    /// </summary>
    public static WwiseIndex MergeIndex(WwiseIndex index, string path)
    {
        path = Path.GetFullPath(path);
        if (!File.Exists(path))
        {
            return index;
        }
        Dictionary<uint, string> existing;
        try
        {
            existing = LoadIndexEvents(path);
        }
        catch (Exception exc)
        {
            Log.Error($"Wwise: failed to read existing index {path}: {exc.Message}");
            return index;
        }

        var merged = new Dictionary<uint, string>(existing);
        foreach (var (raw, name) in index.Events)
        {
            merged[raw] = name;
        }
        index.Events = merged;
        return index;
    }

    /// <summary>Write the index as binary (.bin), plain JSON or gzip'ed JSON.</summary>
    public static int SaveIndex(WwiseIndex index, string path)
    {
        var full = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(full);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        int size;
        if (full.EndsWith(".bin", StringComparison.OrdinalIgnoreCase))
        {
            size = SaveBinaryEvents(index.Events, full);
        }
        else
        {
            var payload = BuildJson(index);
            if (full.EndsWith(".gz", StringComparison.OrdinalIgnoreCase))
            {
                using var file = File.Create(full);
                using var gzip = new GZipStream(file, CompressionLevel.SmallestSize);
                var bytes = Encoding.UTF8.GetBytes(payload);
                gzip.Write(bytes, 0, bytes.Length);
            }
            else
            {
                File.WriteAllText(full, payload, new UTF8Encoding(false));
            }
            size = (int)new FileInfo(full).Length;
        }
        Log.Info($"Wwise: hash index written to {full} ({size / 1024.0:F1} KB)");
        return size;
    }

    /// <summary>Compact JSON representation of an index (index_builder.py save_index).</summary>
    public static string BuildJson(WwiseIndex index)
    {
        var builder = new StringBuilder();
        builder.Append('{');
        builder.Append("\"format\":").Append(PyJson.Quote(index.Format)).Append(',');
        builder.Append("\"version\":").Append(index.Version).Append(',');
        builder.Append("\"built\":").Append(PyJson.Quote(index.Built)).Append(',');
        builder.Append("\"events\":{");
        var first = true;
        foreach (var (raw, name) in index.Events)
        {
            if (!first)
            {
                builder.Append(',');
            }
            first = false;
            builder.Append('"').Append(raw).Append("\":").Append(PyJson.Quote(name));
        }
        builder.Append("},\"stats\":{\"events\":").Append(index.Events.Count).Append("}}");
        return builder.ToString();
    }

    private static void WriteU32(Stream stream, uint value)
    {
        Span<byte> buffer = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(buffer, value);
        stream.Write(buffer);
    }
}
