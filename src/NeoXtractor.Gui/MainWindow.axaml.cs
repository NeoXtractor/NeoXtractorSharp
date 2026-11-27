using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using NeoXtractor.Core;
using NeoXtractor.Core.Archives;
using NeoXtractor.Core.Infrastructure;
using NeoXtractor.Core.Mapping;
using NeoXtractor.Core.Npk;
using NeoXtractor.Core.Plugins;
using NeoXtractor.Core.Wpk;
using NeoXtractor.Gui.Abstractions;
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
        NpkEntryFileCategories.Mesh,
        NpkEntryFileCategories.Texture,
        NpkEntryFileCategories.Character,
        NpkEntryFileCategories.Bank,
        NpkEntryFileCategories.Skin,
        NpkEntryFileCategories.Xml,
        NpkEntryFileCategories.Csb,
        NpkEntryFileCategories.Other,
    ];

    private readonly SettingsManager _settings = null!;
    private readonly ConfigManager _configManager = null!;
    private readonly ThemeManager _theme = null!;
    private readonly ObservableCollection<EntryRow> _visibleRows = [];
    private readonly List<EntryRow> _allRows = [];
    private readonly NpkEntryFilter _filter = new();
    private readonly Dictionary<Type, ViewerTabWindow> _viewerWindows = [];
    private IArchiveReader? _file;
    private GameConfig? _config;
    private IWwiseMapping? _wwiseIndex;
    private bool _loading;
    private CancellationTokenSource? _loadCancellation;
    private bool _listLocked;
    private bool _suppressConfigChange;
    private bool _exporting;
    private string _exportTitle = string.Empty;
    private EntryRow? _currentRow;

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

        NpkFileListBox.ItemsSource = _visibleRows;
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
            BipedHeadCheckBox.IsVisible = _filter.FilterType == NpkEntryFileCategories.Mesh;
            RefreshVisibleRows();
        };
        BipedHeadCheckBox.IsCheckedChanged += (_, _) =>
        {
            _filter.MeshBipedHead = BipedHeadCheckBox.IsChecked == true;
            RefreshVisibleRows();
        };

        NpkFileListBox.SelectionChanged += OnSelectionChanged;
        NpkFileListBox.DoubleTapped += OnListDoubleTapped;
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
            item.Click += (_, _) => OpenCurrentEntryInViewer(viewerType);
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
        id5.Click += (_, _) => OpenId5Window();
        ToolsMenu.Items.Add(id5);
    }

    private void RefreshConfigList()
    {
        _suppressConfigChange = true;
        ActiveConfigComboBox.Items.Clear();
        foreach (var config in _configManager.Configs)
        {
            ActiveConfigComboBox.Items.Add(config.Name);
        }
        if (ActiveConfigComboBox.ItemCount > 0)
        {
            ActiveConfigComboBox.SelectedIndex = 0;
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
        if (_suppressConfigChange)
        {
            return;
        }
        if (ActiveConfigComboBox.SelectedIndex < 0 ||
            ActiveConfigComboBox.SelectedIndex >= _configManager.Configs.Count)
        {
            return;
        }

        if (_file is not null)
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
            UnloadNpk();
        }

        _config = _configManager.Configs[ActiveConfigComboBox.SelectedIndex];
        UpdateId5MenuState();
    }

    private async void OnOpenFileClick(object? sender, RoutedEventArgs e)
    {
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

        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open Archive File",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("Supported Files (*.npk *.expk *.idx *.wpk)")
                {
                    Patterns = ["*.npk", "*.expk", "*.idx", "*.wpk"],
                },
                new FilePickerFileType("NPK Files (*.npk *.expk)") { Patterns = ["*.npk", "*.expk"] },
                new FilePickerFileType("IDX Files (*.idx)") { Patterns = ["*.idx"] },
                new FilePickerFileType("WPK Files (*.wpk)") { Patterns = ["*.wpk"] },
                FilePickerFileTypes.All,
            ],
        });
        if (files.Count == 0)
        {
            return;
        }

        await LoadArchiveAsync(files[0].Path.LocalPath);
    }

    private async Task LoadArchiveAsync(string path)
    {
        if (_loading)
        {
            return;
        }

        UnloadNpk();
        using var cancellation = new CancellationTokenSource();
        _loadCancellation = cancellation;
        _loading = true;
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
                _config?.ReadOptions,
                new WpkOpenOptions
                {
                    MergeCounterpart = wwise,
                    RestorePaths = wwise,
                    GameId = gameId,
                }), cancellation.Token);

            _file = reader;
            cancellation.Token.ThrowIfCancellationRequested();
            Preview.Archive = reader;

            _allRows.Clear();
            for (var i = 0; i < reader.FileCount; i++)
            {
                var row = new EntryRow
                {
                    Row = i,
                    DisplayName = NpkUtil.GetFilenameInConfig(_config, i, reader, false, null),
                };
                _allRows.Add(row);
            }
            RefreshVisibleRows();

            LoadingProgressBar.IsIndeterminate = false;
            LoadingProgressBar.Maximum = Math.Max(1, reader.FileCount);
            var total = reader.FileCount;
            var indices = new int[total];
            for (var i = 0; i < total; i++)
            {
                indices[i] = i;
            }

            var published = 0;
            long releasedSinceGc = 0;
            // Decoding is decompression- and detection-heavy, so it scales with
            // cores; the upper bound keeps decoded payloads in flight (and
            // therefore the working set) from growing with the core count.
            var degree = Math.Clamp(Environment.ProcessorCount - 1, 1, 8);
            await Task.Run(
                () => ParallelEntryLoader.Load(
                    reader,
                    indices,
                    degree,
                    cancellation.Token,
                    retainData: false,
                    index =>
                    {
                        // The loader releases each payload right after this
                        // callback, so entries other than the Wwise banks are
                        // reloaded on demand instead of staying in memory.
                        var released = reader.FindEntryById(index)?.FileOriginalLength ?? 0;
                        if (released > 0)
                        {
                            releasedSinceGc += released;
                            // Large arrays live on the LOH, which is only
                            // reclaimed by a gen2 collection; without this a
                            // multi-gigabyte package keeps its working set even
                            // though nothing references the payloads.
                            if (releasedSinceGc > 256L * 1024 * 1024)
                            {
                                releasedSinceGc = 0;
                                GC.Collect(2, GCCollectionMode.Optimized, blocking: false);
                            }
                        }

                        var done = ++published;
                        if ((done & 127) == 0)
                        {
                            Dispatcher.UIThread.Post(() =>
                            {
                                if (ReferenceEquals(_loadCancellation, cancellation) &&
                                    !cancellation.IsCancellationRequested)
                                {
                                    LoadingProgressBar.Value = done;
                                }
                            });
                        }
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
            if (wwise && IsWwiseArchive(path) && reader is IdxWpkFile idxFile)
            {
                var dedupeMedia = _settings.Get("audio.wwise_dedupe_media", true);
                var mapping = PathMapping.Resolve(idxFile.GameId);
                _wwiseIndex = await Task.Run(() =>
                {
                    var index = mapping?.CreateWwiseMapping();
                    if (index is null)
                    {
                        return null;
                    }
                    index.LoadBundledIndex();
                    index.AutodetectThy(path);
                    index.MountArchiveBanks(idxFile);
                    index.ExpandBanks(idxFile, dedupeMedia);
                    index.ApplyBankLabels(idxFile);
                    return index;
                }, cancellation.Token);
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

            FilterAppliedRows();
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            Log.Info($"Archive load cancelled: {path}");
        }
        catch (Exception exception)
        {
            Log.Error($"Failed to load archive: {exception.Message}");
            await ShowMessageAsync("Error", exception.Message, okOnly: true);
            UnloadNpk();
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
                UnloadNpk();
            }
            else if (_file is not null)
            {
                ExtractButtonsPanel.IsVisible = true;
                UnloadNpkMenuItem.IsEnabled = true;
            }
        }
    }

    private void UpdateRowAfterLoad(int index)
    {
        if (index < 0 || index >= _allRows.Count)
        {
            return;
        }
        var row = _allRows[index];
        var entry = _file?.FindEntryById(index);
        if (entry is null)
        {
            return;
        }
        row.Entry = entry;
        row.IsLoaded = true;
        row.State = entry.State;
        row.IsError = entry.DataFlags.HasFlag(NpkEntryDataFlags.Error);
        row.IsEncrypted = entry.DataFlags.HasFlag(NpkEntryDataFlags.Encrypted);
        row.DisplayName = NpkUtil.GetFilenameInConfig(_config, index, _file!, true, entry);
        if (_wwiseIndex is not null && index < _file!.Indices.Count)
        {
            var label = _wwiseIndex.LabelForMd5(_file.Indices[index].RawHashHex);
            if (!string.IsNullOrEmpty(label))
            {
                row.DisplayName = label;
            }
        }
    }

    private void RefreshRowName(EntryRow row) => UpdateRowAfterLoad(row.Row);

    /// <summary>
    /// Entries are stored metadata-only after the initial scan, so anything that
    /// needs the payload (viewers, extraction, deep filters) reloads it here.
    /// </summary>
    private NpkEntry? EnsureRowData(EntryRow? row)
    {
        if (row?.Entry is null || _file is null)
        {
            return row?.Entry;
        }
        if (!row.Entry.DataReleased)
        {
            return row.Entry;
        }
        try
        {
            var entry = _file.LoadEntry(row.Row);
            ApplyReloadedEntry(row, entry);
            return entry;
        }
        catch (Exception exception)
        {
            Log.Error($"Failed to reload entry {row.Row}: {exception.Message}");
            return null;
        }
    }

    /// <summary>
    /// Payload reload for interactive paths; the read runs off the UI thread and
    /// the row is updated after it completes.
    /// </summary>
    private async Task<NpkEntry?> EnsureRowDataAsync(EntryRow? row)
    {
        var reader = _file;
        if (row?.Entry is null || reader is null)
        {
            return row?.Entry;
        }
        if (!row.Entry.DataReleased)
        {
            return row.Entry;
        }
        try
        {
            var entry = await Task.Run(() => reader.LoadEntry(row.Row));
            if (!ReferenceEquals(_file, reader))
            {
                return null;
            }
            ApplyReloadedEntry(row, entry);
            return entry;
        }
        catch (Exception exception)
        {
            Log.Error($"Failed to reload entry {row.Row}: {exception.Message}");
            return null;
        }
    }

    private void ApplyReloadedEntry(EntryRow row, NpkEntry entry)
    {
        var wasUnavailable = row.Entry?.FormatMetadata.ContainsKey("load_error") == true;
        if (!wasUnavailable && row.Entry is { } previous && !string.IsNullOrEmpty(previous.Filename))
        {
            entry.Filename = previous.Filename;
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
        if (_file is null)
        {
            RefreshVisibleRows();
            return;
        }
        for (var i = 0; i < _file.FileCount; i++)
        {
            _allRows.Add(new EntryRow
            {
                Row = i,
                DisplayName = NpkUtil.GetFilenameInConfig(_config, i, _file, false, null),
            });
        }
        foreach (var row in _allRows)
        {
            UpdateRowAfterLoad(row.Row);
        }
        RefreshVisibleRows();
    }

    private static bool IsWwiseArchive(string? path) =>
        string.Equals(
            Path.GetFileNameWithoutExtension(path ?? string.Empty),
            "wwise",
            StringComparison.OrdinalIgnoreCase);

    private void FilterAppliedRows()
    {
        var selected = _currentRow;
        RefreshVisibleRows();
        if (selected is not null && selected.IsVisible)
        {
            NpkFileListBox.SelectedItem = selected;
        }
    }

    private void RefreshVisibleRows()
    {
        _visibleRows.Clear();
        var needsPayload = _filter.FilterType == NpkEntryFileCategories.Mesh && _filter.MeshBipedHead;
        foreach (var row in _allRows)
        {
            if (needsPayload)
            {
                EnsureRowData(row);
            }
            row.IsVisible = _filter.IsVisible(row);
            if (row.IsVisible)
            {
                _visibleRows.Add(row);
            }
        }
        if (_visibleRows.Count > 0)
        {
            NpkFileListBox.ScrollIntoView(_visibleRows[0]);
        }
    }

    private async void OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_listLocked || _loading)
        {
            return;
        }
        if (NpkFileListBox.SelectedItem is not EntryRow row || row.Entry is null)
        {
            return;
        }
        var entry = await EnsureRowDataAsync(row);
        if (entry is null || !ReferenceEquals(NpkFileListBox.SelectedItem, row))
        {
            return;
        }

        if (_currentRow is not null && _currentRow != row)
        {
            _currentRow.State = NpkEntryState.Cached;
        }
        row.State = NpkEntryState.PrimaryLoad;
        _currentRow = row;
        await Preview.SetFileAsync(entry);
    }

    private async void OnListDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (_listLocked || _loading || NpkFileListBox.SelectedItem is not EntryRow row ||
            row.Entry is null)
        {
            return;
        }
        var entry = await EnsureRowDataAsync(row);
        if (entry is null || !ReferenceEquals(NpkFileListBox.SelectedItem, row))
        {
            return;
        }
        var isText = entry.DataFlags.HasFlag(NpkEntryDataFlags.Text);
        var viewer = Preview.Viewers[
            Math.Max(0, ViewerRegistry.FindBestViewerIndex(
                Preview.Viewers, entry.Extension, isText))];
        OpenEntryWith(entry, viewer.GetType());
    }

    private void OnListPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_listLocked || _loading || !e.GetCurrentPoint(NpkFileListBox).Properties.IsRightButtonPressed)
        {
            return;
        }

        var item = (e.Source as Visual)?.FindAncestorOfType<ListBoxItem>();
        if (item?.DataContext is EntryRow row && !NpkFileListBox.SelectedItems!.Contains(row))
        {
            NpkFileListBox.SelectedItems.Clear();
            NpkFileListBox.SelectedItems.Add(row);
        }
        ShowContextMenu(e);
    }

    private void ShowContextMenu(PointerPressedEventArgs e)
    {
        var rows = NpkFileListBox.SelectedItems?.OfType<EntryRow>().ToList() ?? [];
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

        menu.Items.Add(new Separator());
        foreach (var viewer in Preview.Viewers)
        {
            var viewerType = viewer.GetType();
            var item = new MenuItem { Header = "Open in " + viewer.ViewerName };
            item.Click += (_, _) =>
            {
                foreach (var row in rows)
                {
                    var entry = EnsureRowData(row);
                    if (entry is not null)
                    {
                        OpenEntryWith(entry, viewerType, activate: false);
                    }
                }
                if (_viewerWindows.TryGetValue(viewerType, out var window))
                {
                    window.Activate();
                }
            };
            menu.Items.Add(item);
        }

        if (rows.Count == 1)
        {
            menu.Items.Add(new Separator());
            var rename = new MenuItem { Header = "Rename" };
            rename.Click += async (_, _) => await RenameAsync(rows[0]);
            menu.Items.Add(rename);
        }

        menu.Open(NpkFileListBox);
    }

    private async void OpenCurrentEntryInViewer(Type viewerType)
    {
        if (NpkFileListBox.SelectedItem is EntryRow { Entry: not null } row)
        {
            var entry = await EnsureRowDataAsync(row);
            if (entry is not null)
            {
                OpenEntryWith(entry, viewerType);
            }
        }
    }

    private async void OpenEntryWith(NpkEntry entry, Type viewerType, bool activate = true)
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
        await window.OpenAsync(entry, _file);
    }

    private string ViewerTitle(Type viewerType) =>
        Preview.Viewers.FirstOrDefault(viewer => viewer.GetType() == viewerType)?.ViewerName
        ?? viewerType.Name;

    private async Task RenameAsync(EntryRow row)
    {
        if (row.Entry is null)
        {
            return;
        }
        var name = await PromptAsync("Rename", "New file name:", row.Entry.Filename);
        if (string.IsNullOrWhiteSpace(name))
        {
            return;
        }
        row.Entry.Filename = name;
        row.DisplayName = NpkUtil.GetFilenameInConfig(
            _config, row.Row, _file!, true, row.Entry);
        FilterAppliedRows();
    }

    private async Task ExtractAllAsync(bool visibleOnly)
    {
        var rows = visibleOnly ? _visibleRows.ToList() : _allRows.ToList();
        await ExtractRowsAsync(rows, decoded: true);
    }

    private async Task ExtractRowsAsync(List<EntryRow> rows, bool decoded, bool transcodeAudio = false)
    {
        if (_exporting || TopLevel.GetTopLevel(this) is not { } top)
        {
            return;
        }
        var folders = await top.StorageProvider.OpenFolderPickerAsync(
            new FolderPickerOpenOptions { Title = "Select Output Folder" });
        if (folders.Count == 0)
        {
            return;
        }

        var root = folders[0].Path.LocalPath;
        var configured = _settings.GetString("audio.wwise_export", "origin");
        // The context-menu "Extract Audio (transcode)" defaults to Ogg when the
        // setting keeps originals (npk_file_list.py `extract_audio`).
        var target = transcodeAudio && configured == "origin" ? "ogg" : configured;
        var videoTarget = _settings.GetString("video.nbs_export", "mkv");
        var failures = new List<string>();
        var title = transcodeAudio
            ? "Converting audio…"
            : decoded ? "Extracting files…" : "Extracting raw files…";
        var progress = BeginExport(title, rows.Count);
        try
        {
            for (var index = 0; index < rows.Count; index++)
            {
                progress.Report(index);
                var row = rows[index];
                if (row.Entry is null || EnsureRowData(row) is null)
                {
                    continue;
                }
                if (row.Entry.FormatMetadata.TryGetValue("load_error", out var loadError))
                {
                    failures.Add($"{row.Entry.Filename}: {loadError}");
                    continue;
                }

                var relative = ExportRelativePath(row.Entry.GetExportFilename(decoded), row.Row);
                var output = Path.Combine(root, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(output)!);

                var extension = row.Entry.Extension.ToLowerInvariant();
                if (decoded && (transcodeAudio || target != "origin") &&
                    (extension == "wem" || extension == "bnk"))
                {
                    try
                    {
                        if (extension == "wem")
                        {
                            var (converted, suffix) = EncodeWem(row.Entry.Data, target);
                            var targetPath = Path.ChangeExtension(output, suffix);
                            await File.WriteAllBytesAsync(targetPath, converted);
                            continue;
                        }

                        var bank = new Core.Audio.Wwise.BnkContainer.Bnk(row.Entry.Data);
                        var folder = Path.Combine(root, Path.GetDirectoryName(relative) ?? string.Empty,
                            Path.GetFileNameWithoutExtension(relative));
                        Directory.CreateDirectory(folder);
                        foreach (var (fileId, content) in bank.Files)
                        {
                            var (media, suffix) = EncodeWem(content, target);
                            await File.WriteAllBytesAsync(Path.Combine(folder, $"{fileId}.{suffix}"), media);
                        }
                        continue;
                    }
                    catch (Exception exception)
                    {
                        Log.Warning($"Audio transcode failed for {row.Entry.Filename}: {exception.Message}");
                        failures.Add($"{row.Entry.Filename}: {exception.Message}");
                        continue;
                    }
                }

                if (decoded && extension == "nbs" && videoTarget != "origin")
                {
                    try
                    {
                        var video = Core.Infrastructure.ExportFormats.NbsVideo(row.Entry.Data, videoTarget);
                        await File.WriteAllBytesAsync(Path.ChangeExtension(output, videoTarget), video);
                    }
                    catch (Exception exception)
                    {
                        Log.Warning($"NBS export failed for {row.Entry.Filename}: {exception.Message}");
                        failures.Add($"{row.Entry.Filename}: {exception.Message}");
                    }
                    continue;
                }

                await File.WriteAllBytesAsync(output, row.Entry.GetExportData(decoded));
            }
            progress.Report(rows.Count);
        }
        finally
        {
            EndExport();
        }
        if (failures.Count > 0)
        {
            var details = string.Join("\n", failures.Take(3));
            await ShowMessageAsync("Export failed",
                $"{failures.Count} file(s) could not be exported.\n{details}",
                okOnly: true);
        }
    }

    /// <summary>
    /// Convert a WEM to the requested format without silently changing formats.
    /// </summary>
    private static (byte[] Data, string Suffix) EncodeWem(byte[] data, string target)
    {
        return (target == "ogg" ? Core.Infrastructure.ExportFormats.WwiseOgg(data)
                                : Core.Audio.Wwise.Wem.Convert(data, target), target);
    }

    private async Task ExtractNbsAsync(List<EntryRow> rows, string kind)
    {
        if (_exporting || TopLevel.GetTopLevel(this) is not { } top)
        {
            return;
        }
        var folders = await top.StorageProvider.OpenFolderPickerAsync(
            new FolderPickerOpenOptions { Title = "Select Output Folder" });
        if (folders.Count == 0)
        {
            return;
        }

        var root = folders[0].Path.LocalPath;
        var progress = BeginExport("Exporting video…", rows.Count);
        try
        {
            for (var index = 0; index < rows.Count; index++)
            {
                progress.Report(index);
                var row = rows[index];
                if (row.Entry is null ||
                    !row.Entry.Extension.Equals("nbs", StringComparison.OrdinalIgnoreCase) ||
                    EnsureRowData(row) is null)
                {
                    continue;
                }
                try
                {
                    var video = Core.Video.NewBasis.Nbs.Parse(row.Entry.Data);
                    var payload = kind == "mp3" ? video.Audio?.Mp3 : Core.Video.NewBasis.Nbs.ToMkv(video);
                    if (payload is null)
                    {
                        continue;
                    }
                    // Match the regular Extract path: keep the entry's relative
                    // directory tree instead of flattening everything into root.
                    var relative = ExportRelativePath(row.Entry.GetExportFilename(true), row.Row);
                    var output = Path.ChangeExtension(Path.Combine(root, relative), kind);
                    Directory.CreateDirectory(Path.GetDirectoryName(output)!);
                    await File.WriteAllBytesAsync(output, payload);
                }
                catch (Exception exception)
                {
                    Log.Warning($"NBS export failed for {row.Entry.Filename}: {exception.Message}");
                }
            }
            progress.Report(rows.Count);
        }
        finally
        {
            EndExport();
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
        _exportTitle = title;
        ExportProgressText.Text = $"{title} 0/{total}";
        ExportProgressBar.Maximum = Math.Max(1, total);
        ExportProgressBar.Value = 0;
        ExportProgressPanel.IsVisible = true;
        ExtractAllButton.IsEnabled = false;
        ExtractFilteredButton.IsEnabled = false;
        SetListLocked(true);
        return new ExportProgress(total, ApplyExportProgress);
    }

    private void ApplyExportProgress(int value, int total)
    {
        if (!_exporting)
        {
            return;
        }
        ExportProgressBar.Value = value;
        ExportProgressText.Text = $"{_exportTitle} {value}/{total}";
    }

    private void EndExport()
    {
        _exporting = false;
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

    private static string ExportRelativePath(string filename, int rowIndex)
    {
        var parts = filename
            .Replace('\\', '/')
            .Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Where(part => part is not "." and not "..")
            .ToList();
        if (parts.Count == 0)
        {
            return $"unknown_file_{rowIndex}";
        }
        foreach (var invalid in Path.GetInvalidFileNameChars())
        {
            parts[^1] = parts[^1].Replace(invalid, '_');
        }
        return Path.Combine(parts.ToArray());
    }

    private void SetListLocked(bool locked)
    {
        _listLocked = locked;
        NpkFileListBox.IsHitTestVisible = !locked;
        NpkFileListBox.Opacity = locked ? 0.7 : 1.0;
    }

    private void OnUnloadNpkClick(object? sender, RoutedEventArgs e) => UnloadNpk();

    private void UnloadNpk()
    {
        // Viewer windows keep their own NpkEntry payloads and LibVLC resources,
        // so they have to go before the archive can be collected.
        foreach (var window in _viewerWindows.Values.ToList())
        {
            window.Close();
        }
        _viewerWindows.Clear();

        Preview.Clear();
        Preview.Archive = null;
        _visibleRows.Clear();
        _allRows.Clear();
        _currentRow = null;
        _file?.Dispose();
        _file = null;
        _wwiseIndex = null;
        Title = "NeoXtractor";
        UnloadNpkMenuItem.IsEnabled = false;
        ExtractButtonsPanel.IsVisible = false;
        LoadingProgressBar.IsVisible = false;
        CancelButton.IsVisible = false;
        if (_exporting)
        {
            EndExport();
        }
        SetListLocked(false);
        _loading = false;

        // Decoded payloads sit on the large object heap, which only a gen2
        // collection reclaims; without this the working set stays high until
        // the next natural collection.
        GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
    }

    private async void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_viewerWindows.Values.Any(window => window.IsVisible))
        {
            e.Cancel = true;
            var confirmed = await ShowMessageAsync(
                "Close Viewers",
                "There are still viewer windows open.\nAre you sure you want to quit?",
                okOnly: false);
            if (confirmed)
            {
                _configManager.SaveToSettings(_settings);
                // Closing each window removes it from the cache, so iterate a copy.
                foreach (var window in _viewerWindows.Values.ToList())
                {
                    window.Close();
                }
                Close();
            }
        }
        else
        {
            _configManager.SaveToSettings(_settings);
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
            () => _file is not null,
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

    private async void OpenId5Window()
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
        if (_file is not IdxWpkFile idxFile || string.IsNullOrEmpty(idxFile.IdxPath))
        {
            await ShowMessageAsync("ID5 Path Mapping",
                "Open an IDX package first.", okOnly: true);
            return;
        }
        if (_loading)
        {
            await ShowMessageAsync("ID5 Path Mapping",
                "Wait for the package to finish loading, then open this dialog.", okOnly: true);
            return;
        }

        if (GameUiExtensions.Find(_config?.GameId) is not { } ui)
        {
            await ShowMessageAsync("ID5 Path Mapping",
                "This game does not provide a path mapping dialog.", okOnly: true);
            return;
        }

        if (await ui.ShowPathMappingDialogAsync(this, idxFile, _wwiseIndex) is { } mapping)
        {
            _wwiseIndex = mapping;
        }
        if (_file is IdxWpkFile idx && _wwiseIndex is { } wwiseIndex)
        {
            var dedupeMedia = _settings.Get("audio.wwise_dedupe_media", true);
            var isWwise = IsWwiseArchive(idx.IdxPath);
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
        FilterAppliedRows();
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
