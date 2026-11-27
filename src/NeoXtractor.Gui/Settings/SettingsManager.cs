using System.Diagnostics.CodeAnalysis;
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

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly string _path;
    private bool _preserveBackup;

    public JsonObject Settings { get; private set; } = [];

    public SettingsManager(string? path = null)
    {
        _path = path ?? AppPaths.SettingsPath;
        LoadConfig();
    }

    public string FilePath => _path;

    public bool LoadConfig()
    {
        var backup = _path + ".bak";
        var hasPrimary = File.Exists(_path);
        var hasBackup = File.Exists(backup);
        if (hasPrimary && TryReadSettings(_path, out var primary))
        {
            _preserveBackup = false;
            Settings = primary;
            if (SettingsMigration.Run(Settings))
            {
                Log.Info("Settings migrated to the latest schema version.");
                SaveConfig();
            }
            return true;
        }

        _preserveBackup = hasPrimary || hasBackup;
        if (hasBackup && TryReadSettings(backup, out var recovered))
        {
            Settings = recovered;
            SettingsMigration.Run(Settings);
            Log.Warning($"Recovered settings from '{backup}'.");
            SaveConfig();
            return true;
        }

        Settings = [];
        return !_preserveBackup;
    }

    public bool SaveConfig()
    {
        string? temporaryPath = null;
        try
        {
            var copy = (JsonObject)Settings.DeepClone();
            copy["schema_version"] = CurrentSchemaVersion;
            var fullPath = Path.GetFullPath(_path);
            var directory = Path.GetDirectoryName(fullPath)!;
            temporaryPath = Path.Combine(directory, $".{Path.GetFileName(fullPath)}.{Guid.NewGuid():N}.tmp");
            using (var file = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(file, copy, JsonOptions);
                file.Flush(flushToDisk: true);
            }

            if (File.Exists(fullPath) && !_preserveBackup)
            {
                File.Replace(temporaryPath, fullPath, fullPath + ".bak");
            }
            else
            {
                // Do not replace a valid backup with the corrupt primary during recovery.
                File.Move(temporaryPath, fullPath, overwrite: true);
            }

            temporaryPath = null;
            _preserveBackup = false;
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Log.Error($"Error saving config: {exception.Message}");
            return false;
        }
        finally
        {
            if (temporaryPath is not null)
            {
                try
                {
                    File.Delete(temporaryPath);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    Log.Warning($"Could not remove temporary config '{temporaryPath}': {exception.Message}");
                }
            }
        }
    }

    private static bool TryReadSettings(string path, [NotNullWhen(true)] out JsonObject? settings)
    {
        try
        {
            settings = JsonNode.Parse(File.ReadAllText(path)) as JsonObject
                ?? throw new JsonException("Expected a JSON object.");
            return true;
        }
        catch (Exception exception) when (
            exception is JsonException or IOException or UnauthorizedAccessException)
        {
            Log.Warning($"Error loading config '{path}': {exception.Message}");
            settings = null;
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
