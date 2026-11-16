using System.Reflection;
using McMaster.NETCore.Plugins;
using NeoXtractor.Core.Infrastructure;

namespace NeoXtractor.Core.Plugins;

/// <summary>
/// Discovers <see cref="GamePlugin"/> implementations. Assemblies named
/// <c>NeoXtractor.Plugin.*</c> are picked up from the application directory and
/// from <c>plugins/</c>, so a game type can be added by dropping a DLL next to
/// the executable.
/// </summary>
public static class GamePlugins
{
    public const string AssemblyPrefix = "NeoXtractor.Plugin.";

    /// <summary>Suffix of desktop companion assemblies, which Core never loads.</summary>
    public const string UiSuffix = ".Ui";

    public const string PluginFolderName = "plugins";

    private static readonly Lazy<IReadOnlyList<GamePlugin>> Cached = new(Discover);
    private static readonly List<PluginLoader> Loaders = [];

    /// <summary>
    /// Types the host shares with plugins instead of loading a second copy.
    /// Hosts that expose UI must add their UI framework types before the first
    /// discovery, otherwise plugin windows would use a different Window type.
    /// </summary>
    public static Type[] SharedTypes { get; set; } = [typeof(GamePlugin)];

    /// <summary>Every installed plugin, ordered by <see cref="GamePlugin.GameId"/>.</summary>
    public static IReadOnlyList<GamePlugin> Installed => Cached.Value;

    /// <summary>Creates one config per installed plugin.</summary>
    public static IReadOnlyList<GameConfig> CreateConfigs()
    {
        var configs = new List<GameConfig>();
        foreach (var plugin in Installed)
        {
            try
            {
                var config = plugin.CreateConfig();
                if (string.IsNullOrWhiteSpace(config.Name))
                {
                    config.Name = plugin.DisplayName;
                }
                config.GameId ??= plugin.GameId;
                configs.Add(config);
            }
            catch (Exception exception)
            {
                Log.Error($"Failed to build config for game plugin {plugin.GameId}: {exception.Message}");
            }
        }
        return configs;
    }

    public static GamePlugin? Get(string gameId) =>
        Installed.FirstOrDefault(plugin =>
            string.Equals(plugin.GameId, gameId, StringComparison.OrdinalIgnoreCase));

    private static IReadOnlyList<GamePlugin> Discover()
    {
        var assemblies = new HashSet<Assembly>(
            AppDomain.CurrentDomain.GetAssemblies().Where(IsPluginAssembly));

        foreach (var directory in new[] { AppContext.BaseDirectory, Path.Combine(AppContext.BaseDirectory, PluginFolderName) })
        {
            if (!Directory.Exists(directory))
            {
                continue;
            }

            var search = directory == AppContext.BaseDirectory
                ? SearchOption.TopDirectoryOnly
                : SearchOption.AllDirectories;
            foreach (var path in Directory
                         .EnumerateFiles(directory, $"{AssemblyPrefix}*.dll", search)
                         .OrderBy(value => value, StringComparer.Ordinal))
            {
                if (Path.GetFileNameWithoutExtension(path)
                    .EndsWith(UiSuffix, StringComparison.Ordinal))
                {
                    continue;
                }

                try
                {
                    var name = AssemblyName.GetAssemblyName(path);
                    if (assemblies.Any(assembly => AssemblyName.ReferenceMatchesDefinition(assembly.GetName(), name)))
                    {
                        continue;
                    }

                    // PluginLoader keeps the plugin's own dependencies isolated
                    // while sharing the host's Core types.
                    var loader = PluginLoader.CreateFromAssemblyFile(
                        Path.GetFullPath(path),
                        sharedTypes: SharedTypes,
                        configure: config => config.PreferSharedTypes = true);
                    Loaders.Add(loader);
                    assemblies.Add(loader.LoadDefaultAssembly());
                }
                catch (Exception exception)
                {
                    Log.Error($"Failed to load game plugin {path}: {exception.Message}");
                }
            }
        }

        var plugins = new List<GamePlugin>();
        foreach (var assembly in assemblies)
        {
            foreach (var type in GetTypes(assembly))
            {
                if (type.IsAbstract || !typeof(GamePlugin).IsAssignableFrom(type))
                {
                    continue;
                }
                if (type.GetConstructor(Type.EmptyTypes) is null)
                {
                    continue;
                }

                try
                {
                    if (Activator.CreateInstance(type) is GamePlugin plugin)
                    {
                        plugins.Add(plugin);
                    }
                }
                catch (Exception exception)
                {
                    Log.Error($"Failed to create game plugin {type.FullName}: {exception.Message}");
                }
            }
        }

        var unique = new List<GamePlugin>();
        foreach (var plugin in plugins.OrderBy(value => value.GameId, StringComparer.Ordinal))
        {
            if (unique.Any(existing => string.Equals(existing.GameId, plugin.GameId, StringComparison.OrdinalIgnoreCase)))
            {
                Log.Warning($"Duplicate game plugin id '{plugin.GameId}' ignored.");
                continue;
            }
            unique.Add(plugin);
        }

        // Initialize only the surviving plugins: an ignored duplicate must not
        // get a chance to overwrite the global mapping registry.
        foreach (var plugin in unique)
        {
            try
            {
                plugin.Initialize();
            }
            catch (Exception exception)
            {
                Log.Error($"Failed to initialize game plugin {plugin.GameId}: {exception.Message}");
            }
        }

        Log.Info($"Game plugins: {string.Join(", ", unique.Select(plugin => plugin.GameId))}");
        return unique;
    }

    /// <summary>
    /// Game plugins only; <c>*.Ui.dll</c> companions are loaded by the desktop
    /// host so a command-line host never pulls in the UI framework.
    /// </summary>
    private static bool IsPluginAssembly(Assembly assembly)
    {
        var name = assembly.GetName().Name;
        return !assembly.IsDynamic &&
               name?.StartsWith(AssemblyPrefix, StringComparison.Ordinal) == true &&
               !name.EndsWith(UiSuffix, StringComparison.Ordinal);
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
