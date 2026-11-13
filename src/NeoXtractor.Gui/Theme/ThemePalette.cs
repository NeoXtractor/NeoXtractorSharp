using System.Text.Json;
using System.Text.Json.Nodes;

namespace NeoXtractor.Gui.Theme;

/// <summary>Theme metadata and color loading (gui/theme/theme_manager.py).</summary>
public static class ThemePalette
{
    public static readonly Dictionary<string, string> SystemColors = new()
    {
        ["palette.background"] = "#ffffff",
        ["palette.surface"] = "#f8f9fa",
        ["palette.surface_variant"] = "#e9ecef",
        ["palette.primary"] = "#1976d2",
        ["palette.primary_variant"] = "#1565c0",
        ["palette.secondary"] = "#424242",
        ["palette.accent"] = "#ff5722",
        ["palette.text"] = "#212121",
        ["palette.text_secondary"] = "#757575",
        ["palette.text_disabled"] = "#bdbdbd",
        ["palette.border"] = "#e0e0e0",
        ["palette.border_focus"] = "#1976d2",
        ["palette.hover"] = "#f5f5f5",
        ["palette.selected"] = "#e3f2fd",
        ["palette.pressed"] = "#bbdefb",
        ["palette.disabled"] = "#f5f5f5",
        ["palette.error"] = "#d32f2f",
        ["palette.warning"] = "#f57c00",
        ["palette.success"] = "#388e3c",
        ["palette.info"] = "#1976d2",
    };

    /// <summary>Default viewer colors used when a theme omits them (light theme).</summary>
    public static readonly Dictionary<string, string> ViewerDefaults = new()
    {
        ["hex_viewer.header_color_begin"] = "#f5f5f5",
        ["hex_viewer.header_color_end"] = "#e9ecef",
        ["hex_viewer.header_separator_color"] = "#e0e0e0",
        ["hex_viewer.header_text_color"] = "#616161",
        ["hex_viewer.address_color"] = "#1976d2",
        ["hex_viewer.hex_color"] = "#212121",
        ["hex_viewer.ascii_color"] = "#7b1fa2",
        ["hex_viewer.highlight_bg_color"] = "#fff9c4",
        ["hex_viewer.highlight_fg_color"] = "#212121",
        ["hex_viewer.selection_bg_color"] = "#bbdefb",
        ["hex_viewer.selection_fg_color"] = "#212121",
        ["hex_viewer.row_color"] = "#ffffff",
        ["hex_viewer.alternate_row_color"] = "#fafafa",

        ["code_viewer.background"] = "#ffffff",
        ["code_viewer.text"] = "#212121",
        ["code_viewer.line_number_background"] = "#f5f5f5",
        ["code_viewer.line_number_text"] = "#757575",
        ["code_viewer.current_line_background"] = "#f0f0f0",
        ["code_viewer.selection_background"] = "#bbdefb",
        ["code_viewer.selection_text"] = "#212121",
        ["code_viewer.syntax.keyword"] = "#0000ff",
        ["code_viewer.syntax.string"] = "#a31515",
        ["code_viewer.syntax.comment"] = "#008000",
        ["code_viewer.syntax.number"] = "#098658",
        ["code_viewer.syntax.function"] = "#795e26",
        ["code_viewer.syntax.type"] = "#267f99",
        ["code_viewer.syntax.operator"] = "#333333",
        ["code_viewer.syntax.preprocessor"] = "#af00db",
        ["code_viewer.syntax.escape"] = "#a31515",
        ["code_viewer.syntax.variable"] = "#001080",
        ["code_viewer.syntax.constant"] = "#0070c1",
        ["code_viewer.syntax.class"] = "#267f99",
        ["code_viewer.syntax.attribute"] = "#92c5f8",
        ["code_viewer.syntax.error"] = "#cd3131",
    };

    public sealed record ThemeInfo(string Id, string Name, string Base, string Description);

    public static Dictionary<string, string> Flatten(JsonNode? node, string prefix = "")
    {
        var result = new Dictionary<string, string>();
        if (node is not JsonObject obj)
        {
            return result;
        }
        foreach (var (key, value) in obj)
        {
            var path = prefix.Length == 0 ? key : $"{prefix}.{key}";
            if (value is JsonObject)
            {
                foreach (var (innerKey, innerValue) in Flatten(value, path))
                {
                    result[innerKey] = innerValue;
                }
            }
            else if (value is JsonValue jsonValue && jsonValue.TryGetValue<string>(out var text))
            {
                result[path] = text;
            }
        }
        return result;
    }

    public static (ThemeInfo Info, Dictionary<string, string> Colors) LoadTheme(string directory)
    {
        var definitionPath = Path.Combine(directory, "definition.json");
        if (!File.Exists(definitionPath))
        {
            throw new FileNotFoundException($"Definition file not found: {definitionPath}");
        }

        var root = JsonNode.Parse(File.ReadAllText(definitionPath)) as JsonObject ?? [];
        var id = new DirectoryInfo(directory).Name;
        var name = root["name"]?.GetValue<string>() ?? id;
        var baseName = root["base"]?.GetValue<string>() ?? "custom";
        var description = root["description"]?.GetValue<string>() ?? string.Empty;
        var colorsNode = root["colors"] ?? root;
        var colors = Flatten(colorsNode);
        return (new ThemeInfo(id, name, baseName, description), colors);
    }
}
