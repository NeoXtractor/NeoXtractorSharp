using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using NeoXtractor.Core;
using NeoXtractor.Core.Archives;
using NeoXtractor.Core.Audio;
using NeoXtractor.Core.Infrastructure;
using NeoXtractor.Core.Mapping;
using NeoXtractor.Core.Plugins;
using NeoXtractor.Gui.Abstractions;
using NeoXtractor.Gui.Archives;
using NeoXtractor.Gui.Plugins;
using NeoXtractor.Gui.Filter;
using NeoXtractor.Gui.Models;
using NeoXtractor.Gui.Settings;
using NeoXtractor.Gui.Theme;
using NeoXtractor.Gui.Utils;
using NeoXtractor.Gui.Viewers;
using NeoXtractor.Gui.Views;

namespace NeoXtractor.Gui;

public partial class MainWindow : Window
{
    private static readonly string[] CategoryValues =
    [
        ArchiveEntryCategories.Mesh,
        ArchiveEntryCategories.Texture,
        ArchiveEntryCategories.Character,
        ArchiveEntryCategories.Bank,
        ArchiveEntryCategories.Skin,
        ArchiveEntryCategories.Xml,
        ArchiveEntryCategories.Csb,
        ArchiveEntryCategories.Other,
    ];

    private readonly SettingsManager _settings = null!;
    private readonly ConfigManager _configManager = null!;
    private readonly ThemeManager _theme = null!;
    private readonly List<EntryRow> _filteredRows = [];
    private readonly ArchiveEntryTree _entryTree = new();
    private bool _updatingTree;
    private readonly List<EntryRow> _allRows = [];
    private readonly ArchiveEntryFilter _filter = new();
    private readonly Dictionary<Type, ViewerTabWindow> _viewerWindows = [];
    private ArchiveSession? _session;
    private Task _archiveOperation = Task.CompletedTask;
    private Task _archiveUnloadTask = Task.CompletedTask;
    private bool _closingRequested;
    private bool _closeApproved;

    private IArchiveReader? CurrentArchive => _session?.Reader;
    private bool IsArchiveBusy =>
        _closingRequested || _closeApproved || _loading || _exporting ||
        !_archiveOperation.IsCompleted || !_archiveUnloadTask.IsCompleted;

    private GameConfig? _config;
    private IWwiseMapping? _wwiseIndex;
    private bool _loading;
    private CancellationTokenSource? _loadCancellation;
    private bool _listLocked;
    private bool _suppressConfigChange;
    private bool _exporting;
    private string _exportTitle = string.Empty;
    private int _exportGeneration;
    private EntryRow? _currentRow;
    private CancellationTokenSource? _previewLoadCancellation;
    private HashSet<ArchiveEntry> _bipedHeadEntries = new(ReferenceEqualityComparer.Instance);

    public MainWindow()
    {
        InitializeComponent();
    }

    public MainWindow(SettingsManager settings, ConfigManager configManager, ThemeManager theme)
        : this()
    {
        _settings = settings;
        _configManager = configManager;
        _theme = theme;

        CategoryFilterComboBox.Items.Add("All");
        foreach (var category in CategoryValues)
        {
            CategoryFilterComboBox.Items.Add(category);
        }
        CategoryFilterComboBox.SelectedIndex = 0;

        BuildToolsMenu();
        RefreshConfigList();
        WireEvents();
    }

    private void WireEvents()
    {
        ActiveConfigComboBox.SelectionChanged += OnConfigChanged;
        NameFilterTextBox.TextChanged += (_, _) =>
        {
            _filter.FilterString = NameFilterTextBox.Text ?? string.Empty;
            RefreshVisibleRows();
        };
        BinaryFilterCheckBox.IsCheckedChanged += (_, _) =>
        {
            _filter.IncludeBinary = BinaryFilterCheckBox.IsChecked == true;
            RefreshVisibleRows();
        };
        TextFilterCheckBox.IsCheckedChanged += (_, _) =>
        {
            _filter.IncludeText = TextFilterCheckBox.IsChecked == true;
            RefreshVisibleRows();
        };
        SlotFilterCheckBox.IsCheckedChanged += (_, _) =>
        {
            _filter.IncludeSlot = SlotFilterCheckBox.IsChecked == true;
            RefreshVisibleRows();
        };
        CategoryFilterComboBox.SelectionChanged += (_, _) =>
        {
            _filter.FilterType = CategoryFilterComboBox.SelectedIndex <= 0
                ? null
                : CategoryFilterComboBox.SelectedItem as string;
            BipedHeadCheckBox.IsVisible = _filter.FilterType == ArchiveEntryCategories.Mesh;
            RefreshVisibleRows();
        };
        BipedHeadCheckBox.IsCheckedChanged += (_, _) =>
        {
            _filter.MeshBipedHead = BipedHeadCheckBox.IsChecked == true;
            RefreshVisibleRows();
        };

        NpkFileListBox.SelectionChanged += OnSelectionChanged;
        NpkFileListBox.DoubleTapped += OnListDoubleTapped;
        NpkFileListBox.KeyDown += OnListKeyDown;
        NpkFileListBox.AddHandler(PointerPressedEvent, OnListPointerPressed, RoutingStrategies.Tunnel);

        CancelButton.Click += (_, _) => _loadCancellation?.Cancel();
        ExtractAllButton.Click += async (_, _) => await ExtractAllAsync(false);
        ExtractFilteredButton.Click += async (_, _) => await ExtractAllAsync(true);
        Closing += OnClosing;
    }

