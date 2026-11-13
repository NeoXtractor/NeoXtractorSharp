namespace NeoXtractor.Gui.Settings;

/// <summary>Filesystem locations used by the GUI (core.utils.get_application_path).</summary>
public static class AppPaths
{
    public static string ApplicationPath { get; } = AppContext.BaseDirectory;

    public static string ConfigsPath => Path.Combine(ApplicationPath, "configs");

    public static string ThemesPath => Path.Combine(ApplicationPath, "data", "themes");

    public static string FontsPath => Path.Combine(ApplicationPath, "data", "fonts");

    public static string SettingsPath => Path.GetFullPath("settings.json");
}
