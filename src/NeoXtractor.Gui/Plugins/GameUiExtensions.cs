using System.Reflection;
using System.Runtime.Loader;
using NeoXtractor.Core.Infrastructure;
using NeoXtractor.Core.Plugins;
using NeoXtractor.Gui.Abstractions;

namespace NeoXtractor.Gui.Plugins;

/// <summary>
/// Finds <see cref="IGameUiExtension"/> implementations. They live in companion
/// <c>*.Ui.dll</c> assemblies next to the game plugin, so the CLI host never has
/// to reference or load Avalonia.
/// </summary>
public static class GameUiExtensions
{
    private static readonly Lazy<IReadOnlyDictionary<string, IGameUiExtension>> Extensions = new(Discover);

    public static IGameUiExtension? Find(string? gameId) =>
        string.IsNullOrEmpty(gameId) ? null : Extensions.Value.GetValueOrDefault(gameId);

    private static IReadOnlyDictionary<string, IGameUiExtension> Discover()
    {
        var extensions = new Dictionary<string, IGameUiExtension>(StringComparer.OrdinalIgnoreCase);
        foreach (var directory in new[] { AppContext.BaseDirectory, Path.Combine(AppContext.BaseDirectory, GamePlugins.PluginFolderName) })
        {
            if (!Directory.Exists(directory))
            {
                continue;
            }

            var search = directory == AppContext.BaseDirectory
                ? SearchOption.TopDirectoryOnly
                : SearchOption.AllDirectories;
            string[] files;
            try
            {
                files = Directory.GetFiles(directory, $"{GamePlugins.AssemblyPrefix}*{GamePlugins.UiSuffix}.dll", search);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                Log.Warning($"Failed to enumerate desktop extensions in {directory}: {exception.Message}");
                continue;
            }

            foreach (var path in files.OrderBy(path => path, StringComparer.Ordinal))
            {
                try
                {
                    var assembly = AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.GetFullPath(path));
                    foreach (var type in GetTypes(assembly).OrderBy(type => type.FullName, StringComparer.Ordinal))
                    {
                        if (type.IsAbstract || type.ContainsGenericParameters || !typeof(IGameUiExtension).IsAssignableFrom(type))
                        {
                            continue;
                        }
                        try
                        {
                            if (type.GetConstructor(Type.EmptyTypes)?.Invoke(null) is IGameUiExtension extension)
                            {
                                if (string.IsNullOrWhiteSpace(extension.GameId))
                                {
                                    Log.Warning($"Ignoring desktop extension {type.FullName} with a missing game id.");
                                }
                                else if (!extensions.TryAdd(extension.GameId, extension))
                                {
                                    Log.Warning($"Duplicate desktop extension for game {extension.GameId} ignored ({path}).");
                                }
                            }
                        }
                        catch (Exception exception)
                        {
                            Log.Error($"Failed to create desktop extension {type.FullName}: {exception.GetBaseException().Message}");
                        }
                    }
                }
                catch (Exception exception)
                {
                    Log.Error($"Failed to load UI extension {path}: {exception.Message}");
                }
            }
        }
        return extensions;
    }

    private static IEnumerable<Type> GetTypes(Assembly assembly)
    {
        try
        {
            return assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException exception)
        {
            return exception.Types.OfType<Type>();
        }
    }
}
