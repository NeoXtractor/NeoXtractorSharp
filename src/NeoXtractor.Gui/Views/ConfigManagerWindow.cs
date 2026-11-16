using System.Collections.ObjectModel;
using System.Text.Json;
using System.Text.Json.Serialization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using NeoXtractor.Core;
using NeoXtractor.Gui.Settings;
using NeoXtractor.Gui.Theme;

namespace NeoXtractor.Gui.Views;

/// <summary>Config Manager window (config_manager/config_manager_window.py).</summary>
public sealed class ConfigManagerWindow : Window
{
    private static readonly FilePickerFileType JsonFilter = new("JSON Files (*.json)")
    {
        Patterns = ["*.json"],
    };

    private static readonly JsonSerializerOptions ExportOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    private readonly SettingsManager _settings;
    private readonly ConfigManager _configManager;
    private readonly Func<bool>? _isFileLoaded;
    private readonly Func<GameConfig?>? _currentConfig;
    private readonly ObservableCollection<string> _items = [];
    private readonly ListBox _configList = new() { SelectionMode = SelectionMode.Multiple };

    public ConfigManagerWindow(
        SettingsManager settings,
        ConfigManager configManager,
        Func<bool>? isFileLoaded = null,
        Func<GameConfig?>? currentConfig = null)
    {
        _settings = settings;
        _configManager = configManager;
        _isFileLoaded = isFileLoaded;
        _currentConfig = currentConfig;

        Title = "Config Manager";
        MinWidth = 500;
        MinHeight = 400;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = ThemeBrushes.Background;

        _configList.ItemsSource = _items;

        var grid = new Grid
        {
            Margin = new Thickness(12),
            ColumnDefinitions = new ColumnDefinitions("3*,*"),
        };
        Grid.SetColumn(_configList, 0);
        grid.Children.Add(_configList);

        var buttons = new StackPanel
        {
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(8, 0, 0, 0),
        };
        buttons.Children.Add(CreateButton("Add", async () => await AddConfigAsync()));
        buttons.Children.Add(CreateButton("Edit", async () => await EditConfigAsync()));
        buttons.Children.Add(CreateButton("Delete", async () => await DeleteConfigAsync()));
        buttons.Children.Add(new Control { Height = 20 });
        buttons.Children.Add(CreateButton("Import", async () => await ImportConfigAsync()));
        buttons.Children.Add(CreateButton("Import Defaults", async () => await ImportDefaultsAsync()));
        buttons.Children.Add(CreateButton("Export", async () => await ExportConfigAsync()));

        Grid.SetColumn(buttons, 1);
        grid.Children.Add(buttons);

        Content = grid;

        Closing += (_, _) => _configManager.SaveToSettings(_settings);
        RefreshConfigList();
    }

    private static Button CreateButton(string text, Func<Task> action)
    {
        var button = new Button { Content = text, HorizontalAlignment = HorizontalAlignment.Stretch };
        button.Click += async (_, _) => await action();
        return button;
    }

    private void RefreshConfigList()
    {
        _items.Clear();
        foreach (var config in _configManager.Configs)
        {
            _items.Add(config.Name);
        }
    }

    private List<string> SelectedNames()
    {
        var names = new List<string>();
        if (_configList.SelectedItems is { } items)
        {
            foreach (var item in items)
            {
                if (item is string name)
                {
                    names.Add(name);
                }
            }
        }
        return names;
    }

    private static bool IsPluginConfig(GameConfig config) =>
        !string.IsNullOrEmpty(config.GameId);

    private bool IsCurrent(GameConfig config) =>
        _currentConfig?.Invoke() is { } current && current.Equals(config);

    private bool IsFileLoaded() => _isFileLoaded?.Invoke() == true;

    private async Task AddConfigAsync()
    {
        try
        {
            var dialog = new NewConfigDialog();
            if (!await dialog.ShowDialog<bool>(this))
            {
                return;
            }
            var config = dialog.GetConfig();
            _configManager.AddConfig(config);
            _configManager.SaveConfigFile(config);
            RefreshConfigList();
            await MessageDialog.ShowAsync(this, "Success",
                $"Config '{config.Name}' added successfully");
        }
        catch (Exception exception)
        {
            await MessageDialog.ShowAsync(this, "Error",
                $"Failed to add config: {exception.Message}");
        }
    }

