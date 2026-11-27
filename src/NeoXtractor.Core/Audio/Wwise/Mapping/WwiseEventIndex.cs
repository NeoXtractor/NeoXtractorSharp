using System.Diagnostics;
using NeoXtractor.Core.Infrastructure;

namespace NeoXtractor.Core.Audio.Wwise.Mapping;

/// <summary>
/// Resolves event names through bank media short IDs and, when supplied by the host,
/// maps media short IDs to archive entry hashes.
/// </summary>
public sealed class WwiseEventIndex
{
    private Func<uint, string?>? _resolveMediaHash;
    private Dictionary<uint, string> _sidMd5 = [];
    private Dictionary<uint, string> _sidLabels = [];
    private Dictionary<string, string> _md5Labels = new(StringComparer.OrdinalIgnoreCase);
    private string? _hashIndexPath;

    public Dictionary<uint, string> NameByHash { get; private set; } = [];
    public Dictionary<uint, List<string>> ShortIdEvents { get; } = [];
    public Dictionary<string, List<string>> Md5Events { get; } = new(StringComparer.OrdinalIgnoreCase);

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
        NameByHash = WwiseIndexFile.LoadIndexEvents(path);
        _hashIndexPath = path;
        Log.Info($"Wwise event hash index: {NameByHash.Count} names from {path} in {started.Elapsed.TotalMilliseconds:F1} ms");
        return NameByHash.Count;
    }

    /// <summary>Forces the next <see cref="LoadHashIndex"/> to re-read the file.</summary>
    public void InvalidateHashIndex() => _hashIndexPath = null;

    /// <summary>Sets the host's mapping from media short IDs to archive hashes.</summary>
    public void SetMediaHashResolver(Func<uint, string?>? resolver)
    {
        _resolveMediaHash = resolver;
        Rebuild();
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
        if (_resolveMediaHash is not null)
        {
            foreach (var (sid, names) in ShortIdEvents)
            {
                var md5 = _resolveMediaHash(sid);
                if (!string.IsNullOrEmpty(md5))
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
}
