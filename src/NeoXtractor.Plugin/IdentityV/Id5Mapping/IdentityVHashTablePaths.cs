namespace NeoXtractor.Plugin.IdentityV.Id5Mapping;

/// <summary>Locates the name tables in the game's installation and hot-update folders.</summary>
internal static class IdentityVHashTablePaths
{
    public static List<string> FindForArchive(string? idxPath, bool requireCompanion)
    {
        if (string.IsNullOrEmpty(idxPath))
        {
            return [];
        }

        var fullPath = Path.GetFullPath(idxPath);
        var directory = Path.GetDirectoryName(fullPath)!;
        var stem = Path.GetFileNameWithoutExtension(fullPath);
        var parent = Path.GetDirectoryName(directory) ?? directory;
        var tables = FindPair(parent, "thd", stem, ".thy", requireCompanion);
        if (tables.Count == 0 && !requireCompanion)
        {
            // Some loose archives keep thd next to the IDX, or one level above the game root.
            foreach (var root in new[] { directory, Path.GetDirectoryName(parent) ?? parent })
            {
                if (FindTable(Path.Combine(root, "thd"), stem, ".thy", requireCompanion) is { } table)
                {
                    tables.Add(table);
                    break;
                }
            }
        }
        return tables;
    }

    public static List<string> FindForTable(string tablePath)
    {
        var fullPath = Path.GetFullPath(tablePath);
        var directory = Path.GetDirectoryName(fullPath)!;
        var parent = Path.GetDirectoryName(directory) ?? directory;
        return FindPair(parent, Path.GetFileName(directory), Path.GetFileNameWithoutExtension(fullPath),
            Path.GetExtension(fullPath), requireCompanion: false);
    }

    private static List<string> FindPair(string parent, string folder, string stem,
        string extension, bool requireCompanion)
    {
        var inDocuments = string.Equals(Path.GetFileName(parent), "Documents", StringComparison.OrdinalIgnoreCase);
        var gameRoot = inDocuments ? Path.GetDirectoryName(parent) ?? parent : parent;
        var hotRoot = inDocuments ? parent : Path.Combine(gameRoot, "Documents");
        var tables = new List<string>(2);
        foreach (var root in new[] { gameRoot, hotRoot })
        {
            var table = FindTable(Path.Combine(root, folder), stem, extension, requireCompanion);
            if (table is not null && !tables.Contains(table, StringComparer.Ordinal))
            {
                tables.Add(table);
            }
        }
        return tables;
    }

    private static string? FindTable(string directory, string stem, string extension, bool requireCompanion)
    {
        var alternative = extension.Equals(".thx", StringComparison.OrdinalIgnoreCase) ? ".thy" : ".thx";
        foreach (var suffix in new[] { extension, alternative })
        {
            var path = Path.Combine(directory, stem + suffix);
            if (File.Exists(path) && (!requireCompanion || File.Exists(Path.ChangeExtension(path, ".thh"))))
            {
                return path;
            }
        }
        return null;
    }
}