    private async Task EditConfigAsync()
    {
        var names = SelectedNames();
        if (names.Count == 0)
        {
            await MessageDialog.ShowAsync(this, "Warning", "Please select a config to edit.");
            return;
        }
        if (names.Count > 1)
        {
            await MessageDialog.ShowAsync(this, "Warning",
                "Please select only one config to edit.");
            return;
        }

        try
        {
            var configName = names[0];
            var config = _configManager.GetConfig(configName);
            if (config is null)
            {
                await MessageDialog.ShowAsync(this, "Error",
                    $"Config '{configName}' not found.");
                return;
            }

            if (IsPluginConfig(config))
            {
                await MessageDialog.ShowAsync(this, "Warning",
                    $"Config '{configName}' comes from a game plugin and cannot be edited.");
                return;
            }

            if (IsCurrent(config) && IsFileLoaded())
            {
                await MessageDialog.ShowAsync(this, "Warning",
                    "Cannot edit the current config while an NPK file is loaded. "
                    + "Please close the NPK file first.");
                return;
            }

            if (_configManager.GetConfigIndex(config) is not { } index)
            {
                await MessageDialog.ShowAsync(this, "Error",
                    $"Config '{configName}' not found.");
                return;
            }

            var dialog = new EditConfigDialog(config);
            if (!await dialog.ShowDialog<bool>(this))
            {
                return;
            }
            var edited = dialog.GetConfig();
            _configManager.UpdateConfig(index, edited);
            if (!string.Equals(config.Name, edited.Name, StringComparison.Ordinal))
            {
                _configManager.RemoveConfigFile(config.Name);
            }
            _configManager.SaveConfigFile(edited);
            RefreshConfigList();
            await MessageDialog.ShowAsync(this, "Success",
                $"Config '{edited.Name}' updated successfully");
        }
        catch (Exception exception)
        {
            await MessageDialog.ShowAsync(this, "Error",
                $"Failed to edit config: {exception.Message}");
        }
    }

    private async Task DeleteConfigAsync()
    {
        var names = SelectedNames();
        if (names.Count == 0)
        {
            await MessageDialog.ShowAsync(this, "Warning",
                "Please select at least one config to delete.");
            return;
        }

        foreach (var name in names)
        {
            var config = _configManager.GetConfig(name);
            if (config is not null && IsPluginConfig(config))
            {
                await MessageDialog.ShowAsync(this, "Warning",
                    $"Config '{name}' comes from a game plugin and cannot be deleted.");
                return;
            }
            if (config is not null && IsCurrent(config) && IsFileLoaded())
            {
                await MessageDialog.ShowAsync(this, "Warning",
                    "Cannot delete the current config while an NPK file is loaded. "
                    + "Please close the NPK file first.");
                return;
            }
        }

        var question = names.Count == 1
            ? $"Are you sure you want to delete the config '{names[0]}'?"
            : $"Are you sure you want to delete {names.Count} configs?";
        if (!await MessageDialog.ShowAsync(this, "Confirm Delete", question, okOnly: false))
        {
            return;
        }

        try
        {
            foreach (var name in names)
            {
                _configManager.RemoveConfig(name);
                _configManager.RemoveConfigFile(name);
            }
            RefreshConfigList();
            await MessageDialog.ShowAsync(this, "Success", names.Count == 1
                ? "Config deleted successfully."
                : $"{names.Count} configs deleted successfully.");
        }
        catch (Exception exception)
        {
            await MessageDialog.ShowAsync(this, "Error",
                $"Failed to delete config(s): {exception.Message}");
        }
    }

