using System.Collections;
using System.Globalization;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using NeoXtractor.Core.Archives;
using NeoXtractor.Core.Bindict;
using NeoXtractor.Gui.Theme;

namespace NeoXtractor.Gui.Viewers;

/// <summary>Python compiled / bindict viewer (gui/widgets/viewers/pyc_viewer.py).</summary>
public sealed class PycViewer : ViewerBase
{
    private readonly TextBox _area;

    public PycViewer()
    {
        _area = new TextBox
        {
            IsReadOnly = true,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.NoWrap,
            FontFamily = new FontFamily("Consolas,monospace"),
            FontSize = 12,
            BorderThickness = new Thickness(0),
        };
        Content = new Border
        {
            Child = _area,
            BorderThickness = new Thickness(1),
            BorderBrush = ThemeBrushes.Border,
            Margin = new Thickness(4),
        };
    }

    public override string ViewerName => "Python Compiled / Dictionary";

    public override IReadOnlySet<string> AcceptedExtensions { get; } = new HashSet<string> { "pyc" };

    public override void SetFile(ArchiveEntry entry)
    {
        var parser = new BindictParser();
        if (!parser.IsBindictPyc(entry.Data))
        {
            throw new NotSupportedException("Not a supported Python compiled file.");
        }

        var values = parser.ExtractFromPyc(entry.Data);
        if (values is null)
        {
            _area.Text = "# No bindict data found.";
            return;
        }
        _area.Text = Format(values, 0);
    }

    public override void UnloadFile() => _area.Text = string.Empty;

    private static string Format(object? value, int indent)
    {
        var spaces = new string(' ', indent * 2);
        switch (value)
        {
            case null:
                return "None";
            case bool boolean:
                return boolean ? "True" : "False";
            case string text:
                return "'" + text.Replace("\\", "\\\\").Replace("'", "\\'") + "'";
            case double number:
                return number.ToString("R", CultureInfo.InvariantCulture);
            case float number:
                return number.ToString("R", CultureInfo.InvariantCulture);
            case IConvertible convertible:
                return convertible.ToString(CultureInfo.InvariantCulture) ?? "None";
            case IDictionary dictionary:
            {
                if (dictionary.Count == 0)
                {
                    return "{}";
                }
                var lines = new List<string>();
                foreach (DictionaryEntry pair in dictionary)
                {
                    lines.Add($"{spaces}  {Format(pair.Key, indent + 1)}: {Format(pair.Value, indent + 1)}");
                }
                return "{\n" + string.Join(",\n", lines) + $"\n{spaces}}}";
            }
            case IEnumerable enumerable:
            {
                var lines = new List<string>();
                foreach (var item in enumerable)
                {
                    lines.Add($"{spaces}  {Format(item, indent + 1)}");
                }
                return lines.Count == 0 ? "[]" : "[\n" + string.Join(",\n", lines) + $"\n{spaces}]";
            }
            default:
                return value.ToString() ?? "None";
        }
    }
}
