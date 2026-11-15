using System.Diagnostics;
using NeoXtractor.Core.Hashing;
using NeoXtractor.Core.Id5Mapping.Tools;
using NeoXtractor.Core.Infrastructure;

namespace NeoXtractor.Core.Id5Mapping.Wwise;

/// <summary>
/// Resolve Wwise event names for the entries of an opened package
/// (id5mapping/wwise/event_index.py).
///
/// Runtime pipeline (all data comes from the user's own installation):
///   * shipped hash index: FNV-1(event name) -&gt; event name
///   * the banks found inside the loaded package give event id -&gt; media shortIDs
///     (event ids are FNV-1 hashes of the event names, so names come from the
///     hash index)
///   * wwise.thy turns every external shortID into the md5 used by the .idx, so
///     package entries can be labelled without ever storing offsets
/// </summary>
public sealed class WwiseEventIndex
{
    public const uint VfsKeySeed = 163;

    private Dictionary<uint, string> _thyKeys = [];
    private Dictionary<uint, string> _sidMd5 = [];
    private Dictionary<uint, string> _sidLabels = [];
    private Dictionary<string, string> _md5Labels = new(StringComparer.OrdinalIgnoreCase);
    private string? _hashIndexPath;

    public Dictionary<string, object?> Events { get; } = new(StringComparer.Ordinal);
    public Dictionary<uint, string> NameByHash { get; private set; } = [];
    public Dictionary<uint, List<string>> ShortIdEvents { get; } = [];
    public Dictionary<string, List<string>> Md5Events { get; } = new(StringComparer.OrdinalIgnoreCase);
    public string? ThyPath { get; private set; }

    /// <summary>Number of shortID -&gt; md5 records currently loaded from .thy.</summary>
    public int ThyKeyCount => _thyKeys.Count;


    /// <summary>
    /// Load the distributable event hash index (binary or JSON). Re-loading the
    /// same file is skipped: the dialog applies the mapping repeatedly and the
    /// parse is not cheap.
    /// </summary>
    public int LoadHashIndex(string path)
    {
        path = Path.GetFullPath(path);
        if (NameByHash.Count > 0 &&
            string.Equals(_hashIndexPath, path, StringComparison.OrdinalIgnoreCase))
        {
            return NameByHash.Count;
        }

        var started = Stopwatch.StartNew();
        var events = IndexBuilder.LoadIndexEvents(path);

        NameByHash = new Dictionary<uint, string>(events);
        Events.Clear();
        foreach (var name in events.Values)
        {
            Events[name] = null;
        }

        _hashIndexPath = path;
        Log.Info($"Wwise event hash index: {NameByHash.Count} names from {path} in {started.Elapsed.TotalMilliseconds:F1} ms");
        return NameByHash.Count;
    }

    /// <summary>Forces the next <see cref="LoadHashIndex"/> to re-read the file.</summary>
    public void InvalidateHashIndex() => _hashIndexPath = null;

    /// <summary>Load the hash index shipped in id5mapping/wwise/, if available.</summary>
    public int LoadBundledIndex()
    {
        var path = IndexBuilder.BundledIndexPath();
        if (path is null)
        {
            Log.Warning("Wwise: bundled event hash index not found in id5mapping/wwise/");
            return 0;
        }
        return LoadHashIndex(path);
    }

