using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Media;
using NeoXtractor.Core;
using NeoXtractor.Core.Npk;
using NeoXtractor.Gui.Theme;

namespace NeoXtractor.Gui.Views;

/// <summary>Dialog for editing an existing game config (edit_config_dialog.py).</summary>
public sealed class EditConfigDialog : Window
{
    private readonly TextBox _nameBox = new();
    private readonly NumericUpDown _infoSizeBox = new()
    {
        Minimum = 0,
        Maximum = 999999,
        Increment = 1,
        Value = 0,
    };
    private readonly NumericUpDown _keyBox = new()
    {
        Minimum = int.MinValue,
        Maximum = int.MaxValue,
        Increment = 1,
        Value = 0,
    };
    private readonly CheckBox _wwiseCheck = new()
    {
        Content = "Identity V special mode (dual IDX merge, path restore, bank expansion, Wwise event names)",
    };
    private readonly ObservableCollection<MapRow> _rows = [];
    private readonly ListBox _mapList = new();
    private readonly NpkEntryPathList? _entryPathList;

    public EditConfigDialog(GameConfig config)
    {
        Title = $"Edit Config: {config.Name}";
        MinWidth = 500;
        MinHeight = 400;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = ThemeBrushes.Background;

        _entryPathList = config.EntryPathList;
        _nameBox.Text = config.Name;
        _infoSizeBox.Value = config.ReadOptions?.InfoSize ?? 0;
        _keyBox.Value = config.ReadOptions?.DecryptionKey is { } key ? unchecked((int)key) : 0;
        _wwiseCheck.IsChecked = config.WwiseEventMap;

        foreach (var (signature, name) in config.EntrySignatureNameMap)
        {
            _rows.Add(new MapRow { Signature = signature, FileName = name });
        }

        var form = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*"),
            RowDefinitions = new RowDefinitions("Auto,Auto,Auto,Auto"),
            ColumnSpacing = 8,
            RowSpacing = 6,
        };
        AddFormRow(form, 0, "Config Name:", _nameBox);
        AddFormRow(form, 1, "Info Size (0 for auto determine):", _infoSizeBox);
        AddFormRow(form, 2, "Decryption Key (Use 0 for no key):", _keyBox);
        Grid.SetRow(_wwiseCheck, 3);
        Grid.SetColumn(_wwiseCheck, 1);
        form.Children.Add(_wwiseCheck);

        _mapList.ItemsSource = _rows;
        _mapList.ItemTemplate = new FuncDataTemplate<MapRow>((row, _) => BuildMapRowTemplate());

        var mapLabel = new TextBlock
        {
            Text = "Entry Signature Name Map:",
            Foreground = ThemeBrushes.Text,
            Margin = new Thickness(0, 10, 0, 4),
        };

        var addRow = new Button { Content = "Add Row" };
        addRow.Click += (_, _) => _rows.Add(new MapRow());
        var deleteRow = new Button { Content = "Delete Selected Row" };
        deleteRow.Click += (_, _) =>
        {
            if (_mapList.SelectedItem is MapRow row)
            {
                _rows.Remove(row);
            }
        };
        var tableButtons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Margin = new Thickness(0, 6, 0, 0),
        };
        tableButtons.Children.Add(addRow);
        tableButtons.Children.Add(deleteRow);

        var ok = new Button { Content = "Ok", MinWidth = 80, IsDefault = true };
        var cancel = new Button { Content = "Cancel", MinWidth = 80, IsCancel = true };
        ok.Click += (_, _) => ValidateAndAccept();
        cancel.Click += (_, _) => Close(false);
        var dialogButtons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8,
            Margin = new Thickness(0, 10, 0, 0),
        };
        dialogButtons.Children.Add(ok);
        dialogButtons.Children.Add(cancel);

        var layout = new Grid
        {
            Margin = new Thickness(16),
            RowDefinitions = new RowDefinitions("Auto,Auto,*,Auto,Auto"),
        };
        Grid.SetRow(form, 0);
        layout.Children.Add(form);
        Grid.SetRow(mapLabel, 1);
        layout.Children.Add(mapLabel);
        Grid.SetRow(_mapList, 2);
        layout.Children.Add(_mapList);
        Grid.SetRow(tableButtons, 3);
        layout.Children.Add(tableButtons);
        Grid.SetRow(dialogButtons, 4);
        layout.Children.Add(dialogButtons);

        Content = layout;
    }

    private static Control BuildMapRowTemplate()
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*"), ColumnSpacing = 6 };
        var signature = new TextBox { Margin = new Thickness(0, 2) };
        signature.Bind(TextBox.TextProperty, new Binding(nameof(MapRow.Signature))
        {
            Mode = BindingMode.TwoWay,
        });
        Grid.SetColumn(signature, 0);
        grid.Children.Add(signature);

        var fileName = new TextBox { Margin = new Thickness(0, 2) };
        fileName.Bind(TextBox.TextProperty, new Binding(nameof(MapRow.FileName))
        {
            Mode = BindingMode.TwoWay,
        });
        Grid.SetColumn(fileName, 1);
        grid.Children.Add(fileName);
        return grid;
    }

    private static void AddFormRow(Grid grid, int row, string label, Control control)
    {
        var text = new TextBlock
        {
            Text = label,
            Foreground = ThemeBrushes.Text,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetRow(text, row);
        Grid.SetColumn(text, 0);
        grid.Children.Add(text);

        Grid.SetRow(control, row);
        Grid.SetColumn(control, 1);
        grid.Children.Add(control);
    }

    private void ValidateAndAccept()
    {
        if (string.IsNullOrWhiteSpace(_nameBox.Text))
        {
            _nameBox.BorderBrush = Brushes.Red;
            _nameBox.Focus();
            return;
        }
        Close(true);
    }

    public GameConfig GetConfig()
    {
        var map = new Dictionary<string, string>();
        foreach (var row in _rows)
        {
            var signature = row.Signature.Trim();
            var fileName = row.FileName.Trim();
            if (signature.Length > 0 && fileName.Length > 0)
            {
                map[signature] = fileName;
            }
        }

        var infoSize = (int)(_infoSizeBox.Value ?? 0);
        var decryptionKey = (int)(_keyBox.Value ?? 0);

        return new GameConfig
        {
            Name = _nameBox.Text?.Trim() ?? string.Empty,
            ReadOptions = new NpkReadOptions
            {
                DecryptionKey = decryptionKey == 0 ? null : unchecked((uint)decryptionKey),
                InfoSize = infoSize == 0 ? null : infoSize,
            },
            EntrySignatureNameMap = map,
            EntryPathList = _entryPathList,
            WwiseEventMap = _wwiseCheck.IsChecked == true,
        };
    }

    private sealed class MapRow
    {
        public string Signature { get; set; } = string.Empty;
        public string FileName { get; set; } = string.Empty;
    }
}
