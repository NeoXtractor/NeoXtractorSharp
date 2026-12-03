using NeoXtractor.Core.Formats;
using NeoXtractor.Core.Infrastructure;
using NeoXtractor.Core.Mapping.Nxtr;

namespace NeoXtractor.Plugin.IdentityV.Id5Mapping.Tools;

/// <summary>Builds the bundled Identity V NXTR path index.</summary>
public static class PathIndexBuilder
{
    public const uint SeedKey = NxtrPathIndexBuilder.SeedKey;
    public const uint SeedItem = 16361;
    public const uint SeedG = NxtrPathIndexBuilder.SeedG;
    public const uint SeedF = NxtrPathIndexBuilder.SeedF;
    public const uint Empty = NxtrPathIndexBuilder.Empty;

    public static string RelOf(string path) => NxtrPathIndexBuilder.RelOf(path);

    /// <summary>Build the NXTR payload and wrap it in the NXZ1 container.</summary>
    public static byte[] BuildIndex(IReadOnlyList<string> paths, uint buildTime) =>
        NxzContainer.Compress(NxtrPathIndexBuilder.BuildIndex(paths, buildTime), buildTime);

    /// <summary>Build the index from a path list and write it to <paramref name="outPath"/>.</summary>
    public static int BuildFromPaths(IReadOnlyList<string> paths, string outPath, uint? buildTime = null)
    {
        var data = BuildIndex(paths, buildTime ?? (uint)DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        var full = Path.GetFullPath(outPath);
        var directory = Path.GetDirectoryName(full);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }
        File.WriteAllBytes(full, data);
        Log.Info($"Path index written: {full} ({data.Length} bytes)");
        return data.Length;
    }

    /// <summary>
    /// Build an index from a directory tree: every file becomes
    /// "&lt;directory name&gt;/&lt;relative path&gt;" with forward slashes.
    /// </summary>
    public static List<string> PathsFromDirectory(string directory)
    {
        var full = Path.GetFullPath(directory);
        var rootName = Path.GetFileName(full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        var paths = new List<string>();
        foreach (var file in Directory.EnumerateFiles(full, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(full, file).Replace('\\', '/');
            paths.Add(rootName.Length > 0 ? $"{rootName}/{relative}" : relative);
        }
        paths.Sort(StringComparer.Ordinal);
        return paths;
    }

    /// <summary>
    /// Build from a vfs path map (.json object or array) or a directory tree.
    /// </summary>
    public static int Build(string inputPath, string outPath)
    {
        if (Directory.Exists(inputPath))
        {
            return BuildFromPaths(PathsFromDirectory(inputPath), outPath);
        }
        if (!File.Exists(inputPath))
        {
            throw new ArgumentException($"Input not found: {inputPath}");
        }
        return BuildFromPaths(PathIndexJson.LoadPaths(inputPath), outPath);
    }
}