    private async Task ImportConfigAsync()
    {
        if (TopLevel.GetTopLevel(this) is not { } top)
        {
            return;
        }
        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Import Config",
            AllowMultiple = false,
            FileTypeFilter = [JsonFilter],
        });
        if (files.Count == 0)
        {
            return;
        }

        try
        {
            var config = GameConfig.FromFile(files[0].Path.LocalPath);
            _configManager.AddConfig(config);
            RefreshConfigList();
            await MessageDialog.ShowAsync(this, "Success", $"Imported config: {config.Name}");
        }
        catch (Exception exception)
        {
            await MessageDialog.ShowAsync(this, "Error",
                $"Failed to import config: {exception.Message}");
        }
    }

    private async Task ImportDefaultsAsync()
    {
        if (_configManager.Configs.Count > 0)
        {
            var confirmed = await MessageDialog.ShowAsync(this, "Confirm Import Defaults",
                "This will import all default configs and may overwrite existing configs "
                + "with the same names. Are you sure you want to continue?",
                okOnly: false);
            if (!confirmed)
            {
                return;
            }
        }

        try
        {
            if (!Directory.Exists(AppPaths.ConfigsPath) ||
                !Directory.EnumerateFiles(AppPaths.ConfigsPath, "*.json").Any())
            {
                await MessageDialog.ShowAsync(this, "Warning",
                    "No config files in the configs folder yet. "
                    + "Configs you add or edit are written there.");
                return;
            }

            var originalCount = _configManager.Configs.Count;
            _configManager.LoadFromPath(AppPaths.ConfigsPath, overwrite: true);
            var importedCount = _configManager.Configs.Count - originalCount;

            RefreshConfigList();

            await MessageDialog.ShowAsync(this, "Success", importedCount > 0
                ? $"Successfully imported {importedCount} default configs."
                : "Default configs imported (existing configs may have been updated).");
        }
        catch (Exception exception)
        {
            await MessageDialog.ShowAsync(this, "Error",
                $"Failed to import default configs: {exception.Message}");
        }
    }

    private async Task ExportConfigAsync()
    {
        var names = SelectedNames();
        if (names.Count == 0)
        {
            await MessageDialog.ShowAsync(this, "Warning",
                "Please select at least one config to export.");
            return;
        }

        var selected = new List<GameConfig>();
        foreach (var name in names)
        {
            if (_configManager.GetConfig(name) is { } config)
            {
                selected.Add(config);
            }
        }
        if (selected.Count == 0)
        {
            await MessageDialog.ShowAsync(this, "Error", "No matching configs found.");
            return;
        }

        var pluginConfig = selected.FirstOrDefault(IsPluginConfig);
        if (pluginConfig is not null)
        {
            await MessageDialog.ShowAsync(this, "Warning",
                $"Config '{pluginConfig.Name}' comes from a game plugin and cannot be exported.");
            return;
        }

        if (TopLevel.GetTopLevel(this) is not { } top)
        {
            return;
        }

        if (selected.Count == 1)
        {
            var config = selected[0];
            var file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Export Config",
                SuggestedFileName = $"{config.Name}.json",
                DefaultExtension = "json",
                ShowOverwritePrompt = true,
                FileTypeChoices = [JsonFilter],
            });
            if (file is null)
            {
                return;
            }

            try
            {
                var path = file.Path.LocalPath;
                WriteConfig(config, path);
                await MessageDialog.ShowAsync(this, "Success", $"Exported config to: {path}");
            }
            catch (Exception exception)
            {
                await MessageDialog.ShowAsync(this, "Error",
                    $"Failed to export config: {exception.Message}");
            }
            return;
        }

        var folders = await top.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Select Directory to Export Configs",
            AllowMultiple = false,
        });
        if (folders.Count == 0)
        {
            return;
        }

        try
        {
            var directory = folders[0].Path.LocalPath;
            var exported = 0;
            foreach (var config in selected)
            {
                WriteConfig(config, Path.Combine(directory, $"{config.Name}.json"));
                exported += 1;
            }
            await MessageDialog.ShowAsync(this, "Success",
                $"Successfully exported {exported} configs to: {directory}");
        }
        catch (Exception exception)
        {
            await MessageDialog.ShowAsync(this, "Error",
                $"Failed to export configs: {exception.Message}");
        }
    }

    private static void WriteConfig(GameConfig config, string path)
    {
        var node = JsonSerializer.SerializeToNode(config, ExportOptions);
        File.WriteAllText(path, node?.ToJsonString(ExportOptions) ?? "{}");
    }
}
