using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using NeoXtractor.Core.Archives;
using NeoXtractor.Gui.Theme;

namespace NeoXtractor.Gui.Viewers;

/// <summary>Hex viewer (gui/widgets/viewers/hex_viewer).</summary>
public sealed class HexViewer : ViewerBase
{
    private static readonly string[] InspectorNames =
    [
        "binary", "octal", "uint8", "int8", "uint16", "int16",
        "uint32", "int32", "uint64", "int64", "float32", "float64",
    ];

    private readonly HexCanvas _canvas = new();
    private readonly ScrollBar _verticalScroll = new()
    {
        Orientation = Orientation.Vertical,
        Width = 14,
        Minimum = 0,
    };

    private readonly ScrollBar _horizontalScroll = new()
    {
        Orientation = Orientation.Horizontal,
        Height = 14,
        Minimum = 0,
    };

    private readonly Dictionary<string, TextBlock> _inspector = [];
    private readonly TextBlock _cursorLocation = new() { Text = "Line: 1, Column: 1" };
    private readonly TextBlock _selectionInfo = new() { Text = string.Empty };
    private readonly TextBlock _totalBytes = new() { Text = "0 bytes in total" };
    private readonly ComboBox _addrBase;
    private readonly ComboBox _bytesPerLine;
    private readonly CheckBox _asciiView;
    private readonly CheckBox _littleEndian;
    private readonly Control _inspectorPanel;
    private byte[] _data = [];
    private bool _syncingScrollBars;

    public HexViewer()
    {
        _canvas.ViewportChanged += (_, _) => SyncScrollBars();
        _canvas.CaretMoved += (_, _) => UpdateCursorLocation();

        _verticalScroll.PropertyChanged += (_, e) =>
        {
            if (!_syncingScrollBars && e.Property == RangeBase.ValueProperty)
            {
                _canvas.TopRow = (int)Math.Round(_verticalScroll.Value);
            }
        };
        _horizontalScroll.PropertyChanged += (_, e) =>
        {
            if (!_syncingScrollBars && e.Property == RangeBase.ValueProperty)
            {
                _canvas.HorizontalOffset = _horizontalScroll.Value;
            }
        };

        _asciiView = new CheckBox { Content = "ASCII View", IsChecked = true };
        _asciiView.IsCheckedChanged += (_, _) => _canvas.ShowAscii = _asciiView.IsChecked == true;

        var inspectorToggle = new CheckBox { Content = "Data Inspector", IsChecked = true };
        inspectorToggle.IsCheckedChanged += (_, _) =>
        {
            if (_inspectorPanel is not null)
            {
                _inspectorPanel.IsVisible = inspectorToggle.IsChecked == true;
            }
        };

        _addrBase = new ComboBox
        {
            ItemsSource = new[] { "Hexadecimal", "Decimal", "Octal" },
            SelectedIndex = 0,
            MinWidth = 110,
        };
        _addrBase.SelectionChanged += (_, _) => _canvas.AddressBase = _addrBase.SelectedIndex switch
        {
            1 => HexAddressBase.Decimal,
            2 => HexAddressBase.Octal,
            _ => HexAddressBase.Hexadecimal,
        };

        _bytesPerLine = new ComboBox
        {
            ItemsSource = new[] { "8", "16", "32", "64" },
            SelectedIndex = 1,
            MinWidth = 70,
        };
        _bytesPerLine.SelectionChanged += (_, _) =>
        {
            if (_bytesPerLine.SelectedItem is string text && int.TryParse(text, out var value))
            {
                _canvas.BytesPerLine = value;
            }
        };

        var toolbar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            Margin = new Thickness(0, 0, 0, 6),
        };
        toolbar.Children.Add(_asciiView);
        toolbar.Children.Add(inspectorToggle);
        toolbar.Children.Add(new TextBlock { Text = "Address Base:", VerticalAlignment = VerticalAlignment.Center });
        toolbar.Children.Add(_addrBase);
        toolbar.Children.Add(new TextBlock { Text = "Bytes per Line:", VerticalAlignment = VerticalAlignment.Center });
        toolbar.Children.Add(_bytesPerLine);

