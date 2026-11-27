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
    private static readonly StringComparer PathComparer =
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    private static readonly Dictionary<string, IReadOnlyList<FormatProcessor>> LoadedProcessors = new(PathComparer);
    private static IReadOnlyList<FormatProcessor>? _externalProcessors;

    internal static IReadOnlyList<FormatProcessor> Snapshot => Volatile.Read(ref _externalProcessors) ?? [];

    /// <summary>Loads external processors once unless forceReload is set.</summary>
    /// <remarks>Rescans add or remove paths. Assemblies already loaded remain in the process.</remarks>
    public static IReadOnlyList<FormatProcessor> LoadExternalProcessors(bool forceReload = false)
    {
        lock (Gate)
        {
            if (_externalProcessors is not null && !forceReload)
            {
                return _externalProcessors;
            }

            var processors = new List<FormatProcessor>();
            var seen = new HashSet<string>(PathComparer);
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

                foreach (var path in files.OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ThenBy(p => p, StringComparer.Ordinal))
                {
                    if (Path.GetFileName(path).StartsWith('_'))
                    {
                        continue;
                    }
                    try
                    {
                        var fullPath = Path.GetFullPath(path);
                        if (seen.Add(fullPath))
                        {
                            processors.AddRange(LoadProcessorsFromAssembly(fullPath));
                        }
                    }
                    catch (Exception exception)
                    {
                        Log.Error($"Failed to load format processor plugin {path}: {exception.Message}");
                    }
                }
            }

            var snapshot = Array.AsReadOnly(FormatRegistry.OrderedByPriority(processors));
            Volatile.Write(ref _externalProcessors, snapshot);
            return snapshot;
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
        var seen = new HashSet<string>(PathComparer);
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

    private static IReadOnlyList<FormatProcessor> LoadProcessorsFromAssembly(string fullPath)
    {
        if (LoadedProcessors.TryGetValue(fullPath, out var cached))
        {
            return cached;
        }

        var assembly = AssemblyLoadContext.Default.LoadFromAssemblyPath(fullPath);
        var processors = new List<FormatProcessor>();
        foreach (var type in LoadableTypes(assembly).OrderBy(type => type.FullName, StringComparer.Ordinal))
        {
            if (type.IsAbstract || type.ContainsGenericParameters || !typeof(FormatProcessor).IsAssignableFrom(type))
            {
                continue;
            }

            try
            {
                if (type.GetConstructor(Type.EmptyTypes)?.Invoke(null) is FormatProcessor processor)
                {
                    Log.Info($"Loaded external format processor: {processor.Name} ({fullPath})");
                    processors.Add(processor);
                }
            }
            catch (Exception exception)
            {
                Log.Error($"Failed to create format processor {type.FullName}: {exception.GetBaseException().Message}");
            }
        }
        LoadedProcessors.Add(fullPath, processors);
        return processors;
    }

    private static IEnumerable<Type> LoadableTypes(Assembly assembly)
    {
        try
        {
            return assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException exception)
        {
            Log.Warning($"Some types in format processor assembly {assembly.GetName().Name} could not be loaded.");
            return exception.Types.OfType<Type>();
        }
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
