using NeoXtractor.Core.Archives;
using NeoXtractor.Core.Infrastructure;

namespace NeoXtractor.Core.Mapping;

internal sealed class VfsEntryLookup(
    IPathMappingSupport mapping,
    Dictionary<uint, string> entryHashes,
    Dictionary<string, int> rows)
{
    public int Find(string relativePath) =>
        entryHashes.TryGetValue(mapping.HashPath(relativePath), out var hash) &&
        rows.TryGetValue(hash, out var row) ? row : -1;

    public static VfsEntryLookup? Create(IArchiveReader archive, IPathMappingSupport mapping,
        IReadOnlyList<string> tablePaths)
    {
        var entryHashes = new Dictionary<uint, string>();
        foreach (var path in tablePaths)
        {
            try
            {
                foreach (var (key, hash) in mapping.ReadNameTableKeys(path))
                {
                    entryHashes[key] = hash;
                }
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                Log.Warning($"Could not load VFS name table {path}: {exception.Message}");
            }
        }

        if (entryHashes.Count == 0)
        {
            return null;
        }

        var rows = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var row = 0; row < archive.FileCount; row++)
        {
            var hash = archive.GetEntryInfo(row).IndexHash;
            if (!string.IsNullOrEmpty(hash))
            {
                rows.TryAdd(hash, row);
            }
        }
        return rows.Count == 0 ? null : new VfsEntryLookup(mapping, entryHashes, rows);
    }
}
