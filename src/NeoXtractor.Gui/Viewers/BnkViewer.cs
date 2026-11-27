using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using NeoXtractor.Core.Archives;
using NeoXtractor.Core.Audio.Wwise;
using NeoXtractor.Core.Formats;
using NeoXtractor.Gui.Views;

namespace NeoXtractor.Gui.Viewers;

/// <summary>Wwise sound bank viewer (gui/widgets/viewers/bnk_viewer.py).</summary>
public sealed class BnkViewer : ViewerBase
{
    private readonly TextBlock _message = new() { Text = "No BNK file loaded." };
    private readonly ListBox _files = new();
    private readonly Button _saveAll = new() { Content = "Save All WEM Files", IsEnabled = false };
    private BnkContainer.Bnk? _container;
    private ViewerTabWindow? _wemWindow;

    public BnkViewer()
    {
        _saveAll.Click += async (_, _) => await SaveAllAsync();
        _files.DoubleTapped += (_, _) => OpenSelectedWem();

        var menu = new ContextMenu();
        var open = new MenuItem { Header = "Open in Audio Viewer" };
        open.Click += (_, _) => OpenSelectedWem();
        menu.Items.Add(open);
        var save = new MenuItem { Header = "Save WEM File..." };
        save.Click += async (_, _) => await SaveSelectedAsync();
        menu.Items.Add(save);
        _files.ContextMenu = menu;

        var layout = new Grid
        {
            RowDefinitions = new RowDefinitions("Auto,*,Auto"),
            Margin = new Thickness(4),
        };
        layout.Children.Add(_message);
        Grid.SetRow(_files, 1);
        layout.Children.Add(_files);
        Grid.SetRow(_saveAll, 2);
        _saveAll.HorizontalAlignment = HorizontalAlignment.Left;
        _saveAll.Margin = new Thickness(0, 8, 0, 0);
        layout.Children.Add(_saveAll);
        Content = layout;
    }

    public override string ViewerName => "BNK Viewer";

    public override IReadOnlySet<string> AcceptedExtensions { get; } = new HashSet<string> { "bnk" };

    public override void SetFile(ArchiveEntry entry)
    {
        _container = new BnkContainer.Bnk(entry.Data);
        _files.ItemsSource = _container.ListFiles();
        if (_container.Files.Count > 0)
        {
            _message.Text = $"{_container.Files.Count} WEM files.";
            _saveAll.IsEnabled = true;
        }
        else
        {
            _message.Text = "No WEM files found in the BNK container.";
            _saveAll.IsEnabled = false;
        }
    }

    public override void UnloadFile()
    {
        _container = null;
        _files.ItemsSource = null;
        _message.Text = "No BNK file loaded.";
        _saveAll.IsEnabled = false;
    }

    private void OpenSelectedWem()
    {
        if (_container is null || _files.SelectedItem is not string fileId)
        {
            return;
        }

        var content = _container.GetFileContent(fileId);
        if (content is null)
        {
            _message.Text = $"File content for '{fileId}' not found.";
            return;
        }

        if (_wemWindow is null)
        {
            var window = new ViewerTabWindow(() => new AudioViewer(), "Audio Viewer");
            // A closed window cannot be shown again, so drop the instance and
            // create a fresh one the next time a WEM is opened.
            window.Closed += (_, _) => _wemWindow = null;
            _wemWindow = window;
        }

        _wemWindow.Open(MakeWemEntry(fileId, content), null);
        _wemWindow.Show();
        _wemWindow.Activate();
    }

    private static ArchiveEntry MakeWemEntry(string fileId, byte[] content) => new()
    {
        Filename = $"{fileId}.wem",
        Data = content,
        Extension = "wem",
        FileLength = (uint)content.Length,
        FileOriginalLength = (uint)content.Length,
        Category = Detection.GetFileCategory("wem"),
        State = ArchiveEntryState.Cached,
        IsSynthetic = true,
    };

    private async Task SaveAllAsync()
    {
        if (_container is null || TopLevel.GetTopLevel(this) is not { } top)
        {
            _message.Text = "Cannot save files, no BNK file loaded.";
            return;
        }

        var folders = await top.StorageProvider.OpenFolderPickerAsync(
            new FolderPickerOpenOptions { Title = "Select Output Folder" });
        if (folders.Count == 0)
        {
            return;
        }

        var path = folders[0].Path.LocalPath;
        Directory.CreateDirectory(path);
        foreach (var (fileId, content) in _container.Files)
        {
            await File.WriteAllBytesAsync(Path.Combine(path, $"{fileId}.wem"), content);
        }
        _message.Text = $"Saved {_container.Files.Count} WEM files.";
    }

    private async Task SaveSelectedAsync()
    {
        if (_container is null || _files.SelectedItem is not string fileId ||
            TopLevel.GetTopLevel(this) is not { } top)
        {
            return;
        }

        var file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save WEM File",
            SuggestedFileName = $"{fileId}.wem",
        });
        if (file is null)
        {
            return;
        }

        var content = _container.GetFileContent(fileId);
        if (content is not null)
        {
            await using var stream = await file.OpenWriteAsync();
            await stream.WriteAsync(content);
            _message.Text = $"File '{fileId}.wem' saved successfully.";
        }
    }
}
