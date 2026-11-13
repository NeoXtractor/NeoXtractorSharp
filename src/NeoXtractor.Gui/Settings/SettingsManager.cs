using System.Text.Json;
using System.Text.Json.Nodes;
using NeoXtractor.Core.Infrastructure;

namespace NeoXtractor.Gui.Settings;

/// <summary>
/// Dot-notation JSON settings store (port of gui/settings_manager.py).
/// </summary>
public sealed class SettingsManager
{
    public const int CurrentSchemaVersion = 2;

    private readonly string _path;

    public JsonObject Settings { get; private set; } = [];

    public SettingsManager(string? path = null)
    {
        _path = path ?? AppPaths.SettingsPath;
        LoadConfig();
    }

    public string FilePath => _path;

    public bool LoadConfig()
    {
        try
        {
            if (!File.Exists(_path))
            {
                Settings = [];
                return true;
            }

            var text = File.ReadAllText(_path);
            Settings = JsonNode.Parse(text) as JsonObject ?? [];
            if (SettingsMigration.Run(Settings))
            {
                Log.Info("Settings migrated to the latest schema version.");
                SaveConfig();
            }
            return true;
        }
        catch (Exception exception) when (
            exception is JsonException or IOException or UnauthorizedAccessException)
        {
            Log.Error($"Error loading config: {exception.Message}");
            Settings = [];
            return false;
        }
    }

    public bool SaveConfig()
    {
        try
        {
            var copy = JsonNode.Parse(Settings.ToJsonString()) as JsonObject ?? [];
            copy["schema_version"] = CurrentSchemaVersion;
            File.WriteAllText(_path,
                copy.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            return true;
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException)
        {
            Log.Error($"Error saving config: {exception.Message}");
            return false;
        }
    }

    public JsonNode? GetNode(string key)
    {
        JsonNode? current = Settings;
        foreach (var part in key.Split('.'))
        {
            if (current is not JsonObject obj || !obj.TryGetPropertyValue(part, out var next))
            {
                return null;
            }
            current = next;
        }
        return current;
    }

    public T Get<T>(string key, T fallback)
    {
        var node = GetNode(key);
        if (node is null)
        {
            return fallback;
        }
        try
        {
            return node.GetValue<T>();
        }
        catch (Exception)
        {
            if (node is JsonValue value && value.TryGetValue<string>(out var text))
            {
                if (typeof(T) == typeof(bool) && bool.TryParse(text, out var boolean))
                {
                    return (T)(object)boolean;
                }
                if (typeof(T) == typeof(int) && int.TryParse(text, out var number))
                {
                    return (T)(object)number;
                }
            }
            return fallback;
        }
    }

    public string GetString(string key, string fallback) => Get(key, fallback);

    public void Set(string key, JsonNode? value, bool save = false)
    {
        var parts = key.Split('.');
        var current = Settings;
        for (var i = 0; i < parts.Length - 1; i++)
        {
            if (!current.TryGetPropertyValue(parts[i], out var next) || next is not JsonObject obj)
            {
                obj = [];
                current[parts[i]] = obj;
            }
            current = obj;
        }
        current[parts[^1]] = value;
        if (save)
        {
            SaveConfig();
        }
    }

    public void Set(string key, string value, bool save = false) => Set(key, JsonValue.Create(value), save);

    public void Set(string key, bool value, bool save = false) => Set(key, JsonValue.Create(value), save);

    public void Set(string key, int value, bool save = false) => Set(key, JsonValue.Create(value), save);
}
