using System.Text.Json;
using System.Text.Json.Nodes;
using NeoXtractor.Core;
using NeoXtractor.Core.Infrastructure;

namespace NeoXtractor.Gui.Settings;

/// <summary>Game config manager (port of gui/config_manager.py).</summary>
public sealed class ConfigManager
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        WriteIndented = true,
    };

    private readonly Dictionary<string, GameConfig> _nameDict = [];

    public List<GameConfig> Configs { get; } = [];

    public void AddConfig(GameConfig config)
    {
        if (_nameDict.ContainsKey(config.Name))
        {
            throw new InvalidOperationException("Config is already in Config Manager.");
        }
        Configs.Add(config);
        _nameDict[config.Name] = config;
    }

    public void AddConfigs(IEnumerable<GameConfig> configs)
    {
        foreach (var config in configs)
        {
            AddConfig(config);
        }
    }

    public void RemoveConfig(GameConfig config)
    {
        Configs.Remove(config);
        _nameDict.Remove(config.Name);
    }

    public void RemoveConfig(string name)
    {
        if (_nameDict.TryGetValue(name, out var config))
        {
            RemoveConfig(config);
        }
    }

    public void Clear()
    {
        Configs.Clear();
        _nameDict.Clear();
    }

    public GameConfig? GetConfig(string name) =>
        _nameDict.TryGetValue(name, out var config) ? config : null;

    public int? GetConfigIndex(GameConfig config)
    {
        var index = Configs.IndexOf(config);
        return index < 0 ? null : index;
    }

    public int? GetConfigIndex(string name) =>
        _nameDict.TryGetValue(name, out var config) ? GetConfigIndex(config) : null;

    public void UpdateConfig(int index, GameConfig config)
    {
        if (index < 0 || index >= Configs.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(index), "Config index out of range.");
        }

        var old = Configs[index];
        Configs[index] = config;
        _nameDict.Remove(old.Name);
        _nameDict[config.Name] = config;
    }

    public void LoadFromPath(string path = "configs", bool overwrite = false)
    {
        if (!Directory.Exists(path))
        {
            return;
        }

        foreach (var file in Directory.EnumerateFiles(path))
        {
            GameConfig config;
            try
            {
                config = GameConfig.FromFile(file);
            }
            catch (Exception exception)
            {
                Log.Warning($"Skipping unreadable config '{file}': {exception.Message}");
                continue;
            }
            if (overwrite && _nameDict.ContainsKey(config.Name))
            {
                RemoveConfig(config.Name);
            }
            AddConfig(config);
        }
    }

    /// <summary>
    /// Writes a config to the user-editable configs folder. The folder is only
    /// populated when the user adds or edits a config, so a fresh install keeps
    /// everything in settings until then.
    /// </summary>
    public bool SaveConfigFile(GameConfig config)
    {
        try
        {
            Directory.CreateDirectory(AppPaths.ConfigsPath);
            File.WriteAllText(ConfigFilePath(config.Name),
                JsonSerializer.SerializeToNode(config, JsonOptions)?.ToJsonString(JsonOptions) ?? "{}");
            return true;
        }
        catch (Exception exception)
        {
            Log.Error($"Failed to save config '{config.Name}': {exception.Message}");
            return false;
        }
    }

    /// <summary>Removes the config's JSON file when it was written before.</summary>
    public void RemoveConfigFile(string name)
    {
        try
        {
            var path = ConfigFilePath(name);
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception exception)
        {
            Log.Error($"Failed to delete config '{name}': {exception.Message}");
        }
    }

    private static string ConfigFilePath(string name)
    {
        foreach (var invalid in Path.GetInvalidFileNameChars())
        {
            name = name.Replace(invalid, '_');
        }
        return Path.Combine(AppPaths.ConfigsPath, $"{name}.json");
    }

    public void SaveToSettings(SettingsManager settings)
    {
        var array = new JsonArray();
        foreach (var config in Configs)
        {
            // Plugin configs are rebuilt from their plugin on every start, so
            // persisting them would freeze an outdated copy after an update.
            if (!string.IsNullOrEmpty(config.GameId))
            {
                continue;
            }
            array.Add(JsonSerializer.SerializeToNode(config, JsonOptions));
        }
        settings.Set("gameconfigs", array, true);
    }

    public void LoadFromSettings(SettingsManager settings)
    {
        Clear();
        if (settings.GetNode("gameconfigs") is not JsonArray array)
        {
            return;
        }
        foreach (var node in array)
        {
            if (node is JsonObject obj)
            {
                try
                {
                    var config = obj.Deserialize<GameConfig>(new JsonSerializerOptions
                    {
                        PropertyNameCaseInsensitive = true,
                    });
                    if (config is not null)
                    {
                        AddConfig(config);
                    }
                }
                catch (JsonException exception)
                {
                    Log.Warning($"Skipping invalid saved config: {exception.Message}");
                }
            }
        }
    }

    /// <summary>
    /// Adds game definitions supplied by plugins. Existing entries keep their
    /// saved values so user edits are not overwritten by an upgrade.
    /// </summary>
    public int MergePluginConfigs(SettingsManager settings, IEnumerable<GameConfig> configs)
    {
        var changed = 0;
        foreach (var config in configs)
        {
            var index = GetConfigIndex(config.Name);
            if (index is null)
            {
                AddConfig(config);
                changed += 1;
                continue;
            }

            // Builds before the game id existed persisted plugin configs as
            // plain user entries; replace those copies so the plugin stays
            // authoritative and they stop being editable.
            if (string.IsNullOrEmpty(Configs[index.Value].GameId))
            {
                UpdateConfig(index.Value, config);
                changed += 1;
            }
        }
        if (changed > 0)
        {
            SaveToSettings(settings);
        }
        return changed;
    }

}
