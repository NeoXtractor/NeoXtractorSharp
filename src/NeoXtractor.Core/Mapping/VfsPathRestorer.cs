using NeoXtractor.Core.Infrastructure;
using NeoXtractor.Core.VFSHashTable;
using NeoXtractor.Core.Archives;

namespace NeoXtractor.Core.Mapping;

/// <summary>Restores archive names from THFB tables and a caller-supplied path index.</summary>
public static class VfsPathRestorer
{
    /// <summary>
    /// Renames matching rows and returns the number changed. Tables loaded later
    /// take precedence when more than one resolves the same stored MD5.
    /// </summary>
    public static int Restore(IArchiveIndexEditor archive, IEnumerable<string> tablePaths, IVfsPathIndex index)
    {
        // A THFB table covers the whole game, while one package uses a slice of
        // it. Only rows whose MD5 is actually present can rename anything, so the
        // index lookup (UTF8 encoding plus two hashes per row) runs on that slice.
        var wanted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var row = 0; row < archive.FileCount; row++)
        {
            var hash = archive.GetEntryInfo(row).IndexHash;
            if (!string.IsNullOrEmpty(hash))
            {
                wanted.Add(hash);
            }
        }

        var byMd5 = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var tablePath in tablePaths)
        {
            List<VfsHashRow> rows;
            try
            {
                rows = VfsHashTable.ReadRows(tablePath);
            }
            catch (Exception exception) when (
                exception is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                Log.Error($"Failed to read THFB table {tablePath}: {exception.Message}");
                continue;
            }

            var found = 0;
            foreach (var (key, item, md5) in rows)
            {
                if (!wanted.Contains(md5))
                {
                    continue;
                }
                if (item is not null && index.Lookup(key, item) is { } path)
                {
                    byMd5[md5] = path;
                    found++;
                }
            }
            Log.Info($"Path restore: {found}/{rows.Count} rows resolved from {Path.GetFileName(tablePath)}");
        }

        var restored = 0;
        for (var row = 0; row < archive.FileCount; row++)
        {
            if (byMd5.TryGetValue(archive.GetEntryInfo(row).IndexHash, out var path) &&
                archive.RenameEntry(row, path))
            {
                restored++;
            }
        }
        return restored;
    }
}
