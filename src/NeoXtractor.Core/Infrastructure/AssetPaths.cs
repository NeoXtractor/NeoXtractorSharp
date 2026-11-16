namespace NeoXtractor.Core.Infrastructure;

/// <summary>
/// Candidate roots for data files bundled with the application: the application
/// directory first, then the working directory, its ancestors and the source
/// tree (configs/..., id5mapping/..., NeoXtractor-main/...).
/// </summary>
public static class AssetPaths
{
    public static IEnumerable<string> SearchRoots()
    {
        var roots = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Add(string? root)
        {
            if (string.IsNullOrEmpty(root))
            {
                return;
            }
            string full;
            try
            {
                full = Path.GetFullPath(root);
            }
            catch (Exception)
            {
                return;
            }
            if (seen.Add(full))
            {
                roots.Add(full);
            }
        }

        Add(AppContext.BaseDirectory);
        Add(Directory.GetCurrentDirectory());

        foreach (var start in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
        {
            var directory = new DirectoryInfo(Path.GetFullPath(start));
            for (var depth = 0; directory is not null && depth < 8; depth++, directory = directory.Parent)
            {
                Add(directory.FullName);
            }
        }

        foreach (var root in roots.ToList())
        {
            Add(Path.Combine(root, "NeoXtractor-main"));
        }
        return roots;
    }
}
