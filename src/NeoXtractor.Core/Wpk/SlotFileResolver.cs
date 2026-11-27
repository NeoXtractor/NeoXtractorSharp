using NeoXtractor.Core.Infrastructure;
using NeoXtractor.Core.Npk;

namespace NeoXtractor.Core.Wpk;

/// <summary>Resolve IDX slot_file entries against a directory on disk (core/wpk/slot_file.py).</summary>
public sealed class SlotFileResolver
{
    private readonly IdxWpkFile _reader;
    private readonly Dictionary<string, SlotDirectoryIndex> _dirIndexCache = [];
    private readonly Lock _dirIndexGate = new();

    public SlotFileResolver(IdxWpkFile reader) => _reader = reader;

    public byte[]? ReadSlotFileData(NpkEntry entry)
    {
        // Entries merged from the other (base / hot-update) IDX keep their own
        // directory, so their slot files must be resolved next to that package.
        var slotDir = _reader.PathResolver.GetSlotFileDir(entry.AltDir);
        if (!Directory.Exists(slotDir))
        {
            return null;
        }

        var dirIndex = GetDirIndex(slotDir);
        var rawHashHex = !string.IsNullOrEmpty(entry.RawHashHex)
            ? entry.RawHashHex
            : entry.Filename.Split('.', 2)[0];

        var candidates = new List<string>();
        foreach (var key in new[] { rawHashHex, entry.Filename })
        {
            if (dirIndex.ExactName.TryGetValue(key, out var path))
            {
                candidates.Add(path);
            }
        }
        if (dirIndex.ExactStem.TryGetValue(rawHashHex, out var stems))
        {
            candidates.AddRange(stems);
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var candidate in candidates)
        {
            if (!seen.Add(candidate) || !File.Exists(candidate))
            {
                continue;
            }
            Log.Debug($"Loading slot_file from {candidate} for pkg_id={entry.PkgId} name={rawHashHex}");
            return SharedFile.ReadAllBytes(candidate);
        }

        foreach (var path in dirIndex.OrderedFiles)
        {
            if (Path.GetFileNameWithoutExtension(path).StartsWith(rawHashHex, StringComparison.Ordinal))
            {
                Log.Debug($"Loading slot_file by prefix from {path} for pkg_id={entry.PkgId} name={rawHashHex}");
                return SharedFile.ReadAllBytes(path);
            }
        }
        return null;
    }

    private SlotDirectoryIndex GetDirIndex(string slotDir)
    {
        lock (_dirIndexGate)
        {
            if (_dirIndexCache.TryGetValue(slotDir, out var cached))
            {
                return cached;
            }
        }

        var index = new SlotDirectoryIndex();
        foreach (var path in Directory.EnumerateFiles(slotDir).OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
        {
            index.OrderedFiles.Add(path);
            var name = Path.GetFileName(path);
            index.ExactName.TryAdd(name, path);
            var stem = Path.GetFileNameWithoutExtension(path);
            if (!index.ExactStem.TryGetValue(stem, out var list))
            {
                list = [];
                index.ExactStem[stem] = list;
            }
            list.Add(path);
        }
        lock (_dirIndexGate)
        {
            if (_dirIndexCache.TryGetValue(slotDir, out var cached))
            {
                return cached;
            }
            _dirIndexCache[slotDir] = index;
        }
        return index;
    }

    private sealed class SlotDirectoryIndex
    {
        public Dictionary<string, string> ExactName { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, List<string>> ExactStem { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<string> OrderedFiles { get; } = [];
    }
}