    /// <summary>Load a .thy table and resolve mounted shortIDs to package md5 names.</summary>
    public int LoadThy(string? path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return 0;
        }
        path = Path.GetFullPath(path);
        _thyKeys = Thy.LoadThyKeys(path);
        ThyPath = path;
        Log.Info($"Wwise .thy: {_thyKeys.Count} keys loaded from {path}");
        Rebuild();
        return _thyKeys.Count;
    }

    /// <summary>Load several .thy tables; later files override earlier ones.</summary>
    public int LoadThyFiles(IEnumerable<string> paths)
    {
        var merged = new Dictionary<uint, string>();
        var loaded = new List<string>();
        foreach (var path in paths)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
            {
                continue;
            }
            foreach (var (key, md5) in Thy.LoadThyKeys(path))
            {
                merged[key] = md5;
            }
            loaded.Add(Path.GetFullPath(path));
        }
        if (merged.Count == 0)
        {
            return 0;
        }
        _thyKeys = merged;
        ThyPath = loaded[^1];
        Log.Info($"Wwise .thy: {_thyKeys.Count} keys merged from {string.Join(", ", loaded)}");
        Rebuild();
        return _thyKeys.Count;
    }

    /// <summary>Load a .thy and its base/hot counterpart (the hot table wins).</summary>
    public int LoadThyPair(string path) => LoadThyFiles(ThyPairFromThy(path));

    /// <summary>
    /// Load the .thy tables belonging to an opened .idx, if they can be guessed.
    /// A hot update package only carries changed files, so the base table is
    /// loaded first and the Documents copy overrides it.
    /// </summary>
    public string? AutodetectThy(string? idxPath)
    {
        if (_thyKeys.Count > 0)
        {
            return ThyPath;
        }
        var paths = ThyPair(idxPath ?? string.Empty);
        if (paths.Count == 0)
        {
            var guess = Thy.GuessThyPath(idxPath ?? string.Empty);
            if (guess is not null)
            {
                paths = [guess];
            }
        }
        var merged = new Dictionary<uint, string>();
        foreach (var path in paths)
        {
            if (!File.Exists(path))
            {
                continue;
            }
            foreach (var (key, md5) in Thy.LoadThyKeys(path))
            {
                merged[key] = md5;
            }
        }
        if (merged.Count == 0)
        {
            return null;
        }
        _thyKeys = merged;
        ThyPath = paths.Count > 0 ? paths[^1] : null;
        Log.Info($"Wwise .thy: {_thyKeys.Count} keys merged from {string.Join(", ", paths)}");
        Rebuild();
        return ThyPath;
    }


    /// <summary>Walk the banks of the loaded package and mount their events.</summary>
    public int MountBanks(IEnumerable<byte[]> bankData)
    {
        var database = new BankDatabase();
        foreach (var raw in bankData)
        {
            database.AddBankBytes(raw);
        }
        return MountDatabase(database);
    }



    /// <summary>Mount events from a folder of extracted banks (optional helper).</summary>
    public int MountBankFolder(string bankDir) => MountDatabase(BankScan.ScanBankDir(bankDir));

    private int MountDatabase(BankDatabase database)
    {
        var mounted = 0;
        foreach (var (objId, obj) in database.Objects)
        {
            if (obj.HircType != BankDatabase.HircEvent)
            {
                continue;
            }
            if (!NameByHash.TryGetValue(objId, out var name) || string.IsNullOrEmpty(name))
            {
                continue;
            }
            var sids = database.Sources(objId);
            if (sids.Count == 0)
            {
                continue;
            }
            mounted++;
            foreach (var sid in sids)
            {
                if (!ShortIdEvents.TryGetValue(sid, out var names))
                {
                    names = [];
                    ShortIdEvents[sid] = names;
                }
                if (!names.Contains(name))
                {
                    names.Add(name);
                }
            }
        }

        Log.Info($"Wwise: mounted {mounted} bank event(s) -> {ShortIdEvents.Count} media shortID(s)");
        Rebuild();
        return mounted;
    }


    private void Rebuild()
    {
        Md5Events.Clear();
        _sidMd5.Clear();
        if (_thyKeys.Count > 0)
        {
            foreach (var (sid, names) in ShortIdEvents)
            {
                var key = XxHash.Hash32(System.Text.Encoding.UTF8.GetBytes($"{sid}.wem"), VfsKeySeed);
                if (_thyKeys.TryGetValue(key, out var md5) && !string.IsNullOrEmpty(md5))
                {
                    _sidMd5[sid] = md5;
                    if (!Md5Events.TryGetValue(md5, out var merged))
                    {
                        merged = [];
                        Md5Events[md5] = merged;
                    }
                    foreach (var name in names)
                    {
                        if (!merged.Contains(name))
                        {
                            merged.Add(name);
                        }
                    }
                }
            }
        }
        BuildUniqueLabels();
        Log.Info($"Wwise mapping: {ShortIdEvents.Count} shortIDs resolved to {Md5Events.Count} package entries");
    }

    /// <summary>
    /// Give every media a distinct label (name_01, name_02, ...). Several media
    /// can be driven by one event, and two media that share the first event name
    /// would collide when exported, so a two-digit suffix is appended as soon as
    /// a label refers to more than one media.
    /// </summary>
    private void BuildUniqueLabels()
    {
        var groups = new Dictionary<string, SortedSet<string>>(StringComparer.Ordinal);
        void AddGroup(string label, string key)
        {
            if (!groups.TryGetValue(label, out var keys))
            {
                keys = new SortedSet<string>(StringComparer.Ordinal);
                groups[label] = keys;
            }
            keys.Add(key);
        }

        foreach (var (sid, names) in ShortIdEvents)
        {
            if (names.Count == 0)
            {
                continue;
            }
            AddGroup(names[0], _sidMd5.TryGetValue(sid, out var md5) && !string.IsNullOrEmpty(md5)
                ? md5
                : $"sid:{sid}");
        }
        foreach (var (md5, names) in Md5Events)
        {
            if (names.Count > 0)
            {
                AddGroup(names[0], md5);
            }
        }

        var keyLabels = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (label, keys) in groups)
        {
            var ordered = keys.ToList();
            if (ordered.Count == 1)
            {
                keyLabels[ordered[0]] = label;
                continue;
            }
            for (var index = 0; index < ordered.Count; index++)
            {
                keyLabels[ordered[index]] = $"{label}_{index + 1:00}";
            }
        }

        _sidLabels = [];
        foreach (var sid in ShortIdEvents.Keys)
        {
            var key = _sidMd5.TryGetValue(sid, out var md5) && !string.IsNullOrEmpty(md5) ? md5 : $"sid:{sid}";
            if (keyLabels.TryGetValue(key, out var label))
            {
                _sidLabels[sid] = label;
            }
        }
        _md5Labels = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var md5 in Md5Events.Keys)
        {
            if (keyLabels.TryGetValue(md5, out var label))
            {
                _md5Labels[md5] = label;
            }
        }
    }

    /// <summary>Event names whose media lives in the package entry with this md5.</summary>
    public List<string> EventsForMd5(string md5Hex) =>
        Md5Events.TryGetValue((md5Hex ?? string.Empty).ToLowerInvariant(), out var names) ? names : [];

    /// <summary>Event names that use the given Wwise media shortID.</summary>
    public List<string> EventsForSid(uint sid) =>
        ShortIdEvents.TryGetValue(sid, out var names) ? names : [];

    /// <summary>Unique display label for a bank media shortID.</summary>
    public string? LabelForSid(uint sid) => _sidLabels.TryGetValue(sid, out var label) ? label : null;

    /// <summary>Unique display label for a package entry.</summary>
    public string? LabelForMd5(string md5Hex) =>
        _md5Labels.TryGetValue((md5Hex ?? string.Empty).ToLowerInvariant(), out var label) ? label : null;

    /// <summary>Return [base thy, hot thy] for a given .thy, skipping missing files.</summary>
    public static List<string> ThyPairFromThy(string thyPath)
    {
        thyPath = Path.GetFullPath(thyPath);
        var thyDir = Path.GetDirectoryName(thyPath)!;
        var name = Path.GetFileName(thyPath);
        var parent = Path.GetDirectoryName(thyDir)!;
        string baseThy;
        string hotThy;
        if (string.Equals(Path.GetFileName(parent), "documents", StringComparison.OrdinalIgnoreCase))
        {
            baseThy = Path.Combine(Path.GetDirectoryName(parent)!, Path.GetFileName(thyDir), name);
            hotThy = thyPath;
        }
        else
        {
            baseThy = thyPath;
            hotThy = Path.Combine(parent, "Documents", Path.GetFileName(thyDir), name);
        }
        return new[] { baseThy, hotThy }.Where(File.Exists).ToList();
    }

    /// <summary>Return [base thy, hot thy] for an IDX, skipping missing files.</summary>
    public static List<string> ThyPair(string idxPath)
    {
        idxPath = Path.GetFullPath(string.IsNullOrEmpty(idxPath)
            ? Path.Combine(Directory.GetCurrentDirectory(), "missing.idx")
            : idxPath);
        var idxDir = Path.GetDirectoryName(idxPath)!;
        var name = Path.GetFileName(idxPath);
        var parent = Path.GetDirectoryName(idxDir)!;
        string baseIdx;
        string hotIdx;
        if (string.Equals(Path.GetFileName(parent), "documents", StringComparison.OrdinalIgnoreCase))
        {
            baseIdx = Path.Combine(Path.GetDirectoryName(parent)!, Path.GetFileName(idxDir), name);
            hotIdx = idxPath;
        }
        else
        {
            baseIdx = idxPath;
            hotIdx = Path.Combine(parent, "Documents", Path.GetFileName(idxDir), name);
        }

        var paths = new List<string>();
        foreach (var candidate in new[] { baseIdx, hotIdx })
        {
            if (!File.Exists(candidate))
            {
                continue;
            }
            var guess = Thy.GuessThyPath(candidate);
            if (guess is not null && File.Exists(guess))
            {
                paths.Add(guess);
            }
        }
        return paths;
    }
}
