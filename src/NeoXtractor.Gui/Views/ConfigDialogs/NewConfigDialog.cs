using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using NeoXtractor.Core;
using NeoXtractor.Core.Npk;
using NeoXtractor.Gui.Theme;

namespace NeoXtractor.Gui.Views;

/// <summary>Dialog for creating a new game config (new_config_dialog.py).</summary>
public sealed class NewConfigDialog : Window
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

    public NewConfigDialog()
    {
        Title = "Create New Config";
        MinWidth = 300;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = ThemeBrushes.Background;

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

        var ok = new Button { Content = "Ok", MinWidth = 80, IsDefault = true };
        var cancel = new Button { Content = "Cancel", MinWidth = 80, IsCancel = true };
        ok.Click += (_, _) => ValidateAndAccept();
        cancel.Click += (_, _) => Close(false);

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8,
            Margin = new Thickness(0, 12, 0, 0),
        };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);

        Content = new StackPanel
        {
            Margin = new Thickness(16),
            Spacing = 6,
            Children = { form, buttons },
        };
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
            WwiseEventMap = _wwiseCheck.IsChecked == true,
        };
    }
}
