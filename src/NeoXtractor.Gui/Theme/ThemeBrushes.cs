using Avalonia;
using Avalonia.Media;
using Avalonia.Styling;

namespace NeoXtractor.Gui.Theme;

/// <summary>Dynamic theme brush helpers for code-built viewer UI.</summary>
public static class ThemeBrushes
{
    public static IBrush Background => Get("BackgroundBrush", "#ffffff");

    public static IBrush Surface => Get("SurfaceBrush", "#f8f9fa");

    public static IBrush SurfaceVariant => Get("SurfaceVariantBrush", "#e9ecef");

    public static IBrush Text => Get("TextBrush", "#212121");

    public static IBrush TextSecondary => Get("TextSecondaryBrush", "#757575");

    public static IBrush Border => Get("BorderBrush", "#e0e0e0");

    public static IBrush Primary => Get("PrimaryBrush", "#1976d2");

    public static IBrush Error => Get("ErrorBrush", "#d32f2f");

    public static IBrush Success => Get("SuccessBrush", "#388e3c");

    public static IBrush HexBackground => Get("HexRowBrush", "#ffffff");

    public static IBrush HexAlternateRow => Get("HexAlternateRowBrush", "#fafafa");

    public static IBrush HexAddress => Get("HexAddressBrush", "#1976d2");

    public static IBrush HexText => Get("HexTextBrush", "#212121");

    public static IBrush HexAscii => Get("HexAsciiBrush", "#7b1fa2");

    public static IBrush HexHeaderText => Get("HexHeaderTextBrush", "#616161");

    public static IBrush HexSelectionBackground => Get("HexSelectionBgBrush", "#bbdefb");

    public static IBrush HexSelectionForeground => Get("HexSelectionFgBrush", "#212121");

    public static IBrush HexHighlightBackground => Get("HexHighlightBgBrush", "#fff9c4");

    public static IBrush HexHighlightForeground => Get("HexHighlightFgBrush", "#212121");

    public static IBrush CodeBackground => Get("CodeBackgroundBrush", "#ffffff");

    public static IBrush CodeText => Get("CodeTextBrush", "#212121");

    public static IBrush CodeLineNumberBackground => Get("CodeLineNumberBackgroundBrush", "#f5f5f5");

    public static IBrush CodeLineNumberText => Get("CodeLineNumberTextBrush", "#757575");

    private static IBrush Get(string key, string fallback)
    {
        if (Application.Current is { } app &&
            app.TryGetResource(key, app.ActualThemeVariant, out var value) &&
            value is IBrush brush)
        {
            return brush;
        }
        return new SolidColorBrush(Color.Parse(fallback));
    }
}
