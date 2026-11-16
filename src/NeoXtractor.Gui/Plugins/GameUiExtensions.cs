using System.Reflection;
using System.Runtime.Loader;
using NeoXtractor.Core.Infrastructure;
using NeoXtractor.Gui.Abstractions;

namespace NeoXtractor.Gui.Plugins;

/// <summary>
/// Finds <see cref="IGameUiExtension"/> implementations. They live in companion
/// <c>*.Ui.dll</c> assemblies next to the game plugin, so the CLI host never has
/// to reference or load Avalonia.
/// </summary>
public static class GameUiExtensions
{
    private static readonly Dictionary<string, IGameUiExtension> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static bool _scanned;

    public static IGameUiExtension? Find(string? gameId)
    {
        if (string.IsNullOrEmpty(gameId))
        {
            return null;
        }
        EnsureScanned();
        return Cache.TryGetValue(gameId, out var extension) ? extension : null;
    }

    private static void EnsureScanned()
    {
        if (_scanned)
        {
            return;
        }
        _scanned = true;

        foreach (var directory in new[] { AppContext.BaseDirectory, Path.Combine(AppContext.BaseDirectory, "plugins") })
        {
            if (!Directory.Exists(directory))
            {
                continue;
            }

            var search = directory == AppContext.BaseDirectory
                ? SearchOption.TopDirectoryOnly
                : SearchOption.AllDirectories;
            foreach (var path in Directory.EnumerateFiles(directory, "NeoXtractor.Plugin.*.Ui.dll", search))
            {
                try
                {
                    var assembly = AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.GetFullPath(path));
                    foreach (var type in GetTypes(assembly))
                    {
                        if (type.IsAbstract || type.GetConstructor(Type.EmptyTypes) is null)
                        {
                            continue;
                        }
                        if (Activator.CreateInstance(type) is IGameUiExtension extension)
                        {
                            Cache[extension.GameId] = extension;
                        }
                    }
                }
                catch (Exception exception)
                {
                    Log.Error($"Failed to load UI extension {path}: {exception.Message}");
                }
            }
        }
    }

    private static IEnumerable<Type> GetTypes(Assembly assembly)
    {
        try
        {
            return assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException exception)
        {
            return exception.Types.Where(type => type is not null)!;
        }
    }
}
