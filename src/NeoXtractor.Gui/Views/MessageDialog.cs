using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using NeoXtractor.Gui.Theme;

namespace NeoXtractor.Gui.Views;

/// <summary>Shared message box and text prompt dialogs.</summary>
public static class MessageDialog
{
    /// <summary>Show a modal message box; returns true when the user confirms.</summary>
    public static async Task<bool> ShowAsync(Window owner, string title, string text, bool okOnly = true)
    {
        var window = new Window
        {
            Title = title,
            Width = 420,
            Height = 160,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = ThemeBrushes.Background,
        };

        var ok = new Button { Content = "Ok", MinWidth = 80, IsDefault = true };
        var cancel = new Button { Content = "Cancel", MinWidth = 80, IsCancel = true };
        ok.Click += (_, _) => window.Close(true);
        cancel.Click += (_, _) => window.Close(false);

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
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
            Spacing = 16,
            Children =
            {
                new TextBlock
                {
                    Text = text,
                    Foreground = ThemeBrushes.Text,
                    TextWrapping = TextWrapping.Wrap,
                },
                buttons,
            },
        };

        return await window.ShowDialog<bool>(owner);
    }

    /// <summary>Show a modal text prompt; returns the entered text or null when cancelled.</summary>
    public static async Task<string?> PromptAsync(Window owner, string title, string label, string initial)
    {
        var window = new Window
        {
            Title = title,
            Width = 420,
            Height = 170,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = ThemeBrushes.Background,
        };

        var input = new TextBox { Text = initial };
        var ok = new Button { Content = "Ok", MinWidth = 80, IsDefault = true };
        var cancel = new Button { Content = "Cancel", MinWidth = 80, IsCancel = true };
        ok.Click += (_, _) => window.Close(input.Text);
        cancel.Click += (_, _) => window.Close(null);

        window.Content = new StackPanel
        {
            Margin = new Thickness(16),
            Spacing = 10,
            Children =
            {
                new TextBlock { Text = label, Foreground = ThemeBrushes.Text },
                input,
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Spacing = 8,
                    Children = { ok, cancel },
                },
            },
        };

        return await window.ShowDialog<string?>(owner);
    }
}