        var inspectorLayout = new StackPanel { Spacing = 3 };
        inspectorLayout.Children.Add(new TextBlock
        {
            Text = "Data Inspector",
            FontWeight = FontWeight.Bold,
        });
        foreach (var name in InspectorNames)
        {
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
            row.Children.Add(new TextBlock { Text = name + ": ", Foreground = ThemeBrushes.TextSecondary });
            var value = new TextBlock
            {
                TextAlignment = TextAlignment.Right,
                FontFamily = new FontFamily("Space Mono,Consolas,monospace"),
            };
            Grid.SetColumn(value, 1);
            row.Children.Add(value);
            _inspector[name] = value;
            inspectorLayout.Children.Add(row);
        }
        _littleEndian = new CheckBox { Content = "Little Endian", IsChecked = true };
        _littleEndian.IsCheckedChanged += (_, _) => UpdateInspector();
        inspectorLayout.Children.Add(_littleEndian);
        _inspectorPanel = new Border
        {
            Child = inspectorLayout,
            Padding = new Thickness(8),
            MinWidth = 170,
        };

        var status = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
            Margin = new Thickness(0, 6, 0, 0),
        };
        status.Children.Add(_cursorLocation);
        Grid.SetColumn(_selectionInfo, 1);
        _selectionInfo.Margin = new Thickness(16, 0, 0, 0);
        _selectionInfo.Foreground = ThemeBrushes.TextSecondary;
        status.Children.Add(_selectionInfo);
        Grid.SetColumn(_totalBytes, 2);
        status.Children.Add(_totalBytes);

        var textHost = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            RowDefinitions = new RowDefinitions("*,Auto"),
        };
        textHost.Children.Add(new Border
        {
            Child = _canvas,
            BorderThickness = new Thickness(1),
            BorderBrush = ThemeBrushes.Border,
        });
        Grid.SetRow(_verticalScroll, 0);
        Grid.SetColumn(_verticalScroll, 1);
        textHost.Children.Add(_verticalScroll);
        Grid.SetRow(_horizontalScroll, 1);
        Grid.SetColumn(_horizontalScroll, 0);
        textHost.Children.Add(_horizontalScroll);

        var center = new Grid { ColumnDefinitions = new ColumnDefinitions("*,8,Auto") };
        center.Children.Add(textHost);
        Grid.SetColumn(_inspectorPanel, 2);
        center.Children.Add(_inspectorPanel);

        var layout = new Grid
        {
            RowDefinitions = new RowDefinitions("Auto,*,Auto"),
            Margin = new Thickness(4),
        };
        layout.Children.Add(toolbar);
        Grid.SetRow(center, 1);
        layout.Children.Add(center);
        Grid.SetRow(status, 2);
        layout.Children.Add(status);

        Content = layout;
    }

    public override string ViewerName => "Hex Viewer";

    public override bool AllowUnsupportedExtensions => true;

    public override void SetFile(ArchiveEntry entry)
    {
        _data = entry.Data;
        _canvas.SetData(_data);
        _totalBytes.Text = $"{_data.Length} bytes in total";
        UpdateCursorLocation();
        SyncScrollBars();
    }

    public override void UnloadFile()
    {
        _data = [];
        _canvas.Clear();
        _totalBytes.Text = "0 bytes in total";
        UpdateCursorLocation();
        SyncScrollBars();
    }

    private void SyncScrollBars()
    {
        if (_syncingScrollBars)
        {
            return;
        }

        _syncingScrollBars = true;
        try
        {
            var rows = _canvas.RowCount;
            var visibleRows = _canvas.VisibleRowCount;
            _verticalScroll.Maximum = Math.Max(0, rows - visibleRows);
            _verticalScroll.ViewportSize = Math.Max(1, visibleRows);
            _verticalScroll.Value = Math.Min(_verticalScroll.Maximum, _canvas.TopRow);
            _verticalScroll.IsVisible = _verticalScroll.Maximum > 0;

            var content = _canvas.ContentWidth;
            var viewport = _canvas.ViewportWidth;
            _horizontalScroll.Maximum = Math.Max(0, content - viewport);
            _horizontalScroll.ViewportSize = Math.Max(1, viewport);
            _horizontalScroll.Value = Math.Min(_horizontalScroll.Maximum, _canvas.HorizontalOffset);
            _horizontalScroll.IsVisible = _horizontalScroll.Maximum > 0;
        }
        finally
        {
            _syncingScrollBars = false;
        }
    }

    private void UpdateCursorLocation()
    {
        if (_data.Length == 0 || _canvas.CaretOffset < 0)
        {
            _cursorLocation.Text = "Line: 1, Column: 1";
            _selectionInfo.Text = string.Empty;
            UpdateInspector();
            return;
        }

        var offset = _canvas.CaretOffset;
        var line = _canvas.BytesPerLine == 0 ? 1 : offset / _canvas.BytesPerLine + 1;
        var column = offset % _canvas.BytesPerLine + 1;
        _cursorLocation.Text = $"Line: {line}, Column: {column}";
        _selectionInfo.Text = _canvas.HasSelection
            ? $"Selection: {_canvas.SelectionLength} bytes (0x{_canvas.SelectionStart:x}-0x{_canvas.SelectionEnd - 1:x})"
            : string.Empty;
        UpdateInspector();
    }

    private void UpdateInspector()
    {
        if (_data.Length == 0 || _canvas.CaretOffset < 0)
        {
            foreach (var label in _inspector.Values)
            {
                label.Text = "--";
            }
            return;
        }

        var position = _canvas.CaretOffset;
        var little = _littleEndian.IsChecked == true;
        var value = _data[position];
        Set("binary", Convert.ToString(value, 2).PadLeft(8, '0'));
        Set("octal", Convert.ToString(value, 8).PadLeft(3, '0'));
        Set("uint8", value.ToString(CultureInfo.InvariantCulture));
        Set("int8", ((sbyte)value).ToString(CultureInfo.InvariantCulture));
        Set("uint16", ReadInteger(position, 2, little, false));
        Set("int16", ReadInteger(position, 2, little, true));
        Set("uint32", ReadInteger(position, 4, little, false));
        Set("int32", ReadInteger(position, 4, little, true));
        Set("uint64", ReadInteger(position, 8, little, false));
        Set("int64", ReadInteger(position, 8, little, true));
        Set("float32", ReadFloat(position, 4, little));
        Set("float64", ReadFloat(position, 8, little));

        void Set(string name, string text)
        {
            if (_inspector.TryGetValue(name, out var label))
            {
                label.Text = text;
            }
        }
    }

    private string ReadInteger(int position, int size, bool little, bool signed)
    {
        if (position + size > _data.Length)
        {
            return "--";
        }
        var buffer = new byte[8];
        _data.AsSpan(position, size).CopyTo(buffer);
        if (!little)
        {
            Array.Reverse(buffer, 0, size);
        }
        var unsigned = BitConverter.ToUInt64(buffer);
        if (!signed)
        {
            return unsigned.ToString(CultureInfo.InvariantCulture);
        }
        var signedValue = size switch
        {
            1 => (long)(sbyte)buffer[0],
            2 => (short)unsigned,
            4 => (int)unsigned,
            _ => (long)unsigned,
        };
        return signedValue.ToString(CultureInfo.InvariantCulture);
    }

    private string ReadFloat(int position, int size, bool little)
    {
        if (position + size > _data.Length)
        {
            return "--";
        }
        var bytes = _data.AsSpan(position, size).ToArray();
        if (!little)
        {
            Array.Reverse(bytes);
        }
        return size == 4
            ? BitConverter.ToSingle(bytes).ToString("G", CultureInfo.InvariantCulture)
            : BitConverter.ToDouble(bytes).ToString("G", CultureInfo.InvariantCulture);
    }
}
