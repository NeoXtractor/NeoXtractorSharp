using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media;
using Avalonia.Styling;
using NeoXtractor.Core.Infrastructure;

namespace NeoXtractor.Gui.Theme;

/// <summary>Central theme manager (gui/theme/theme_manager.py) for Avalonia resources.</summary>
public sealed class ThemeManager
{
    public static ThemeManager? Instance { get; private set; }

    private static readonly Dictionary<string, string> BrushKeys = new()
    {
        ["palette.background"] = "BackgroundBrush",
        ["palette.surface"] = "SurfaceBrush",
        ["palette.surface_variant"] = "SurfaceVariantBrush",
        ["palette.primary"] = "PrimaryBrush",
        ["palette.primary_variant"] = "PrimaryVariantBrush",
        ["palette.secondary"] = "SecondaryBrush",
        ["palette.accent"] = "AccentBrush",
        ["palette.text"] = "TextBrush",
        ["palette.text_secondary"] = "TextSecondaryBrush",
        ["palette.text_disabled"] = "TextDisabledBrush",
        ["palette.border"] = "BorderBrush",
        ["palette.border_focus"] = "BorderFocusBrush",
        ["palette.hover"] = "HoverBrush",
        ["palette.selected"] = "SelectedBrush",
        ["palette.pressed"] = "PressedBrush",
        ["palette.disabled"] = "DisabledBrush",
        ["palette.error"] = "ErrorBrush",
        ["palette.warning"] = "WarningBrush",
        ["palette.success"] = "SuccessBrush",
        ["palette.info"] = "InfoBrush",
    };

    private readonly Dictionary<string, ThemePalette.ThemeInfo> _themes = [];
    private readonly Dictionary<string, Dictionary<string, string>> _themeColors = [];
    private Dictionary<string, string>? _activeColors;

    public string? CurrentTheme { get; private set; }

    public event EventHandler<string>? ThemeChanged;

    public ThemeManager()
    {
        Instance = this;
        LoadThemeDefinitions();
        ApplyResources(SystemColors());
    }

    public IReadOnlyDictionary<string, ThemePalette.ThemeInfo> AvailableThemes => _themes;

    public ThemePalette.ThemeInfo? GetThemeInfo(string id) =>
        _themes.TryGetValue(id, out var info) ? info : null;

    private Dictionary<string, string> SystemColors()
    {
        var colors = new Dictionary<string, string>(ThemePalette.SystemColors);
        foreach (var (key, value) in ThemePalette.ViewerDefaults)
        {
            colors[key] = value;
        }
        return colors;
    }

