using System.Reflection;
using System.Runtime.Loader;
using NeoXtractor.Core.Infrastructure;

namespace NeoXtractor.Core.Formats;

/// <summary>
/// Loads external format processor plugins (formats/registry.py plugin discovery).
///
/// Python loads *.py modules from the plugin directories and accepts either a
/// FormatProcessor instance (PROCESSOR / get_processor()) or a module exposing
/// probe()/decode(). .NET plugins are assemblies: every non-abstract
/// FormatProcessor subclass with a public parameterless constructor found in a
/// plugin DLL is registered. Directories are searched in the same order as the
/// Python implementation.
/// </summary>
public static class FormatPluginLoader
{
    public const string PluginDirectoryName = "format_processors";

    private static readonly Lock Gate = new();
    private static readonly HashSet<string> LoadedAssemblyPaths = new(StringComparer.OrdinalIgnoreCase);
    private static List<FormatProcessor>? _externalProcessors;

    /// <summary>Loads external processors once unless forceReload is set.</summary>
    public static IReadOnlyList<FormatProcessor> LoadExternalProcessors(bool forceReload = false)
    {
        lock (Gate)
        {
            if (_externalProcessors is not null && !forceReload)
            {
                return _externalProcessors;
            }

            var processors = new List<FormatProcessor>();
            foreach (var directory in CandidatePluginDirectories())
            {
                if (!Directory.Exists(directory))
                {
                    continue;
                }

                string[] files;
                try
                {
                    files = Directory.GetFiles(directory, "*.dll");
                }
                catch (Exception exception)
                {
                    Log.Error($"Failed to enumerate format processor plugins in {directory}: {exception.Message}");
                    continue;
                }

                foreach (var path in files.OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
                {
                    if (Path.GetFileName(path).StartsWith('_'))
                    {
                        continue;
                    }
                    try
                    {
                        processors.AddRange(LoadProcessorsFromAssembly(path));
                    }
                    catch (Exception exception)
                    {
                        Log.Error($"Failed to load format processor plugin {path}: {exception.Message}");
                    }
                }
            }

            processors.Sort((a, b) => a.Priority.CompareTo(b.Priority));
            _externalProcessors = processors;
            return _externalProcessors;
        }
    }

    /// <summary>Directories searched for plugin DLLs, in priority order.</summary>
    public static IReadOnlyList<string> CandidatePluginDirectories()
    {
        var directories = new List<string>();

        var envDir = Environment.GetEnvironmentVariable("NEOXTRACTOR_PLUGIN_DIR");
        if (!string.IsNullOrWhiteSpace(envDir))
        {
            directories.Add(envDir);
        }

        directories.Add(Path.Combine(Directory.GetCurrentDirectory(), "plugins", PluginDirectoryName));
        directories.Add(Path.Combine(AppContext.BaseDirectory, "plugins", PluginDirectoryName));

        var repositoryRoot = FindRepositoryRoot();
        if (repositoryRoot is not null)
        {
            directories.Add(Path.Combine(repositoryRoot, "plugins", PluginDirectoryName));
        }

        var unique = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var directory in directories)
        {
            var full = Path.GetFullPath(directory);
            if (seen.Add(full))
            {
                unique.Add(full);
            }
        }
        return unique;
    }

    private static IEnumerable<FormatProcessor> LoadProcessorsFromAssembly(string path)
    {
        var fullPath = Path.GetFullPath(path);
        if (!LoadedAssemblyPaths.Add(fullPath))
        {
            return [];
        }

        var assembly = AssemblyLoadContext.Default.LoadFromAssemblyPath(fullPath);
        var processors = new List<FormatProcessor>();

        foreach (var type in assembly.GetTypes())
        {
            if (type.IsAbstract || !typeof(FormatProcessor).IsAssignableFrom(type))
            {
                continue;
            }

            var constructor = type.GetConstructor(Type.EmptyTypes);
            if (constructor is null)
            {
                continue;
            }

            var processor = (FormatProcessor)constructor.Invoke(null);
            processors.Add(processor);
            Log.Info($"Loaded external format processor: {processor.Name} ({fullPath})");
        }

        if (processors.Count == 0)
        {
            Log.Warning($"Skipping plugin without valid processor API: {fullPath}");
        }
        return processors;
    }

    private static string? FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        for (var depth = 0; depth < 8 && directory is not null; depth++)
        {
            if (Directory.Exists(Path.Combine(directory.FullName, "NeoXtractorNet")))
            {
                return directory.FullName;
            }
            directory = directory.Parent;
        }
        return null;
    }
}
