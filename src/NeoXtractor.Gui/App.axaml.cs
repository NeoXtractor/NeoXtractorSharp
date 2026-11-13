using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using NeoXtractor.Core.Infrastructure;
using NeoXtractor.Gui.Settings;
using NeoXtractor.Gui.Theme;

namespace NeoXtractor.Gui;

public partial class App : Application
{
    public SettingsManager SettingsManager { get; private set; } = null!;

    public ConfigManager ConfigManager { get; private set; } = null!;

    public ThemeManager ThemeManager { get; private set; } = null!;

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        Log.MinimumLevel = LogLevel.Info;
        Log.MessageEmitted += line =>
        {
            Console.WriteLine(line);
            System.Diagnostics.Debug.WriteLine(line);
        };

        SettingsManager = new SettingsManager();
        ConfigManager = new ConfigManager();
        ThemeManager = new ThemeManager();

        var firstRun = !File.Exists(AppPaths.SettingsPath);
        if (firstRun)
        {
            Log.Info("First run, setting up default settings.");
            try
            {
                ConfigManager.LoadFromPath(AppPaths.ConfigsPath);
            }
            catch (Exception exception)
            {
                Log.Error($"Failed to read default configs: {exception.Message}");
            }
            ConfigManager.SaveToSettings(SettingsManager);
        }
        else
        {
            ConfigManager.LoadFromSettings(SettingsManager);
            ConfigManager.MergeDefaultConfigs(SettingsManager, AppPaths.ConfigsPath);
        }

        ThemeManager.SetTheme(SettingsManager.GetString("appearance.theme", "system"));

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.MainWindow = new MainWindow(SettingsManager, ConfigManager, ThemeManager);
            desktop.MainWindow.Width = 1000;
            desktop.MainWindow.Height = 800;
            ThemeManager.RefreshThemeVariant();
        }

        base.OnFrameworkInitializationCompleted();
    }
}
