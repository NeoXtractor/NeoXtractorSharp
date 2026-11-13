using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text;
using System.Windows.Input;
using Avalonia.Media.Imaging;
using NeoXtractor.Core;
using NeoXtractor.Core.Archives;
using NeoXtractor.Core.Images;
using NeoXtractor.Core.Infrastructure;
using NeoXtractor.Core.Npk;
using NeoXtractor.Gui.Utils;

namespace NeoXtractor.Gui;

/// <summary>
/// View model for the main window. The GUI only talks to the kernel through
/// <see cref="NpkFile"/> / <see cref="GameConfig"/>; no format logic lives here.
/// </summary>
public sealed class MainWindowViewModel : INotifyPropertyChanged
{
    private IArchiveReader? _archive;
    private string _filter = string.Empty;
    private EntryItem? _selectedEntry;
    private string _status = "Ready. Open an NPK archive to begin.";
    private string _archiveInfo = "No archive loaded";
    private string _previewText = string.Empty;
    private string _previewHex = string.Empty;
    private string _previewInfo = string.Empty;
    private Bitmap? _previewImage;
    private int _selectedConfigIndex;
    private bool _exportDecoded = true;
    private readonly List<EntryItem> _selectedItems = [];

    public MainWindowViewModel()
    {
        OpenCommand = new AsyncCommand(_ => OpenArchive());
        ExtractSelectedCommand = new AsyncCommand(_ => Extract(false));
        ExtractAllCommand = new AsyncCommand(_ => Extract(true));
        CloseCommand = new RelayCommand(_ => CloseArchive(), _ => _archive is not null);
        LoadConfigs();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public ObservableCollection<EntryItem> Entries { get; } = [];

    public ObservableCollection<EntryItem> FilteredEntries { get; } = [];

    public ObservableCollection<string> Configs { get; } = [];

    public IReadOnlyList<EntryItem> SelectedItems => _selectedItems;

    public ICommand OpenCommand { get; }
    public ICommand ExtractSelectedCommand { get; }
    public ICommand ExtractAllCommand { get; }
    public ICommand CloseCommand { get; }

    /// <summary>Set by the view to show the platform file picker.</summary>
    public Func<Task<string?>>? OpenFileRequest { get; set; }

    /// <summary>Set by the view to show the platform folder picker.</summary>
    public Func<Task<string?>>? OpenFolderRequest { get; set; }

    public string Filter
    {
        get => _filter;
        set
        {
            if (SetField(ref _filter, value))
            {
                RefreshFilter();
            }
        }
    }

    public EntryItem? SelectedEntry
    {
        get => _selectedEntry;
        set
        {
            if (SetField(ref _selectedEntry, value) && value is not null)
            {
                _ = LoadPreviewAsync(value);
            }
        }
    }

    public int SelectedConfigIndex
    {
        get => _selectedConfigIndex;
        set
        {
            if (SetField(ref _selectedConfigIndex, value))
            {
                // Like the Python GUI, changing the active config unloads the archive.
                CloseArchive();
                Status = $"Active config: {Configs[Math.Clamp(value, 0, Configs.Count - 1)]}. Open an archive to begin.";
            }
        }
    }

    public bool ExportDecoded
    {
        get => _exportDecoded;
        set => SetField(ref _exportDecoded, value);
    }

    public string Status
    {
        get => _status;
        set => SetField(ref _status, value);
    }

    public string ArchiveInfo
    {
        get => _archiveInfo;
        set => SetField(ref _archiveInfo, value);
    }

    public string PreviewText
    {
        get => _previewText;
        set => SetField(ref _previewText, value);
    }

    public string PreviewHex
    {
        get => _previewHex;
        set => SetField(ref _previewHex, value);
    }

    public string PreviewInfo
    {
        get => _previewInfo;
        set => SetField(ref _previewInfo, value);
    }

    public Bitmap? PreviewImage
    {
        get => _previewImage;
        set => SetField(ref _previewImage, value);
    }

    public void SetSelectedItems(IEnumerable<EntryItem> items)
    {
        _selectedItems.Clear();
        _selectedItems.AddRange(items);
        OnPropertyChanged(nameof(SelectedItems));
    }

    private void LoadConfigs()
    {
        Configs.Add("Default");
        var dir = Path.Combine(AppContext.BaseDirectory, "configs");
        if (!Directory.Exists(dir))
        {
            return;
        }
        foreach (var path in Directory.EnumerateFiles(dir, "*.json").OrderBy(p => p))
        {
            try
            {
                Configs.Add(GameConfig.FromFile(path).Name);
            }
            catch (Exception exc)
            {
                Log.Warning($"Skipping invalid config {path}: {exc.Message}");
            }
        }
    }

    private NpkReadOptions BuildReadOptions()
    {
        var options = new NpkReadOptions();
        var name = Configs.Count > 0
            ? Configs[Math.Clamp(SelectedConfigIndex, 0, Configs.Count - 1)]
            : "Default";
        var dir = Path.Combine(AppContext.BaseDirectory, "configs");
        if (!Directory.Exists(dir))
        {
            return options;
        }
        foreach (var path in Directory.EnumerateFiles(dir, "*.json"))
        {
            try
            {
                var config = GameConfig.FromFile(path);
                if (!string.Equals(config.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                return config.ReadOptions ?? options;
            }
            catch
            {
                // Ignore malformed config files.
            }
        }
        return options;
    }

    private async Task OpenArchive()
    {
        var path = OpenFileRequest is null ? null : await OpenFileRequest();
        if (string.IsNullOrEmpty(path))
        {
            return;
        }

        CloseArchive();
        Status = $"Opening {path}...";

        try
        {
            _archive = await Task.Run(() => ArchiveFactory.Open(path, BuildReadOptions(), new WpkOpenOptions
            {
                MergeCounterpart = true,
                RestorePaths = true,
            }));
            ArchiveInfo = $"{Path.GetFileName(path)} - {_archive.ArchiveType} - {_archive.FileCount} entries";
            foreach (var (index, i) in _archive.Indices.Select((index, i) => (index, i)))
            {
                Entries.Add(new EntryItem(i, index));
            }
            RefreshFilter();
            Status = $"Loaded {Entries.Count} entries.";
        }
        catch (Exception exc)
        {
            Log.Error($"Failed to open archive: {exc.Message}");
            Status = $"Failed: {exc.Message}";
        }
    }

    private void CloseArchive()
    {
        _archive?.Dispose();
        _archive = null;
        Entries.Clear();
        FilteredEntries.Clear();
        _selectedItems.Clear();
        SelectedEntry = null;
        PreviewText = string.Empty;
        PreviewHex = string.Empty;
        PreviewInfo = string.Empty;
        PreviewImage = null;
        ArchiveInfo = "No archive loaded";
    }

    private void RefreshFilter()
    {
        if (_archive is null)
        {
            return;
        }

        var pattern = string.IsNullOrWhiteSpace(Filter) ? null : Filter.Trim();
        FilteredEntries.Clear();
        foreach (var item in Entries)
        {
            if (pattern is null || Match(item.Name, pattern))
            {
                FilteredEntries.Add(item);
            }
        }
        Status = pattern is null
            ? $"{Entries.Count} entries."
            : $"{FilteredEntries.Count} / {Entries.Count} entries match \"{pattern}\".";
    }

    private static bool Match(string name, string pattern)
    {
        var regex = "^" + System.Text.RegularExpressions.Regex.Escape(pattern)
            .Replace("\\*", ".*", StringComparison.Ordinal)
            .Replace("\\?", ".", StringComparison.Ordinal) + "$";
        return System.Text.RegularExpressions.Regex.IsMatch(name, regex,
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    }

    private async Task LoadPreviewAsync(EntryItem item)
    {
        if (_archive is null)
        {
            return;
        }

        try
        {
            var entry = await Task.Run(() => _archive.LoadEntry(item.Id));
            item.UpdateFrom(entry);

            var data = entry.Data;
            PreviewText = (entry.DataFlags & NpkEntryDataFlags.Text) != 0
                ? Encoding.UTF8.GetString(data, 0, Math.Min(data.Length, 65536))
                : "[binary data - use the Hex tab or export to a viewer]";
            PreviewHex = BuildHexDump(data, 4096);
            PreviewInfo =
                $"Name:          {entry.Filename}\n" +
                $"Extension:     {entry.Extension}\n" +
                $"Category:      {Detection.GetFileCategory(entry.Extension)}\n" +
                $"Signature:     0x{entry.FileSignature:X}\n" +
                $"Offset:        0x{entry.FileOffset:X8}\n" +
                $"Length:        {NpkUtil.FormatBytes(entry.FileLength)}\n" +
                $"Original:      {NpkUtil.FormatBytes(entry.FileOriginalLength)}\n" +
                $"Compression:   {entry.ZipFlag}\n" +
                $"Encryption:    {entry.EncryptFlag}\n" +
                $"Flags:         {entry.DataFlags}\n" +
                $"Unwrap layers: {string.Join(" > ", entry.UnwrapLayers)}\n" +
                $"Decoded view:  {entry.ProcessedBy ?? "none"}\n" +
                $"CRC:           0x{entry.Crc:X8}\n" +
                $"ZCRC:          0x{entry.Zcrc:X8}";

            Bitmap? bitmap = null;
            try
            {
                // Native formats (PNG/JPEG/BMP/WebP…) decode directly.
                using var ms = new MemoryStream(data);
                bitmap = new Bitmap(ms);
            }
            catch
            {
                // Game-compressed textures (PVR/KTX/ASTC/CBK/DDS/PSD) go
                // through the kernel converter, which returns dependency-free
                // PNG bytes.
                try
                {
                    var image = TextureConverter.Convert(data, entry.Extension);
                    using var png = new MemoryStream(image.ToPngBytes());
                    bitmap = new Bitmap(png);
                }
                catch (Exception textureError)
                {
                    Log.Debug($"No image decoder for {entry.Filename}: {textureError.Message}");
                }
            }
            var previous = PreviewImage;
            PreviewImage = bitmap;
            previous?.Dispose();

            Status = $"{entry.Filename} - {NpkUtil.FormatBytes(data.Length)}";
        }
        catch (Exception exc)
        {
            Log.Error($"Failed to load entry {item.Name}: {exc.Message}");
            Status = $"Failed: {exc.Message}";
        }
    }

    private static string BuildHexDump(byte[] data, int maxBytes)
    {
        var sb = new StringBuilder();
        var count = Math.Min(data.Length, maxBytes);
        for (var offset = 0; offset < count; offset += 16)
        {
            sb.Append($"{offset:X8}  ");
            var hex = new StringBuilder(48);
            var ascii = new StringBuilder(16);
            for (var i = 0; i < 16; i++)
            {
                if (offset + i < count)
                {
                    var b = data[offset + i];
                    hex.Append($"{b:X2} ");
                    ascii.Append(b >= 0x20 && b < 0x7F ? (char)b : '.');
                }
                else
                {
                    hex.Append("   ");
                    ascii.Append(' ');
                }
                if (i == 7)
                {
                    hex.Append(' ');
                }
            }
            sb.Append(hex).Append(' ').Append(ascii).Append('\n');
        }
        if (data.Length > maxBytes)
        {
            sb.Append($"... ({NpkUtil.FormatBytes(data.Length - maxBytes)} more)");
        }
        return sb.ToString();
    }

    private async Task Extract(bool all)
    {
        if (_archive is null)
        {
            Status = "Open an archive first.";
            return;
        }

        var folder = OpenFolderRequest is null ? null : await OpenFolderRequest();
        if (string.IsNullOrEmpty(folder))
        {
            return;
        }

        var targets = all ? FilteredEntries.ToArray() : _selectedItems.ToArray();
        if (targets.Length == 0)
        {
            Status = "No entries selected.";
            return;
        }

        var exported = 0;
        var failed = 0;
        foreach (var item in targets)
        {
            try
            {
                var entry = await Task.Run(() => _archive.LoadEntry(item.Id));
                var name = SanitizeRelativePath(entry.GetExportFilename(ExportDecoded));
                var destination = Path.Combine(folder, name);
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                await File.WriteAllBytesAsync(destination, entry.GetExportData(ExportDecoded));
                exported++;
                Status = $"Extracting {exported}/{targets.Length}: {name}";
            }
            catch (Exception exc)
            {
                failed++;
                Log.Error($"Failed to export {item.Name}: {exc.Message}");
            }
        }
        Status = $"Extracted {exported} entries ({failed} failed) -> {folder}";
    }

    private static string SanitizeRelativePath(string name)
    {
        var parts = name.Split('/', '\\');
        var safe = parts.Select(part =>
        {
            var cleaned = string.Concat(part.Select(c =>
                Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
            return cleaned is "" or "." or ".." ? "_" : cleaned;
        });
        return Path.Combine(safe.ToArray());
    }

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }
        field = value;
        OnPropertyChanged(name);
        return true;
    }

    private void OnPropertyChanged(string? name) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