    private void BuildToolsMenu()
    {
        foreach (var viewer in Preview.Viewers)
        {
            var item = new MenuItem { Header = viewer.ViewerName };
            var viewerType = viewer.GetType();
            item.Click += async (_, _) => await OpenCurrentEntryInViewerAsync(viewerType);
            ToolsMenu.Items.Add(item);
        }
        ToolsMenu.Items.Add(new Separator());
        // Hidden until a config whose game plugin provides the dialog is
        // selected; the GUI itself has no built-in path mapping UI.
        var id5 = new MenuItem
        {
            Header = "Path Mapping...",
            IsEnabled = false,
            IsVisible = false,
        };
        id5.Click += async (_, _) =>
        {
            if (IsArchiveBusy)
            {
                return;
            }

            try
            {
                await (_archiveOperation = OpenId5WindowAsync());
            }
            catch (Exception exception)
            {
                Log.Error($"Path mapping failed: {exception.Message}");
                if (!_closingRequested)
                {
                    await ShowMessageAsync("ID5 Path Mapping", exception.Message, okOnly: true);
                }
            }
            if (!_closingRequested)
            {
                RefreshVisibleRows();
            }
        };
        ToolsMenu.Items.Add(id5);
    }

    private void RefreshConfigList()
    {
        // Keep the generic config as the first entry: the combo box maps its
        // selection by index into Configs, so the list itself has to be ordered
        // rather than just selecting a different row.
        var configs = _configManager.Configs;
        var genericIndex = configs.FindIndex(
            config => string.Equals(config.GameId, "generic", StringComparison.OrdinalIgnoreCase));
        if (genericIndex > 0)
        {
            var generic = configs[genericIndex];
            configs.RemoveAt(genericIndex);
            configs.Insert(0, generic);
        }

        _suppressConfigChange = true;
        ActiveConfigComboBox.Items.Clear();
        foreach (var config in _configManager.Configs)
        {
            ActiveConfigComboBox.Items.Add(config.Name);
        }
        if (ActiveConfigComboBox.ItemCount > 0)
        {
            // Start on the generic config: a fresh window should not default to
            // one game's container format just because its id sorts first.
            var generic = _configManager.Configs.FindIndex(
                config => string.Equals(config.GameId, "generic", StringComparison.OrdinalIgnoreCase));
            ActiveConfigComboBox.SelectedIndex = generic >= 0 ? generic : 0;
        }
        _suppressConfigChange = false;
        if (ActiveConfigComboBox.SelectedIndex >= 0)
        {
            _config = _configManager.Configs[ActiveConfigComboBox.SelectedIndex];
            UpdateId5MenuState();
        }
    }

    /// <summary>
    /// Shows the path-mapping entry only when the active config's game plugin
    /// actually provides that dialog; the GUI has no built-in mapping UI.
    /// </summary>
    private void UpdateId5MenuState()
    {
        if (ToolsMenu.Items.Count == 0 || ToolsMenu.Items[^1] is not MenuItem id5)
        {
            return;
        }

        var ui = GameUiExtensions.Find(_config?.GameId);
        var available = ui is not null && _config?.WwiseEventMap == true;
        id5.IsVisible = available;
        id5.IsEnabled = available;
        if (ui is not null)
        {
            id5.Header = ui.PathMappingMenuTitle;
        }
    }

