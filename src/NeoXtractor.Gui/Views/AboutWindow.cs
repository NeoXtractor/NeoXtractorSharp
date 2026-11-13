using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using NeoXtractor.Core.Infrastructure;
using NeoXtractor.Gui.Theme;

namespace NeoXtractor.Gui.Views;

/// <summary>About window (gui/windows/about_window.py).</summary>
public sealed class AboutWindow : Window
{
    private static readonly FontFamily OrbitronFont =
        new("avares://NeoXtractor.Gui/Assets/Fonts/orbitron-latin-400-normal.ttf#Orbitron");

    private static readonly FontFamily RobotoFont =
        new("avares://NeoXtractor.Gui/Assets/Fonts/Roboto-Regular.ttf#Roboto");

    public AboutWindow()
    {
        Title = "About NeoXtractor";
        Width = 450;
        Height = 300;
        CanResize = false;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = ThemeBrushes.Background;

        var layout = new Grid
        {
            Margin = new Thickness(16),
            RowDefinitions = new RowDefinitions("Auto,Auto,Auto,Auto,*,Auto"),
        };

        layout.Children.Add(BuildLogo());

        var description = new TextBlock
        {
            Text = "A tool for extracting data from NPK files.",
            Foreground = ThemeBrushes.Text,
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 10, 0, 0),
        };
        Grid.SetRow(description, 1);
        layout.Children.Add(description);

        var copyright = new TextBlock
        {
            Text = "© 2026 MarcosVLl2 & contributors\n"
                + "NeoX is an game engine developed by Netease. NeoXtractor is not affiliated with Netease.\n"
                + "This project is limited for educational purposes.",
            Foreground = ThemeBrushes.Text,
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 6, 0, 0),
        };
        Grid.SetRow(copyright, 2);
        layout.Children.Add(copyright);

        var buildInfo = BuildBuildInfo();
        Grid.SetRow(buildInfo, 3);
        layout.Children.Add(buildInfo);

        var close = new Button { Content = "Close", HorizontalAlignment = HorizontalAlignment.Stretch };
        close.Click += (_, _) => Close();
        Grid.SetRow(close, 5);
        layout.Children.Add(close);

        Content = layout;
    }

    private static Control BuildLogo()
    {
        var versionText = string.IsNullOrEmpty(BuildInfo.Version) ? "DEV" : $"v{BuildInfo.Version}";

        var logo = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        logo.Children.Add(new TextBlock
        {
            Text = "Neo",
            FontFamily = OrbitronFont,
            FontSize = 24,
            Foreground = ThemeBrushes.Text,
            VerticalAlignment = VerticalAlignment.Center,
        });
        logo.Children.Add(new TextBlock
        {
            Text = "X",
            FontSize = 64,
            FontStyle = FontStyle.Italic,
            FontWeight = FontWeight.Bold,
            Foreground = new SolidColorBrush(Color.Parse("#EE0000")),
            Margin = new Thickness(-10, -18, -6, 0),
            VerticalAlignment = VerticalAlignment.Center,
        });
        logo.Children.Add(new TextBlock
        {
            Text = "tractor",
            FontFamily = OrbitronFont,
            FontSize = 24,
            Foreground = ThemeBrushes.Text,
            VerticalAlignment = VerticalAlignment.Center,
        });
        logo.Children.Add(new TextBlock
        {
            Text = versionText,
            FontFamily = RobotoFont,
            FontSize = 10,
            Foreground = ThemeBrushes.TextSecondary,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(4, 0, 0, 2),
        });

        Grid.SetRow(logo, 0);
        return logo;
    }

    private static Control BuildBuildInfo()
    {
        var panel = new StackPanel { Spacing = 2, Margin = new Thickness(0, 6, 0, 0) };

        if (!string.IsNullOrEmpty(BuildInfo.CommitHash) && !string.IsNullOrEmpty(BuildInfo.Branch))
        {
            panel.Children.Add(new TextBlock
            {
                Text = $"Build: {BuildInfo.ShortCommitHash} (at {BuildInfo.Branch})",
                Foreground = ThemeBrushes.Text,
                TextAlignment = TextAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
            });
        }
        if (BuildInfo.BuildTime is { } buildTime)
        {
            panel.Children.Add(new TextBlock
            {
                Text = $"Build time: {buildTime:yyyy-MM-dd HH:mm:ss}",
                Foreground = ThemeBrushes.Text,
                TextAlignment = TextAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
            });
        }

        return panel;
    }
}