    private void LoadThemeDefinitions()
    {
        var path = Settings.AppPaths.ThemesPath;
        if (!Directory.Exists(path))
        {
            Log.Warning($"Themes directory not found: {path}");
            return;
        }

        foreach (var directory in Directory.EnumerateDirectories(path))
        {
            var id = Path.GetFileName(directory);
            if (string.Equals(id, "system", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            try
            {
                var (info, colors) = ThemePalette.LoadTheme(directory);
                _themes[id] = info;
                _themeColors[id] = colors;
            }
            catch (Exception exception)
            {
                Log.Error($"Failed to load theme {id}: {exception.Message}");
            }
        }

        Log.Info($"Loaded {_themes.Count} themes from files");
    }

    public void SetTheme(string? theme)
    {
        if (string.Equals(theme, CurrentTheme, StringComparison.Ordinal) ||
            (theme is null or "system" && CurrentTheme is null))
        {
            return;
        }

        var id = theme is null or "system" ? null : theme;
        CurrentTheme = id;

        if (id is not null && _themeColors.TryGetValue(id, out var colors))
        {
            var merged = new Dictionary<string, string>(colors);
            foreach (var (key, value) in ThemePalette.ViewerDefaults)
            {
                merged.TryAdd(key, value);
            }
            foreach (var (key, value) in ThemePalette.SystemColors)
            {
                merged.TryAdd(key, value);
            }
            ApplyResources(merged);
        }
        else
        {
            ApplyResources(SystemColors());
        }

        ThemeChanged?.Invoke(this, id ?? "system");
    }

    private void ApplyResources(Dictionary<string, string> colors)
    {
        _activeColors = colors;
        var app = Application.Current;
        if (app is null)
        {
            return;
        }

        foreach (var (path, key) in BrushKeys)
        {
            app.Resources[key] = new SolidColorBrush(ParseColor(colors, path));
        }

        app.Resources["HexHeaderBeginBrush"] = new SolidColorBrush(
            ParseColor(colors, "hex_viewer.header_color_begin"));
        app.Resources["HexHeaderEndBrush"] = new SolidColorBrush(
            ParseColor(colors, "hex_viewer.header_color_end"));
        app.Resources["HexHeaderSeparatorBrush"] = new SolidColorBrush(
            ParseColor(colors, "hex_viewer.header_separator_color"));
        app.Resources["HexAddressBrush"] = new SolidColorBrush(
            ParseColor(colors, "hex_viewer.address_color"));
        app.Resources["HexTextBrush"] = new SolidColorBrush(
            ParseColor(colors, "hex_viewer.hex_color"));
        app.Resources["HexAsciiBrush"] = new SolidColorBrush(
            ParseColor(colors, "hex_viewer.ascii_color"));
        app.Resources["HexRowBrush"] = new SolidColorBrush(
            ParseColor(colors, "hex_viewer.row_color"));
        app.Resources["HexAlternateRowBrush"] = new SolidColorBrush(
            ParseColor(colors, "hex_viewer.alternate_row_color"));
        app.Resources["HexHeaderTextBrush"] = new SolidColorBrush(
            ParseColor(colors, "hex_viewer.header_text_color"));
        // Byte selection and caret highlight are drawn by HexCanvas.
        app.Resources["HexSelectionBgBrush"] = new SolidColorBrush(
            ParseColor(colors, "hex_viewer.selection_bg_color"));
        app.Resources["HexSelectionFgBrush"] = new SolidColorBrush(
            ParseColor(colors, "hex_viewer.selection_fg_color"));
        app.Resources["HexHighlightBgBrush"] = new SolidColorBrush(
            ParseColor(colors, "hex_viewer.highlight_bg_color"));
        app.Resources["HexHighlightFgBrush"] = new SolidColorBrush(
            ParseColor(colors, "hex_viewer.highlight_fg_color"));
        app.Resources["CodeBackgroundBrush"] = new SolidColorBrush(
            ParseColor(colors, "code_viewer.background"));
        app.Resources["CodeTextBrush"] = new SolidColorBrush(
            ParseColor(colors, "code_viewer.text"));
        app.Resources["CodeLineNumberBackgroundBrush"] = new SolidColorBrush(
            ParseColor(colors, "code_viewer.line_number_background"));
        app.Resources["CodeLineNumberTextBrush"] = new SolidColorBrush(
            ParseColor(colors, "code_viewer.line_number_text"));

        if (app.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop &&
            desktop.MainWindow is { } window)
        {
            window.RequestedThemeVariant = IsDark(colors) ? ThemeVariant.Dark : ThemeVariant.Light;
        }
    }

    /// <summary>Re-applies the theme variant once the main window exists.</summary>
    public void RefreshThemeVariant()
    {
        if (_activeColors is not null &&
            Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop &&
            desktop.MainWindow is { } window)
        {
            window.RequestedThemeVariant = IsDark(_activeColors) ? ThemeVariant.Dark : ThemeVariant.Light;
        }
    }

    private static bool IsDark(Dictionary<string, string> colors) =>
        string.Equals(colors.GetValueOrDefault("palette.background"), "#1e1e1e",
            StringComparison.OrdinalIgnoreCase);

    private Color ParseColor(Dictionary<string, string> colors, string path)
    {
        var text = colors.GetValueOrDefault(path) ?? "#000000";
        try
        {
            return Color.Parse(text);
        }
        catch (FormatException)
        {
            return Colors.Black;
        }
    }

    public string? GetColor(string colorPath, string? fallback = null)
    {
        if (_activeColors is not null && _activeColors.TryGetValue(colorPath, out var value))
        {
            return value;
        }
        return ThemePalette.ViewerDefaults.TryGetValue(colorPath, out var viewerDefault)
            ? viewerDefault
            : fallback;
    }

    public Color GetColorValue(string colorPath, string fallback = "#000000")
    {
        var text = GetColor(colorPath, fallback) ?? fallback;
        try
        {
            return Color.Parse(text);
        }
        catch (FormatException)
        {
            return Colors.Black;
        }
    }
}