    private async void OnConfigChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_suppressConfigChange || IsArchiveBusy)
        {
            return;
        }
        if (ActiveConfigComboBox.SelectedIndex < 0 ||
            ActiveConfigComboBox.SelectedIndex >= _configManager.Configs.Count)
        {
            return;
        }

        if (CurrentArchive is not null)
        {
            var confirmed = await ShowMessageAsync(
                "NPK File loaded",
                "Changing the config will unload the NPK file.\nAre you sure you want to continue?",
                okOnly: false);
            if (!confirmed)
            {
                _suppressConfigChange = true;
                ActiveConfigComboBox.SelectedIndex =
                    _configManager.Configs.IndexOf(_config!);
                _suppressConfigChange = false;
                return;
            }
            if (IsArchiveBusy)
            {
                return;
            }

            await UnloadNpkAsync();
        }

        _config = _configManager.Configs[ActiveConfigComboBox.SelectedIndex];
        UpdateId5MenuState();
    }

    private async void OnOpenFileClick(object? sender, RoutedEventArgs e)
    {
        if (IsArchiveBusy)
        {
            return;
        }

        if (_config is null)
        {
            await ShowMessageAsync("No Config Selected",
                "Please select a config before opening a file.", okOnly: true);
            return;
        }
        if (TopLevel.GetTopLevel(this) is not { } top)
        {
            return;
        }

        // Only the selected game's plugin formats are offered, and the generic
        // entry stays first so the dialog never defaults to a game-only format.
        // The game id is ASCII-only; display names may contain CJK text.
        var gameId = _config.GameId;
        var pluginPatterns = ArchiveFactory.PluginFileExtensionsFor(gameId)
            .Select(extension => "*" + extension)
            .ToArray();
        var filters = new List<FilePickerFileType>
        {
            new("Supported Files")
            {
                Patterns = ["*.npk", "*.expk", "*.idx", "*.wpk", "*.bnk", "*.fsb", .. pluginPatterns],
            },
        };
        if (pluginPatterns.Length > 0)
        {
            filters.Add(new FilePickerFileType($"{(gameId ?? "Plugin")} ({string.Join(' ', pluginPatterns)})")
            {
                Patterns = pluginPatterns,
            });
        }
        filters.Add(new FilePickerFileType("NPK Files (*.npk *.expk)") { Patterns = ["*.npk", "*.expk"] });
        filters.Add(new FilePickerFileType("IDX Files (*.idx)") { Patterns = ["*.idx"] });
        filters.Add(new FilePickerFileType("WPK Files (*.wpk)") { Patterns = ["*.wpk"] });
        filters.Add(new FilePickerFileType("Audio Banks (*.bnk *.fsb)") { Patterns = ["*.bnk", "*.fsb"] });
        filters.Add(FilePickerFileTypes.All);

        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open Archive or Audio Bank",
            AllowMultiple = false,
            FileTypeFilter = filters,
        });
        if (files.Count > 0 && !IsArchiveBusy)
        {
            var path = files[0].Path.LocalPath;
            if (AudioBank.IsBankExtension(Path.GetExtension(path).TrimStart('.')))
            {
                await OpenAudioBankAsync(path);
                return;
            }

            await (_archiveOperation = LoadArchiveAsync(path));
            if (!_closingRequested)
            {
                RefreshVisibleRows();
            }
        }
    }

    private async Task OpenAudioBankAsync(string path)
    {
        try
        {
            var data = await Task.Run(() => SharedFile.ReadAllBytes(path));
            if (_closingRequested)
            {
                return;
            }

            var entry = new ArchiveEntry
            {
                Filename = path,
                Data = data,
                FileLength = (uint)data.Length,
                FileOriginalLength = (uint)data.Length,
                Category = ArchiveEntryCategories.Bank,
                IsLooseFile = true,
            };
            await OpenEntryWithAsync(entry, typeof(AudioBankViewer));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            if (!_closingRequested)
            {
                await ShowMessageAsync("Cannot open audio bank", exception.Message, okOnly: true);
            }
        }
    }

    private async Task LoadArchiveAsync(string path)
    {
        using var cancellation = new CancellationTokenSource();
        _loadCancellation = cancellation;
        _loading = true;
        await UnloadNpkAsync();
        Title = $"NeoXtractor - {Path.GetFileName(path)}";
        OpenFileMenuItem.IsEnabled = false;
        ActiveConfigComboBox.IsEnabled = false;
        SetListLocked(true);
        LoadingProgressBar.IsVisible = true;
        LoadingProgressBar.IsIndeterminate = true;
        LoadingProgressBar.Value = 0;
        CancelButton.IsVisible = true;

        try
        {
            var wwise = _config?.WwiseEventMap == true;
            var gameId = _config?.GameId;
            var reader = await Task.Run(() => ArchiveFactory.Open(
                path,
                _config?.CreateNpkReadOptions(),
                new WpkOpenOptions
                {
                    MergeCounterpart = wwise,
                    RestorePaths = wwise,
                    GameId = gameId,
                }), cancellation.Token);

            _session = new ArchiveSession(reader, gameId);
            cancellation.Token.ThrowIfCancellationRequested();
            Preview.SetArchive(reader, gameId);

            _allRows.Clear();
            for (var i = 0; i < reader.FileCount; i++)
            {
                _allRows.Add(CreateEntryRow(reader, i));
            }
            RefreshVisibleRows();

            LoadingProgressBar.IsIndeterminate = false;
            LoadingProgressBar.Maximum = Math.Max(1, reader.FileCount);
            var total = reader.FileCount;
            _bipedHeadEntries = await Task.Run(
                () => ArchiveScan.LoadEntries(reader, cancellation.Token, done =>
                {
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (ReferenceEquals(_loadCancellation, cancellation) &&
                            !cancellation.IsCancellationRequested)
                        {
                            LoadingProgressBar.Value = done;
                        }
                    });
                }),
                cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();

            for (var i = 0; i < _allRows.Count; i++)
            {
                UpdateRowAfterLoad(i);
            }
            LoadingProgressBar.Value = total;

            // Build the Wwise index only after every entry is loaded: the banks
            // are read from the package entries, so an index built earlier sees
            // no banks and leaves every media unnamed
            // (parity with main_window.py `_loading_complete`).
            if (wwise && IsWwiseArchive(path) && reader is IPathMappedArchive idxFile)
            {
                var dedupeMedia = _settings.Get("audio.wwise_dedupe_media", true);
                _wwiseIndex = await Task.Run(
                    () => ArchiveScan.LoadWwiseMapping(idxFile, path, dedupeMedia, cancellation.Token),
                    cancellation.Token);
                cancellation.Token.ThrowIfCancellationRequested();
                RebuildRows();

                // Bank payloads and the media they inline are no longer needed
                // once the labels are applied; viewers reload on demand.
                for (var index = 0; index < idxFile.FileCount; index++)
                {
                    if (idxFile.HasEntryData(index) && idxFile.FindEntryById(index) is { IsSynthetic: false })
                    {
                        idxFile.ReleaseEntryData(index);
                    }
                }
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            Log.Info($"Archive load cancelled: {path}");
        }
        catch (Exception exception)
        {
            Log.Error($"Failed to load archive: {exception.Message}");
            await UnloadNpkAsync();
            if (!_closingRequested)
            {
                await ShowMessageAsync("Error", exception.Message, okOnly: true);
            }
        }
        finally
        {
            _loadCancellation = null;
            _loading = false;
            LoadingProgressBar.IsVisible = false;
            CancelButton.IsVisible = false;
            OpenFileMenuItem.IsEnabled = true;
            ActiveConfigComboBox.IsEnabled = true;
            SetListLocked(false);
            if (cancellation.IsCancellationRequested)
            {
                await UnloadNpkAsync();
            }
            else if (CurrentArchive is not null)
            {
                ExtractButtonsPanel.IsVisible = true;
                UnloadNpkMenuItem.IsEnabled = true;
            }
        }
    }

    private void UpdateRowAfterLoad(int index)
    {
        if (index < 0 || index >= _allRows.Count || CurrentArchive is not { } reader)
        {
            return;
        }
        var row = _allRows[index];
        var entry = reader.FindEntryById(index);
        if (entry is null)
        {
            return;
        }
        row.Entry = entry;
        row.IsLoaded = true;
        row.State = entry.State;
        row.IsError = entry.DataFlags.HasFlag(ArchiveEntryDataFlags.Error);
        row.IsEncrypted = entry.DataFlags.HasFlag(ArchiveEntryDataFlags.Encrypted);
        var info = reader.GetEntryInfo(index);
        row.IndexedName = info.Filename;
        row.DisplayName = NpkUtil.GetFilenameInConfig(_config, info, entry);
        if (_wwiseIndex is not null)
        {
            var label = _wwiseIndex.LabelForMd5(info.IndexHash);
            if (!string.IsNullOrEmpty(label))
            {
                row.DisplayName = label;
            }
        }
    }

    private void RefreshRowName(EntryRow row)
    {
        var previous = row.DisplayName;
        UpdateRowAfterLoad(row.Row);
        if (row.DisplayName != previous)
        {
            RefreshVisibleRows();
        }
    }

    /// <summary>
    /// Payload reload for interactive paths; the read runs off the UI thread and
    /// the row is updated after it completes.
    /// </summary>
    private async Task<ArchiveEntry?> EnsureRowDataAsync(EntryRow? row, CancellationToken cancellationToken = default)
    {
        var session = _session;
        if (row?.Entry is null || session is null || IsArchiveBusy || !IsCurrentRow(row) ||
            cancellationToken.IsCancellationRequested)
        {
            return null;
        }
        if (!row.Entry.DataReleased)
        {
            return row.Entry;
        }
        try
        {
            var (entry, hasBipedHead) = await session.RunAsync((reader, _) =>
            {
                var decoded = reader.DecodeEntry(row.Row);
                return (decoded, ArchiveEntryFilter.ContainsBipedHead(decoded.Data));
            }, cancellationToken);
            if (!ReferenceEquals(_session, session) || IsArchiveBusy || !IsCurrentRow(row) ||
                cancellationToken.IsCancellationRequested)
            {
                return null;
            }
            if (row.Entry is { DataReleased: false } current)
            {
                return current;
            }

            session.Reader.PublishEntry(row.Row, entry);
            ApplyReloadedEntry(row, entry, hasBipedHead);
            return entry;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested ||
            !ReferenceEquals(_session, session))
        {
            return null;
        }
        catch (Exception exception)
        {
            Log.Error($"Failed to reload entry {row.Row}: {exception.Message}");
            return null;
        }
    }

    private bool IsCurrentRow(EntryRow row) =>
        row.Row >= 0 && row.Row < _allRows.Count && ReferenceEquals(_allRows[row.Row], row);

    private void ApplyReloadedEntry(EntryRow row, ArchiveEntry entry, bool hasBipedHead)
    {
        var previous = row.Entry;
        var wasUnavailable = previous?.FormatMetadata.ContainsKey("load_error") == true;
        if (previous is not null)
        {
            if (!wasUnavailable && !string.IsNullOrEmpty(previous.Filename))
            {
                entry.Filename = previous.Filename;
            }

            _bipedHeadEntries.Remove(previous);
        }
        if (hasBipedHead)
        {
            _bipedHeadEntries.Add(entry);
        }

        row.Entry = entry;
        if (wasUnavailable || entry.FormatMetadata.ContainsKey("load_error"))
        {
            RefreshRowName(row);
        }
    }

    /// <summary>
    /// Rebuild the row list after the archive changed shape (Wwise bank
    /// expansion adds/removes rows) and re-apply every display name.
    /// </summary>
    private void RebuildRows()
    {
        _allRows.Clear();
        if (CurrentArchive is null)
        {
            RefreshVisibleRows();
            return;
        }
        for (var i = 0; i < CurrentArchive.FileCount; i++)
        {
            _allRows.Add(CreateEntryRow(CurrentArchive, i));
        }
        foreach (var row in _allRows)
        {
            UpdateRowAfterLoad(row.Row);
        }
        RefreshVisibleRows();
    }

    private EntryRow CreateEntryRow(IArchiveReader reader, int index)
    {
        var info = reader.GetEntryInfo(index);
        return new EntryRow
        {
            Row = index,
            IndexedName = info.Filename,
            DisplayName = NpkUtil.GetFilenameInConfig(_config, info),
        };
    }

    private static bool IsWwiseArchive(string? path) =>
        string.Equals(
            Path.GetFileNameWithoutExtension(path ?? string.Empty),
            "wwise",
            StringComparison.OrdinalIgnoreCase);

    private void RefreshVisibleRows()
    {
        _filteredRows.Clear();
        foreach (var row in _allRows)
        {
            var hasBipedHead = _filter.RequiresBipedHead && row.Entry is { } entry && _bipedHeadEntries.Contains(entry);
            row.IsVisible = _filter.IsVisible(row, hasBipedHead);
            if (row.IsVisible)
            {
                _filteredRows.Add(row);
            }
        }

        _entryTree.Rebuild(_filteredRows, _filter.FilterString);
        UpdateTreeProjection();
    }

    private void UpdateTreeProjection(ArchiveDirectoryRow? anchor = null)
    {
        var previousPrimary = NpkFileListBox.SelectedItem;
        var selected = NpkFileListBox.SelectedItems?.Cast<object>().ToArray() ?? [];
        var rows = _entryTree.VisibleItems();
        var visible = new HashSet<object>(rows);
        _updatingTree = true;
        try
        {
            NpkFileListBox.ItemsSource = rows;
            NpkFileListBox.SelectedItems!.Clear();
            foreach (var item in selected)
            {
                var current = item is ArchiveDirectoryRow folder ? _entryTree.FindDirectory(folder.Path) : item;
                if (current is not null && visible.Contains(current))
                {
                    NpkFileListBox.SelectedItems.Add(current);
                }
            }
            if (anchor is not null && visible.Contains(anchor) && NpkFileListBox.SelectedItems.Count == 0)
            {
                NpkFileListBox.SelectedItem = anchor;
            }
        }
        finally
        {
            _updatingTree = false;
        }

        var currentPrimary = NpkFileListBox.SelectedItem;
        if (!ReferenceEquals(previousPrimary, currentPrimary))
        {
            _previewLoadCancellation?.Cancel();
        }
        if (!ReferenceEquals(_currentRow, currentPrimary))
        {
            ClearSelectedPreview();
        }

        var scrollTarget = (object?)anchor ?? NpkFileListBox.SelectedItem;
        if (scrollTarget is null && rows.Count > 0)
        {
            scrollTarget = rows[0];
        }
        if (scrollTarget is not null)
        {
            NpkFileListBox.ScrollIntoView(scrollTarget);
        }
    }

    private void ClearSelectedPreview()
    {
        if (_currentRow is { } current)
        {
            current.State = ArchiveEntryState.Cached;
            _currentRow = null;
            Preview.Clear();
        }
    }

    private void OnFolderToggleClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: ArchiveDirectoryRow folder })
        {
            SetFolderExpanded(folder, !folder.IsExpanded);
        }
    }

    private void OnListKeyDown(object? sender, KeyEventArgs e)
    {
        if (NpkFileListBox.SelectedItem is ArchiveDirectoryRow folder && e.Key is Key.Left or Key.Right or Key.Enter)
        {
            SetFolderExpanded(folder, e.Key == Key.Right || (e.Key == Key.Enter && !folder.IsExpanded));
            e.Handled = true;
        }
    }

    private void SetFolderExpanded(ArchiveDirectoryRow folder, bool expanded)
    {
        if (!_listLocked && !IsArchiveBusy && _entryTree.SetExpanded(folder, expanded))
        {
            UpdateTreeProjection(folder);
        }
    }

    private async void OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_updatingTree)
        {
            return;
        }

        _previewLoadCancellation?.Cancel();
        if (_listLocked || IsArchiveBusy)
        {
            return;
        }
        if (NpkFileListBox.SelectedItem is not EntryRow { Entry: not null } row)
        {
            ClearSelectedPreview();
            return;
        }

        using var cancellation = new CancellationTokenSource();
        _previewLoadCancellation = cancellation;
        try
        {
            var entry = await EnsureRowDataAsync(row, cancellation.Token);
            if (entry is null || cancellation.IsCancellationRequested || IsArchiveBusy ||
                !ReferenceEquals(NpkFileListBox.SelectedItem, row))
            {
                return;
            }

            if (_currentRow is not null && _currentRow != row)
            {
                _currentRow.State = ArchiveEntryState.Cached;
            }
            row.State = ArchiveEntryState.PrimaryLoad;
            _currentRow = row;
            await Preview.SetFileAsync(entry);
        }
        finally
        {
            if (ReferenceEquals(_previewLoadCancellation, cancellation))
            {
                _previewLoadCancellation = null;
            }
        }
    }

    private async void OnListDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (_listLocked || IsArchiveBusy)
        {
            return;
        }

        var source = e.Source as Visual;
        if ((source as ListBoxItem ?? source?.FindAncestorOfType<ListBoxItem>())?.DataContext is ArchiveDirectoryRow folder)
        {
            if (source is not Button && source?.FindAncestorOfType<Button>() is null)
            {
                SetFolderExpanded(folder, !folder.IsExpanded);
                e.Handled = true;
            }
            return;
        }

        if (NpkFileListBox.SelectedItem is not EntryRow { Entry: not null } row)
        {
            return;
        }
        var entry = await EnsureRowDataAsync(row);
        if (entry is null || IsArchiveBusy || !ReferenceEquals(NpkFileListBox.SelectedItem, row))
        {
            return;
        }
        var isText = entry.DataFlags.HasFlag(ArchiveEntryDataFlags.Text);
        var viewer = Preview.Viewers[
            Math.Max(0, ViewerRegistry.FindBestViewerIndex(
                Preview.Viewers, entry.Extension, isText))];
        await OpenEntryWithAsync(entry, viewer.GetType());
    }

    private void OnListPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_listLocked || IsArchiveBusy || !e.GetCurrentPoint(NpkFileListBox).Properties.IsRightButtonPressed)
        {
            return;
        }

        var source = e.Source as Visual;
        var item = source as ListBoxItem ?? source?.FindAncestorOfType<ListBoxItem>();
        if (item?.DataContext is not (EntryRow or ArchiveDirectoryRow))
        {
            return;
        }
        var clicked = item.DataContext;
        if (!NpkFileListBox.SelectedItems!.Contains(clicked))
        {
            NpkFileListBox.SelectedItems.Clear();
            NpkFileListBox.SelectedItems.Add(clicked);
        }
        ShowContextMenu();
    }

    private void ShowContextMenu()
    {
        var selection = NpkFileListBox.SelectedItems?.Cast<object>().ToArray() ?? [];
        var rows = _entryTree.SelectedFiles(selection);
        if (rows.Count == 0)
        {
            return;
        }

        var menu = new ContextMenu();
        var extract = new MenuItem { Header = "Extract" };
        extract.Click += async (_, _) => await ExtractRowsAsync(rows, decoded: true);
        menu.Items.Add(extract);

        if (rows.Any(row => row.Entry?.HasDecodedView == true))
        {
            var raw = new MenuItem { Header = "Extract Raw" };
            raw.Click += async (_, _) => await ExtractRowsAsync(rows, decoded: false);
            menu.Items.Add(raw);
        }

        if (rows.Any(row => row.DisplayName.ToLowerInvariant().EndsWith(".wem") ||
                            row.DisplayName.ToLowerInvariant().EndsWith(".bnk")))
        {
            var audio = new MenuItem { Header = "Extract Audio (transcode)" };
            audio.Click += async (_, _) => await ExtractRowsAsync(rows, decoded: true, transcodeAudio: true);
            menu.Items.Add(audio);
        }

        if (rows.Any(row => row.DisplayName.ToLowerInvariant().EndsWith(".nbs")))
        {
            var video = new MenuItem { Header = "Extract Video" };
            video.Click += async (_, _) => await ExtractNbsAsync(rows, "mkv");
            menu.Items.Add(video);
            var mp3 = new MenuItem { Header = "Extract Audio (MP3)" };
            mp3.Click += async (_, _) => await ExtractNbsAsync(rows, "mp3");
            menu.Items.Add(mp3);
        }

        var files = selection.OfType<EntryRow>().ToList();
        if (files.Count > 0)
        {
            menu.Items.Add(new Separator());
            foreach (var viewer in Preview.Viewers)
            {
                var viewerType = viewer.GetType();
                var item = new MenuItem { Header = "Open in " + viewer.ViewerName };
                item.Click += async (_, _) =>
                {
                    foreach (var row in files)
                    {
                        if (IsArchiveBusy)
                        {
                            return;
                        }

                        var entry = await EnsureRowDataAsync(row);
                        if (entry is not null && !IsArchiveBusy)
                        {
                            await OpenEntryWithAsync(entry, viewerType, activate: false);
                        }
                    }
                    if (_viewerWindows.TryGetValue(viewerType, out var window))
                    {
                        window.Activate();
                    }
                };
                menu.Items.Add(item);
            }
        }

        if (selection is [EntryRow file])
        {
            menu.Items.Add(new Separator());
            var rename = new MenuItem { Header = "Rename" };
            rename.Click += async (_, _) => await RenameAsync(file);
            menu.Items.Add(rename);
        }

        menu.Open(NpkFileListBox);
    }

    private async Task OpenCurrentEntryInViewerAsync(Type viewerType)
    {
        if (!IsArchiveBusy && NpkFileListBox.SelectedItem is EntryRow { Entry: not null } row)
        {
            var entry = await EnsureRowDataAsync(row);
            if (entry is not null && !IsArchiveBusy && ReferenceEquals(NpkFileListBox.SelectedItem, row))
            {
                await OpenEntryWithAsync(entry, viewerType);
            }
        }
    }

    private async Task OpenEntryWithAsync(ArchiveEntry entry, Type viewerType, bool activate = true)
    {
        if (!_viewerWindows.TryGetValue(viewerType, out var window))
        {
            window = new ViewerTabWindow(
                () => Activator.CreateInstance(viewerType) as ViewerBase
                      ?? throw new InvalidOperationException($"Cannot create viewer {viewerType.Name}"),
                ViewerTitle(viewerType));

            // A closed window cannot be shown again, so drop the cached instance
            // as soon as it closes and create a fresh one on the next open.
            var created = window;
            created.Closed += (_, _) =>
            {
                if (_viewerWindows.TryGetValue(viewerType, out var cached) &&
                    ReferenceEquals(cached, created))
                {
                    _viewerWindows.Remove(viewerType);
                }
            };
            _viewerWindows[viewerType] = created;
        }
        window.Show();
        if (activate)
        {
            window.Activate();
        }
        await window.OpenAsync(entry, CurrentArchive, _session?.GameId);
    }

    private string ViewerTitle(Type viewerType) =>
        Preview.Viewers.FirstOrDefault(viewer => viewer.GetType() == viewerType)?.ViewerName
        ?? viewerType.Name;

    private async Task RenameAsync(EntryRow row)
    {
        if (row.Entry is null || IsArchiveBusy || !IsCurrentRow(row))
        {
            return;
        }

        var name = await PromptAsync("Rename", "New file name:", row.Entry.Filename);
        if (string.IsNullOrWhiteSpace(name) || IsArchiveBusy || !IsCurrentRow(row))
        {
            return;
        }
        row.Entry.Filename = name;
        row.DisplayName = NpkUtil.GetFilenameInConfig(_config, CurrentArchive!.GetEntryInfo(row.Row), row.Entry);
        RefreshVisibleRows();
    }

    private async Task ExtractAllAsync(bool visibleOnly)
    {
        var rows = (visibleOnly ? _filteredRows : _allRows).ToList();
        await ExtractRowsAsync(rows, decoded: true);
    }

    private Task ExtractRowsAsync(List<EntryRow> rows, bool decoded, bool transcodeAudio = false)
    {
        var configured = _settings.GetString("audio.wwise_export", "origin");
        var audioTarget = transcodeAudio && configured == "origin" ? "ogg" : configured;
        var videoTarget = _settings.GetString("video.nbs_export", "mkv");
        var title = transcodeAudio
            ? "Converting audio…"
            : decoded ? "Extracting files…" : "Extracting raw files…";
        return ExportWithPickerAsync(rows, new ArchiveExportOptions(decoded, audioTarget, videoTarget), title);
    }

    private Task ExtractNbsAsync(List<EntryRow> rows, string kind) =>
        ExportWithPickerAsync(rows, new ArchiveExportOptions(true, "origin", "origin") { NbsOnlyTarget = kind },
            "Exporting video…");

    private async Task ExportWithPickerAsync(List<EntryRow> rows, ArchiveExportOptions options, string title)
    {
        if (IsArchiveBusy || _session is not { } session || TopLevel.GetTopLevel(this) is not { } top)
        {
            return;
        }

        var folders = await top.StorageProvider.OpenFolderPickerAsync(
            new FolderPickerOpenOptions { Title = "Select Output Folder" });
        if (folders.Count == 0 || IsArchiveBusy || !ReferenceEquals(_session, session))
        {
            return;
        }

        var items = rows.Where(IsCurrentRow).Select(row => new ArchiveExportItem(row.Row, row.Entry)).ToArray();
        var root = folders[0].Path.LocalPath;
        await (_archiveOperation = RunExportAsync(session, items, root, options, title));
        if (!_closingRequested)
        {
            RefreshVisibleRows();
        }
    }

    private async Task RunExportAsync(
        ArchiveSession session, ArchiveExportItem[] items, string root, ArchiveExportOptions options, string title)
    {
        var progress = BeginExport(title, items.Length);
        IReadOnlyList<string> failures;
        try
        {
            failures = await session.RunAsync((reader, token) =>
                ArchiveExport.Run(reader, items, root, options, progress, token));
        }
        catch (Exception exception)
        {
            Log.Error($"Export could not finish: {exception.Message}");
            failures = [exception.Message];
        }
        finally
        {
            EndExport();
        }

        if (failures.Count > 0 && !_closingRequested)
        {
            var details = string.Join("\n", failures.Take(3));
            await ShowMessageAsync("Export failed",
                $"{failures.Count} file(s) could not be exported.\n{details}", okOnly: true);
        }
    }

    /// <summary>
    /// Shows the inline progress bar for an export run, mirroring the Python
    /// viewer's `_begin_progress` helper (npk_file_list.py) that reuses the
    /// same bar as archive loading.
    /// </summary>
    private IProgress<int> BeginExport(string title, int total)
    {
        _exporting = true;
        OpenFileMenuItem.IsEnabled = false;
        ActiveConfigComboBox.IsEnabled = false;
        UnloadNpkMenuItem.IsEnabled = false;
        _exportTitle = title;
        ExportProgressText.Text = $"{title} 0/{total}";
        ExportProgressBar.Maximum = Math.Max(1, total);
        ExportProgressBar.Value = 0;
        ExportProgressPanel.IsVisible = true;
        ExtractAllButton.IsEnabled = false;
        ExtractFilteredButton.IsEnabled = false;
        SetListLocked(true);
        var generation = ++_exportGeneration;
        return new ExportProgress(total, (value, count) => ApplyExportProgress(generation, value, count));
    }

    private void ApplyExportProgress(int generation, int value, int total)
    {
        if (!_exporting || generation != _exportGeneration)
        {
            return;
        }
        ExportProgressBar.Value = value;
        ExportProgressText.Text = $"{_exportTitle} {value}/{total}";
    }

    private void EndExport()
    {
        _exporting = false;
        OpenFileMenuItem.IsEnabled = true;
        ActiveConfigComboBox.IsEnabled = true;
        UnloadNpkMenuItem.IsEnabled = _session is not null;
        ExportProgressPanel.IsVisible = false;
        ExportProgressBar.Value = 0;
        ExportProgressText.Text = string.Empty;
        ExtractAllButton.IsEnabled = true;
        ExtractFilteredButton.IsEnabled = true;
        SetListLocked(false);
    }

    /// <summary>
    /// Reports export progress from the writing loop without flooding the
    /// dispatcher: updates are throttled to one per 50 ms, and the final value
    /// always goes through so the bar reaches 100%.
    /// </summary>
    private sealed class ExportProgress(int total, Action<int, int> apply) : IProgress<int>
    {
        private readonly int _total = Math.Max(1, total);
        private long _lastTick;

        public void Report(int value)
        {
            var now = Environment.TickCount64;
            if (value < _total && now - _lastTick < 50)
            {
                return;
            }
            _lastTick = now;
            Dispatcher.UIThread.Post(() => apply(value, _total), DispatcherPriority.Normal);
        }
    }

    private void SetListLocked(bool locked)
    {
        _listLocked = locked;
        NpkFileListBox.IsHitTestVisible = !locked;
        NpkFileListBox.Opacity = locked ? 0.7 : 1.0;
    }

    private async void OnUnloadNpkClick(object? sender, RoutedEventArgs e)
    {
        if (!IsArchiveBusy)
        {
            await UnloadNpkAsync();
        }
    }

    private Task UnloadNpkAsync()
    {
        if (_archiveUnloadTask.IsCompleted)
        {
            _archiveUnloadTask = ResetArchiveAsync();
        }

        return _archiveUnloadTask;
    }

    private async Task ResetArchiveAsync()
    {
        var session = _session;
        _session = null;
        _previewLoadCancellation?.Cancel();
        _bipedHeadEntries.Clear();

        foreach (var window in _viewerWindows.Values.ToList())
        {
            window.Close();
        }
        _viewerWindows.Clear();

        Preview.Clear();
        Preview.SetArchive(null, null);
        _entryTree.Reset();
        _filteredRows.Clear();
        _allRows.Clear();
        NpkFileListBox.ItemsSource = Array.Empty<object>();
        _currentRow = null;
        _wwiseIndex = null;
        Title = "NeoXtractor";
        UnloadNpkMenuItem.IsEnabled = false;
        ExtractButtonsPanel.IsVisible = false;
        LoadingProgressBar.IsVisible = false;
        CancelButton.IsVisible = false;
        SetListLocked(_loading || _closingRequested);

        if (session is not null)
        {
            try
            {
                await session.DisposeAsync();
            }
            catch (Exception exception)
            {
                Log.Error($"Failed to release archive resources: {exception.Message}");
            }
        }
    }

    private async void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_closeApproved)
        {
            return;
        }

        e.Cancel = true;
        if (_closingRequested)
        {
            return;
        }

        _closingRequested = true;
        try
        {
            // Let the canceled Closing event finish before issuing the final Close.
            await Task.Yield();
            if (_viewerWindows.Values.Any(window => window.IsVisible) &&
                !await ShowMessageAsync("Close Viewers",
                    "There are still viewer windows open.\nAre you sure you want to quit?", okOnly: false))
            {
                return;
            }

            _loadCancellation?.Cancel();
            await Task.WhenAny(_archiveOperation);
            await UnloadNpkAsync();
            _configManager.SaveToSettings(_settings);
            _closeApproved = true;
            Close();
        }
        catch (Exception exception)
        {
            Log.Error($"Failed to close the main window: {exception.Message}");
        }
        finally
        {
            _closingRequested = false;
            if (!_closeApproved)
            {
                SetListLocked(_loading || _exporting);
            }
        }
    }

    private void OnSettingsClick(object? sender, RoutedEventArgs e)
    {
        var window = new SettingsWindow(_settings, _theme);
        window.ShowDialog(this);
    }

    private void OnConfigManagerClick(object? sender, RoutedEventArgs e)
    {
        var window = new ConfigManagerWindow(
            _settings,
            _configManager,
            () => CurrentArchive is not null,
            () => _config);
        window.Closed += (_, _) =>
        {
            RefreshConfigList();
            if (_config is not null && ActiveConfigComboBox.ItemCount > 0)
            {
                var index = _configManager.Configs.IndexOf(_config);
                if (index >= 0)
                {
                    _suppressConfigChange = true;
                    ActiveConfigComboBox.SelectedIndex = index;
                    _suppressConfigChange = false;
                }
            }
        };
        window.ShowDialog(this);
    }

    private void OnAboutClick(object? sender, RoutedEventArgs e)
    {
        new AboutWindow().ShowDialog(this);
    }

    private async Task OpenId5WindowAsync()
    {
        if (_config?.WwiseEventMap != true)
        {
            await ShowMessageAsync("ID5 Path Mapping",
                "This feature is only available for Identity V configs "
                + "(wwise_event_map enabled).", okOnly: true);
            return;
        }
        // Mirrors the Qt dialog: without an IDX package there is nothing to map,
        // and the event-hash row (with its .bin picker) would stay hidden because
        // the window only treats wwise.idx as Wwise-scoped.
        if (_session is not { Reader: IPathMappedArchive idxFile } session || string.IsNullOrEmpty(idxFile.IndexPath))
        {
            await ShowMessageAsync("ID5 Path Mapping",
                "Open an IDX package first.", okOnly: true);
            return;
        }
        if (GameUiExtensions.Find(_config?.GameId) is not { } ui)
        {
            await ShowMessageAsync("ID5 Path Mapping",
                "This game does not provide a path mapping dialog.", okOnly: true);
            return;
        }

        // The plugin updates the index in place. Finish queued reads before handing it the reader.
        await session.RunAsync(static (_, _) => true);
        if (_closingRequested)
        {
            return;
        }

        if (await ui.ShowPathMappingDialogAsync(this, idxFile, _wwiseIndex) is { } mapping)
        {
            _wwiseIndex = mapping;
        }
        if (CurrentArchive is IPathMappedArchive idx && _wwiseIndex is { } wwiseIndex)
        {
            var dedupeMedia = _settings.Get("audio.wwise_dedupe_media", true);
            var isWwise = IsWwiseArchive(idx.IndexPath);
            await Task.Run(() =>
            {
                // Only `wwise.idx` is expanded into individual media; other
                // packages just get their restored paths labelled.
                if (isWwise)
                {
                    wwiseIndex.ExpandBanks(idx, dedupeMedia);
                }
                wwiseIndex.ApplyBankLabels(idx);
            });
        }

        // Path restoration for non-Wwise packages rewrites the index names in
        // place, so the list must be rebuilt even when no Wwise index exists.
        RebuildRows();
    }

    private async Task<bool> ShowMessageAsync(string title, string text, bool okOnly)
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

        return await window.ShowDialog<bool>(this);
    }

    private async Task<string?> PromptAsync(string title, string label, string initial)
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
        return await window.ShowDialog<string?>(this);
    }
}
