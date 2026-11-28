using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using NeoXtractor.Core.Archives;
using NeoXtractor.Core.Infrastructure;
using NeoXtractor.Gui.Theme;
using NeoXtractor.Gui.Viewers;

namespace NeoXtractor.Gui.Views;

/// <summary>
/// Standalone viewer window with one tab per opened file
/// (gui/windows/viewer_tab_window.py uses a QTabWidget the same way).
/// </summary>
public sealed class ViewerTabWindow : Window
{
    private readonly Func<ViewerBase> _factory;
    private readonly TabControl _tabs = new();
    private readonly Dictionary<string, TabItem> _tabsByKey = new(StringComparer.Ordinal);

    public ViewerTabWindow(Func<ViewerBase> factory, string title)
    {
        _factory = factory;
        Title = title;
        Width = 900;
        Height = 700;
        MinWidth = 240;
        MinHeight = 200;
        Background = ThemeBrushes.Background;

        // App.axaml owns the single-row, horizontally scrollable tab strip for
        // this window; see the TabControl.viewer-tabs style.
        _tabs.Classes.Add("viewer-tabs");
        Content = _tabs;
    }

    /// <summary>Viewer hosted by the selected tab, if any.</summary>
    public ViewerBase? ActiveViewer => (_tabs.SelectedItem as TabItem)?.Content as ViewerBase;

    public int TabCount => _tabs.Items.Count;

    /// <summary>
    /// Shows <paramref name="entry"/> in a new tab, or selects the existing tab
    /// when the same file name is already open.
    /// </summary>
    public ViewerBase Open(ArchiveEntry entry, IArchiveReader? archive)
    {
        var (viewer, tab, created) = CreateTab(entry, archive);
        if (!created)
        {
            return viewer;
        }

        try
        {
            viewer.SetFile(entry);
        }
        catch (Exception exception)
        {
            ShowLoadError(tab, viewer, entry, exception);
        }

        return viewer;
    }

    /// <summary>
    /// Same as <see cref="Open"/>, but the viewer loads on a background thread
    /// so the window can be shown before the payload finishes parsing.
    /// </summary>
    public Task<ViewerBase> OpenAsync(ArchiveEntry entry, IArchiveReader? archive, string? gameId = null) =>
        OpenAsync(entry, archive, gameId, load: null);

    internal async Task<ViewerBase> OpenAsync(ArchiveEntry entry, IArchiveReader? archive, string? gameId,
        Func<ViewerBase, Task>? load)
    {
        var (viewer, tab, created) = CreateTab(entry, archive, gameId);
        if (!created)
        {
            return viewer;
        }

        try
        {
            await (load is null ? viewer.SetFileAsync(entry) : load(viewer));
        }
        catch (Exception exception)
        {
            ShowLoadError(tab, viewer, entry, exception);
        }

        return viewer;
    }

    private (ViewerBase Viewer, TabItem Tab, bool Created) CreateTab(
        ArchiveEntry entry, IArchiveReader? archive, string? gameId = null)
    {
        var key = entry.Filename;
        if (_tabsByKey.TryGetValue(key, out var existing))
        {
            _tabs.SelectedItem = existing;
            if (existing.Content is ViewerBase loaded)
            {
                return (loaded, existing, false);
            }

            var replacement = CreateViewer(archive, gameId);
            existing.Content = replacement;
            return (replacement, existing, true);
        }

        var viewer = CreateViewer(archive, gameId);
        var tab = new TabItem { Content = viewer, Tag = key };
        tab.Header = BuildHeader(entry.Filename, () => CloseTab(tab));

        _tabsByKey[key] = tab;
        _tabs.Items.Add(tab);
        _tabs.SelectedItem = tab;
        return (viewer, tab, true);
    }

    private ViewerBase CreateViewer(IArchiveReader? archive, string? gameId)
    {
        var viewer = _factory();
        viewer.Archive = archive;
        viewer.GameId = gameId;
        return viewer;
    }

    private static void ShowLoadError(TabItem tab, ViewerBase viewer, ArchiveEntry entry, Exception exception)
    {
        if (!ReferenceEquals(tab.Content, viewer))
        {
            return;
        }

        Log.Error($"Viewer failed to display {entry.Filename}: {exception.Message}");
        try
        {
            viewer.UnloadFile();
        }
        catch (Exception cleanupError)
        {
            Log.Warning($"Viewer failed to release {entry.Filename}: {cleanupError.Message}");
        }

        tab.Content = new TextBlock
        {
            Text = exception.Message,
            Margin = new Thickness(12),
            Foreground = ThemeBrushes.Error,
            TextWrapping = TextWrapping.Wrap,
        };
    }

    private Control BuildHeader(string filename, Action close)
    {
        var panel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
        };
        panel.Children.Add(new TextBlock
        {
            Text = filename,
            VerticalAlignment = VerticalAlignment.Center,
            // Long entry paths used to stretch each tab until two of them already
            // filled the strip; cap the label and keep the full path in a tooltip.
            MaxWidth = 220,
            TextTrimming = TextTrimming.CharacterEllipsis,
            [ToolTip.TipProperty] = filename,
        });

        var button = new Button
        {
            Content = "\u2715",
            FontSize = 11,
            MinWidth = 0,
            Padding = new Thickness(4, 0),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        button.Click += (_, _) => close();
        panel.Children.Add(button);
        return panel;
    }

    private void CloseTab(TabItem tab)
    {
        if (tab.Content is ViewerBase viewer)
        {
            viewer.UnloadFile();
            tab.Content = null;
        }

        if (tab.Tag is string key)
        {
            _tabsByKey.Remove(key);
        }

        _tabs.Items.Remove(tab);
        if (_tabs.Items.Count == 0)
        {
            Close();
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        foreach (var item in _tabs.Items.OfType<TabItem>())
        {
            if (item.Content is ViewerBase viewer)
            {
                viewer.UnloadFile();
                item.Content = null;
            }
        }
        _tabsByKey.Clear();
        base.OnClosed(e);
    }
}
