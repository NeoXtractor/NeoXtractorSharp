using Avalonia;
using Avalonia.Controls;
using NeoXtractor.Gui.Theme;

namespace NeoXtractor.Gui.Services;

internal static class WindowDialogs
{
    public static Task<bool> ShowMessageAsync(Window owner, string title, string text, bool okOnly)
    {
        var window = new Window
        {
            Title = title,
            // Let the dialog shrink to its content; the old fixed 420x160 left a
            // mostly empty box for one-line messages.
            SizeToContent = SizeToContent.WidthAndHeight,
            MinWidth = 320,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = ThemeBrushes.Background,
        };

        var ok = new Button { Content = "Ok", MinWidth = 72, IsDefault = true };
        var cancel = new Button { Content = "Cancel", MinWidth = 72, IsCancel = true };
        ok.Click += (_, _) => window.Close(true);
        cancel.Click += (_, _) => window.Close(false);

        var buttons = new StackPanel
        {
            Orientation = Avalonia.Layout.Orientation.Horizontal,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right,
            Spacing = 8,
        };
        buttons.Children.Add(ok);
        if (!okOnly)
        {
            buttons.Children.Add(cancel);
        }

        window.Content = new StackPanel
        {
            Margin = new Thickness(16),
            Spacing = 12,
            Children =
            {
                new TextBlock
                {
                    Text = text,
                    TextWrapping = Avalonia.Media.TextWrapping.Wrap,
                    MaxWidth = 460,
                },
                buttons,
            },
        };

        return window.ShowDialog<bool>(owner);
    }

    public static Task<string?> PromptAsync(Window owner, string title, string label, string initial)
    {
        var window = new Window
        {
            Title = title,
            SizeToContent = SizeToContent.WidthAndHeight,
            MinWidth = 320,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = ThemeBrushes.Background,
        };
        var input = new TextBox { Text = initial, MinWidth = 280 };
        var ok = new Button { Content = "Ok", MinWidth = 72, IsDefault = true };
        var cancel = new Button { Content = "Cancel", MinWidth = 72, IsCancel = true };
        ok.Click += (_, _) => window.Close(input.Text);
        cancel.Click += (_, _) => window.Close(null);
        window.Content = new StackPanel
        {
            Margin = new Thickness(16),
            Spacing = 10,
            Children =
            {
                new TextBlock { Text = label },
                input,
                new StackPanel
                {
                    Orientation = Avalonia.Layout.Orientation.Horizontal,
                    HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right,
                    Spacing = 8,
                    Children = { ok, cancel },
                },
            },
        };
        return window.ShowDialog<string?>(owner);
    }
}
