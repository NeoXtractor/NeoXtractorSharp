using System.Buffers.Binary;
using System.Diagnostics;
using NeoXtractor.Core.Id5Mapping.Tools;
using NeoXtractor.Core.Id5Mapping.Wwise;
using NeoXtractor.Core.Infrastructure;

namespace NeoXtractor.Core.Id5Mapping;

/// <summary>
/// Restore original resource paths for IDX rows from THFB (.thy/.thh) tables
/// and the bundled path index (id5mapping/paths/path_restore.py).
/// </summary>
public static class PathRestorer
{
    private static PathHashIndex? _cache;
    private static bool _cacheInitialized;
    private static readonly Lock CacheGate = new();

    // The dialog passes the bundled path explicitly, so without this every
    // "apply" reloaded the 24 MB index and rebuilt 800k+ entries.
    private static string? _customPath;
    private static PathHashIndex? _customCache;
    private static string? _cacheSourcePath;

    /// <summary>Bundled path index (id5mapping/paths/path_index.bin), or null.</summary>
    public static string? BundledPathIndexPath() => FindBundledIndexPath();

    private static string? FindBundledIndexPath()
    {
        foreach (var root in AssetPaths.SearchRoots())
        {
            foreach (var candidate in new[]
                     {
                         Path.Combine(root, "id5mapping", "paths", "path_index.bin"),
                         Path.Combine(root, "path_index.bin"),
                     })
            {
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
        }
        return null;
    }

    /// <summary>
    /// Load the bundled path index, or <paramref name="path"/> when the caller
    /// picked a different path_index.bin.
    /// </summary>
    public static PathHashIndex? GetPathIndex(string? path = null)
    {
        if (!string.IsNullOrEmpty(path))
        {
            var full = Path.GetFullPath(path);
            lock (CacheGate)
            {
                if (_customCache is not null && string.Equals(_customPath, full, StringComparison.OrdinalIgnoreCase))
                {
                    return _customCache;
                }
                if (_cache is not null && string.Equals(_cacheSourcePath, full, StringComparison.OrdinalIgnoreCase))
                {
                    _customPath = full;
                    _customCache = _cache;
                    return _cache;
                }
            }

            var started = Stopwatch.StartNew();
            PathHashIndex loaded;
            try
            {
                loaded = new PathHashIndex(full);
            }
            catch (Exception exc)
            {
                Log.Error($"Failed to load path index {full}: {exc.Message}");
                return null;
            }

            lock (CacheGate)
            {
                _customPath = full;
                _customCache = loaded;
            }
            Log.Info($"Path index loaded: {loaded.N} keys from {full} in {started.Elapsed.TotalMilliseconds:F1} ms");
            return loaded;
        }

        lock (CacheGate)
        {
            if (_cacheInitialized)
            {
                return _cache;
            }
            _cacheInitialized = true;
            var started = Stopwatch.StartNew();
            var bundledPath = FindBundledIndexPath();
            if (bundledPath is null)
            {
                Log.Warning("Path index not found (id5mapping/paths/path_index.bin)");
                return null;
            }
            try
            {
                _cache = new PathHashIndex(bundledPath);
                _cacheSourcePath = Path.GetFullPath(bundledPath);
                Log.Info($"Path index loaded: {_cache.N} keys, {new FileInfo(bundledPath).Length} bytes in {started.Elapsed.TotalMilliseconds:F1} ms");
            }
            catch (Exception exc)
            {
                Log.Error($"Failed to load path index {bundledPath}: {exc.Message}");
            }
            return _cache;
        }
    }

    private static WwiseEventIndex? _wwiseCache;
    private static bool _wwiseInitialized;
    private static readonly Lock WwiseGate = new();

    /// <summary>
    /// Bundled Wwise event hash index (id5mapping/wwise/), or null when the
    /// asset is not shipped next to the application.
    /// </summary>
    public static WwiseEventIndex? GetWwiseEventIndex()
    {
        lock (WwiseGate)
        {
            if (_wwiseInitialized)
            {
                return _wwiseCache;
            }
            _wwiseInitialized = true;
            var path = IndexBuilder.BundledIndexPath();
            if (path is null)
            {
                Log.Warning("Wwise event index not found (id5mapping/wwise)");
                return null;
            }
            try
            {
                var index = new WwiseEventIndex();
                index.LoadHashIndex(path);
                _wwiseCache = index;
            }
            catch (Exception exc)
            {
                Log.Error($"Failed to load Wwise event index {path}: {exc.Message}");
            }
            return _wwiseCache;
        }
    }

    private static ushort U16(byte[] data, int offset) => BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(offset, 2));
    private static uint U32(byte[] data, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset, 4));
    private static int I32(byte[] data, int offset) => BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(offset, 4));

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

    private static (byte[] Data, int RecordOffset, uint RecordCount, int KeyOffset, uint KeyCount) LoadTable(string path)
    {
        var data = File.ReadAllBytes(path);
        var root = 8 + (int)U32(data, 8);
        var parent = Target(data, root, Fields(data, root), 1);
        var parentFields = Fields(data, parent);
        var records = Target(data, parent, parentFields, 0);
        var count = U32(data, records);
        var keysNode = Target(data, parent, parentFields, 1);
        var keys = Target(data, keysNode, Fields(data, keysNode), 0);
        return (data, records + 4, count, keys + 4, U32(data, keys));
    }

    /// <summary>Return existing .thy files for a package, base first, hot last.</summary>
    public static List<string> ThyCandidates(string idxPath)
    {
        idxPath = Path.GetFullPath(idxPath);
        var idxDir = Path.GetDirectoryName(idxPath)!;
        var stem = Path.GetFileNameWithoutExtension(idxPath);
        var parent = Path.GetDirectoryName(idxDir)!;
        string baseDir, hotDir;
        if (string.Equals(Path.GetFileName(parent), "documents", StringComparison.OrdinalIgnoreCase))
        {
            var root = Path.GetDirectoryName(parent)!;
            baseDir = Path.Combine(root, "thd");
            hotDir = Path.Combine(parent, "thd");
        }
        else
        {
            baseDir = Path.Combine(parent, "thd");
            hotDir = Path.Combine(parent, "Documents", "thd");
        }

        var result = new List<string>();
        foreach (var directory in new[] { baseDir, hotDir })
        {
            var thy = Path.Combine(directory, stem + ".thy");
            if (File.Exists(thy) && File.Exists(Path.ChangeExtension(thy, ".thh")))
            {
                result.Add(thy);
            }
        }
        return result;
    }

    /// <summary>Return (key, item, md5 hex) rows for one .thy/.thh pair.</summary>
    public static List<(uint Key, uint? Item, string Md5)> ReadThyRows(string thyPath)
    {
        var (data, recordOff, recordCount, keyOff, keyCount) = LoadTable(thyPath);
        var thh = Path.ChangeExtension(thyPath, ".thh")!;
        var (hdata, hrecordOff, hcount, _, _) = LoadTable(thh);

        var keys = new uint[keyCount];
        for (var i = 0; i < keyCount; i++)
        {
            keys[i] = U32(data, keyOff + 4 * i);
        }
        var items = new uint[hcount];
        for (var i = 0; i < hcount; i++)
        {
            items[i] = U32(hdata, hrecordOff + 4 * i);
        }

        var rows = new List<(uint, uint?, string)>();
        for (var i = 0; i < keys.Length; i++)
        {
            if (i >= recordCount)
            {
                break;
            }
            var record = data[(recordOff + 32 * i)..(recordOff + 32 * i + 32)];
            rows.Add((keys[i], i < items.Length ? items[i] : null,
                Convert.ToHexString(record[16..32]).ToLowerInvariant()));
        }
        return rows;
    }

    /// <summary>
    /// Name every IDX row whose md5 matches a THFB record resolved through the
    /// bundled path index. Returns the count of renamed rows.
    /// </summary>
    public static int RestoreArchivePaths(
        Wpk.IdxWpkFile reader,
        IReadOnlyList<string>? thyPaths = null,
        string? pathIndexPath = null)
    {
        var started = Stopwatch.StartNew();
        var idxPath = reader.IdxPath;
        if (idxPath is null)
        {
            return 0;
        }
        var stem = Path.GetFileNameWithoutExtension(idxPath).ToLowerInvariant();
        if (stem == "wwise")
        {
            return 0; // labelled by the dedicated Wwise event mapping instead
        }

        var restored = 0;
        var index = GetPathIndex(pathIndexPath);
        if (index is not null)
        {
            var candidates = thyPaths?.ToList() ?? ThyCandidates(idxPath);
            var byMd5 = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var thyPath in candidates)
            {
                List<(uint Key, uint? Item, string Md5)> rows;
                try
                {
                    rows = ReadThyRows(thyPath);
                }
                catch (Exception exc)
                {
                    Log.Error($"Failed to read THFB table {thyPath}: {exc.Message}");
                    continue;
                }

                var found = 0;
                foreach (var (key, item, md5) in rows)
                {
                    if (item is null)
                    {
                        continue;
                    }
                    var path = index.Lookup(key, item);
                    if (path is not null)
                    {
                        byMd5[md5] = path;
                        found++;
                    }
                }
                Log.Info($"Path restore: {found}/{rows.Count} rows resolved from {Path.GetFileName(thyPath)}");
            }

            foreach (var record in reader.Indices)
            {
                if (byMd5.TryGetValue(record.RawHashHex, out var path) && record.Filename != path)
                {
                    record.Filename = path;
                    restored++;
                }
            }
        }

        // `script` modules carry their own path; use it where the tables did not.
        if (stem == "script")
        {
            restored += RestoreScriptBytecodePaths(reader, stem);
        }

        Log.Info($"Path restore: {restored}/{reader.Indices.Count} entries named for {Path.GetFileName(idxPath)} in {started.Elapsed.TotalMilliseconds:F1} ms");
        return restored;
    }

    private static bool IsUnnamed(Npk.NpkIndex record) => record.Filename == record.RawHashHex;

    /// <summary>
    /// Name still-hashed `script` rows from the marshal header of their bytecode.
    ///
    /// The `script` package ships compiled modules (.nxs) whose marshal dump
    /// keeps the original source path in co_filename (for example
    /// lib\anyio\from_thread.py). Those modules are absent from the THFB tables,
    /// so without this fallback their rows would stay md5-named.
    /// </summary>
    private static int RestoreScriptBytecodePaths(Wpk.IdxWpkFile reader, string package)
    {
        var restored = 0;
        foreach (var (position, record) in reader.Indices.Select((value, index) => (index, value)).ToList())
        {
            if (!IsUnnamed(record))
            {
                continue;
            }

            Npk.NpkEntry entry;
            try
            {
                entry = reader.LoadEntry(position);
            }
            catch (Exception)
            {
                continue;
            }
            if (entry is null)
            {
                continue;
            }

            string? source;
            try
            {
                source = MarshalCodeReader.ReadFilename(entry.GetExportData(decoded: false));
            }
            catch (Exception)
            {
                continue;
            }
            if (source is null || !source.EndsWith(".py", StringComparison.Ordinal))
            {
                continue;
            }
            var relative = source.Replace('\\', '/');
            if (relative.StartsWith('/') || relative.Contains(':'))
            {
                continue;
            }

            var name = $"{package}/{Path.ChangeExtension(relative, ".nxs")}";
            record.Filename = name;
            entry.Filename = name;
            entry.Extension = "nxs";
            restored++;
        }

        if (restored > 0)
        {
            Log.Info($"Path restore: {restored} script rows named from their bytecode");
        }
        return restored;
    }
}
