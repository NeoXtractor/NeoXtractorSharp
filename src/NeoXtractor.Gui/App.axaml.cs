using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using NeoXtractor.Core.Infrastructure;
using NeoXtractor.Core.Plugins;
using NeoXtractor.Gui.Abstractions;
using NeoXtractor.Gui.Settings;
using NeoXtractor.Gui.Theme;

namespace NeoXtractor.Gui;

public partial class App : Application
{
    public SettingsManager SettingsManager { get; private set; } = null!;

    public ConfigManager ConfigManager { get; private set; } = null!;

    public ThemeManager ThemeManager { get; private set; } = null!;

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    /// <summary>
    /// Adds the built-in game definitions plus any assemblies dropped into
    /// <c>plugins/game_types</c>. Existing configs keep their saved values.
    /// </summary>
    private void MergeGamePlugins()
    {
        try
        {
            var merged = ConfigManager.MergePluginConfigs(SettingsManager, GamePlugins.CreateConfigs());
            if (merged > 0)
            {
                Log.Info($"Merged {merged} game definition(s) from plugins.");
            }
        }
        catch (Exception exception)
        {
            Log.Error($"Failed to load game plugins: {exception.Message}");
        }
    }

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

        // Plugins that ship UI must use the host's Avalonia types instead of
        // loading a second copy with a different Window identity.
        GamePlugins.SharedTypes =
        [
            typeof(GamePlugin),
            typeof(IGameUiExtension),
            typeof(Avalonia.Controls.Window),
            typeof(Avalonia.Controls.Control),
        ];

        var firstRun = !File.Exists(AppPaths.SettingsPath);
        if (firstRun)
        {
            Log.Info("First run, setting up default settings.");
        }
        else
        {
            ConfigManager.LoadFromSettings(SettingsManager);
        }

        MergeGamePlugins();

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
