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

    public void SaveToSettings(SettingsManager settings)
    {
        var array = new JsonArray();
        foreach (var config in Configs)
        {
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

    public int MergeDefaultConfigs(SettingsManager settings, string path = "configs")
    {
        if (!Directory.Exists(path))
        {
            return 0;
        }

        var defaults = new ConfigManager();
        try
        {
            defaults.LoadFromPath(path);
        }
        catch (Exception exception)
        {
            Log.Error($"Failed to read default configs from {path}: {exception.Message}");
            return 0;
        }

        var added = 0;
        foreach (var config in defaults.Configs)
        {
            if (GetConfig(config.Name) is null)
            {
                AddConfig(config);
                added += 1;
            }
        }
        if (added > 0)
        {
            SaveToSettings(settings);
        }
        return added;
    }
}
