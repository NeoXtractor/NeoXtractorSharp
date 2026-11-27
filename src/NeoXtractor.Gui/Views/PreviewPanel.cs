using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Layout;
using NeoXtractor.Core.Archives;
using NeoXtractor.Core.Infrastructure;
using NeoXtractor.Core.Npk;
using NeoXtractor.Gui.Utils;
using NeoXtractor.Gui.Viewers;

namespace NeoXtractor.Gui.Views;

/// <summary>Preview area with viewer selector (gui/widgets/preview_widget.py).</summary>
public sealed class PreviewPanel : UserControl
{
    public const string SelectEntryText = "Select an entry to preview.";

    private readonly TextBlock _status = new();
    private readonly ComboBox _selector = new() { MinWidth = 150 };
    private readonly TextBlock _message = new()
    {
        Text = SelectEntryText,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
    };
    private readonly Grid _viewerHost = new();
    private readonly List<ViewerBase> _viewers;
    private ArchiveEntry? _currentEntry;
    private ViewerBase? _currentViewer;
    private IArchiveReader? _archive;
    private bool _updatingSelector;
    private int _loadGeneration;

    public PreviewPanel()
    {
        _viewers = ViewerRegistry.CreateAll();
        foreach (var viewer in _viewers)
        {
            viewer.IsVisible = false;
            viewer.Transitions =
            [
                new DoubleTransition
                {
                    Property = OpacityProperty,
                    Duration = TimeSpan.FromMilliseconds(160),
                },
            ];
            _viewerHost.Children.Add(viewer);
            _selector.Items.Add(viewer.ViewerName);
        }

        _selector.SelectionChanged += (_, _) =>
        {
            if (!_updatingSelector && _selector.SelectedIndex >= 0 && _selector.SelectedIndex < _viewers.Count)
            {
                SelectViewer(_viewers[_selector.SelectedIndex]);
            }
        };

        _status.VerticalAlignment = VerticalAlignment.Center;

        var controlBar = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            IsVisible = false,
            Margin = new Thickness(0, 0, 0, 6),
        };
        controlBar.Children.Add(_status);
        Grid.SetColumn(_selector, 1);
        controlBar.Children.Add(_selector);

        var content = new Grid();
        content.Children.Add(_viewerHost);
        content.Children.Add(_message);

        var layout = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        layout.Children.Add(controlBar);
        Grid.SetRow(content, 1);
        layout.Children.Add(content);
        Content = layout;

        SetControlBarVisible(false);
    }

    public IReadOnlyList<ViewerBase> Viewers => _viewers;

    /// <summary>Archive used by viewers to resolve referenced resources.</summary>
    public IArchiveReader? Archive
    {
        get => _archive;
        set
        {
            _archive = value;
            foreach (var viewer in _viewers)
            {
                viewer.Archive = value;
            }
        }
    }

    public ArchiveEntry? CurrentEntry => _currentEntry;

    public void SetControlBarVisible(bool visible)
    {
        if (Content is Grid layout && layout.Children[0] is Grid bar)
        {
            bar.IsVisible = visible;
        }
    }

    public void Clear()
    {
        _loadGeneration++;
        _currentEntry = null;
        _currentViewer = null;
        foreach (var viewer in _viewers)
        {
            TryUnload(viewer);
            viewer.IsVisible = false;
        }
        _message.Text = SelectEntryText;
        _message.IsVisible = true;
        _status.Text = string.Empty;
        _selector.SelectedIndex = -1;
        SetControlBarVisible(false);
    }

    public void SetFile(ArchiveEntry entry)
    {
        if (!BeginEntry(entry, out var index))
        {
            return;
        }
        SelectViewer(_viewers[index]);
    }

    public Task SetFileAsync(ArchiveEntry entry) =>
        BeginEntry(entry, out var index) ? ShowViewerAsync(_viewers[index]) : Task.CompletedTask;

    public void SelectViewer(ViewerBase viewer) => _ = ShowViewerAsync(viewer);

    public void ReloadCurrentViewer()
    {
        if (_currentViewer is not null && _currentEntry is not null)
        {
            TryUnload(_currentViewer);
            _ = ShowViewerAsync(_currentViewer);
        }
    }

    private bool BeginEntry(ArchiveEntry entry, out int index)
    {
        Clear();
        _currentEntry = entry;
        _status.Text = $"Signature: 0x{entry.FileSignature:x} | Size: {NpkUtil.FormatBytes(entry.FileOriginalLength)}";
        SetControlBarVisible(true);

        var isText = entry.DataFlags.HasFlag(ArchiveEntryDataFlags.Text);
        index = ViewerRegistry.FindBestViewerIndex(_viewers, entry.Extension, isText);
        if (index >= 0)
        {
            return true;
        }

        _message.Text = "No previewer available for this file type";
        _message.IsVisible = true;
        return false;
    }

    private async Task ShowViewerAsync(ViewerBase viewer)
    {
        var generation = ++_loadGeneration;
        _message.IsVisible = false;
        foreach (var candidate in _viewers)
        {
            TryUnload(candidate);
            candidate.IsVisible = false;
        }

        _currentViewer = viewer;
        viewer.IsVisible = true;
        viewer.Opacity = 0;
        var index = _viewers.IndexOf(viewer);
        if (index >= 0 && _selector.SelectedIndex != index)
        {
            _updatingSelector = true;
            try
            {
                _selector.SelectedIndex = index;
            }
            finally
            {
                _updatingSelector = false;
            }
        }

        if (_currentEntry is null)
        {
            viewer.Opacity = 1;
            return;
        }

        try
        {
            await viewer.SetFileAsync(_currentEntry);
            if (generation == _loadGeneration)
            {
                viewer.Opacity = 1;
            }
        }
        catch (Exception exception)
        {
            if (generation != _loadGeneration)
            {
                return;
            }
            viewer.IsVisible = false;
            Log.Warning($"Preview failed: {exception.Message}");
            _message.Text = exception.Message;
            _message.IsVisible = true;
        }
    }

    private static void TryUnload(ViewerBase viewer)
    {
        try
        {
            viewer.UnloadFile();
        }
        catch (Exception)
        {
            // Viewer cleanup must never break the preview panel.
        }
    }
}
