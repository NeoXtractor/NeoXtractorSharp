using System.ComponentModel;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Media;
using NeoXtractor.Core.Archives;
using NeoXtractor.Gui.Theme;

namespace NeoXtractor.Gui.Models;

/// <summary>One archive file row and its preview state.</summary>
public sealed class EntryRow : INotifyPropertyChanged
{
    public static readonly IBrush ErrorBackground = new SolidColorBrush(Color.Parse("#ff0000"));
    public static readonly IBrush PrimaryBackground = new SolidColorBrush(Color.Parse("#008000"));
    public static readonly IBrush SecondaryBackground = new SolidColorBrush(Color.Parse("#808000"));
    public static readonly IBrush ErrorForeground = new SolidColorBrush(Color.Parse("#ff0000"));

    public static readonly Geometry LoadingIcon =
        Geometry.Parse("M8,1 A7,7 0 1 1 7.99,1 Z M8,4 A4,4 0 1 0 8.01,4 Z");
    public static readonly Geometry WarningIcon =
        Geometry.Parse("M8,1 L15,14 L1,14 Z M7.2,5 L8.8,5 L8.8,10 L7.2,10 Z M7.2,11 L8.8,11 L8.8,12.5 L7.2,12.5 Z");
    public static readonly Geometry ErrorIcon =
        Geometry.Parse("M8,1 A7,7 0 1 1 7.99,1 Z M5,5 L11,11 L9.6,12.4 L3.6,6.4 Z");
    public static readonly Geometry FileIcon =
        Geometry.Parse("M3,1 L9,1 L13,5 L13,15 L3,15 Z M9,1 L9,5 L13,5 Z");

    private string _treeName = string.Empty;
    private Thickness _treeIndent;
    private string _displayName = string.Empty;
    private bool _isVisible = true;
    private ArchiveEntryState _state;
    private bool _isLoaded;
    private bool _isError;
    private bool _isEncrypted;

    public int Row { get; init; }
    internal ArchiveEntryHandle Handle { get; init; }

    public string IndexedName { get; set; } = string.Empty;

    public ArchiveEntry? Entry { get; set; }

    public string DisplayName
    {
        get => _displayName;
        set => SetField(ref _displayName, value);
    }

    public string TreeName => _treeName;
    public Thickness TreeIndent => _treeIndent;

    internal void SetTreeDisplay(string name, int depth)
    {
        SetField(ref _treeName, name, nameof(TreeName));
        SetField(ref _treeIndent, new Thickness(depth * 16, 0, 0, 0), nameof(TreeIndent));
    }

    public bool IsVisible
    {
        get => _isVisible;
        set => SetField(ref _isVisible, value);
    }

    public ArchiveEntryState State
    {
        get => _state;
        set
        {
            if (SetField(ref _state, value))
            {
                Raise(nameof(Background));
            }
        }
    }

    public bool IsLoaded
    {
        get => _isLoaded;
        set
        {
            if (SetField(ref _isLoaded, value))
            {
                Raise(nameof(Icon));
                Raise(nameof(IconBrush));
                Raise(nameof(Foreground));
            }
        }
    }

    public bool IsError
    {
        get => _isError;
        set
        {
            if (SetField(ref _isError, value))
            {
                Raise(nameof(Icon));
                Raise(nameof(IconBrush));
                Raise(nameof(Foreground));
            }
        }
    }

    public bool IsEncrypted
    {
        get => _isEncrypted;
        set
        {
            if (SetField(ref _isEncrypted, value))
            {
                Raise(nameof(Icon));
                Raise(nameof(IconBrush));
                Raise(nameof(Foreground));
            }
        }
    }

    public Geometry Icon =>
        !IsLoaded ? LoadingIcon
        : IsError ? ErrorIcon
        : IsEncrypted ? WarningIcon
        : FileIcon;

    public IBrush IconBrush =>
        !IsLoaded ? new SolidColorBrush(Color.Parse("#757575"))
        : IsError ? new SolidColorBrush(Color.Parse("#d32f2f"))
        : IsEncrypted ? new SolidColorBrush(Color.Parse("#f57c00"))
        : new SolidColorBrush(Color.Parse("#1976d2"));

    public IBrush Foreground => IsLoaded && IsError ? ErrorForeground : ThemeTextBrush();

    private static IBrush ThemeTextBrush()
    {
        var hex = ThemeManager.Instance?.GetColor("palette.text") ?? "#212121";
        try
        {
            return new SolidColorBrush(Color.Parse(hex));
        }
        catch (FormatException)
        {
            return Brushes.Black;
        }
    }

    public IBrush Background => !IsLoaded
        ? Brushes.Transparent
        : State switch
        {
            ArchiveEntryState.Unloaded => ErrorBackground,
            ArchiveEntryState.PrimaryLoad => PrimaryBackground,
            ArchiveEntryState.SecondaryLoad => SecondaryBackground,
            _ => BackgroundFromTheme(),
        };

    private static IBrush BackgroundFromTheme()
    {
        var hex = ThemeManager.Instance?.GetColor("palette.background") ?? "#ffffff";
        try
        {
            return new SolidColorBrush(Color.Parse(hex));
        }
        catch (FormatException)
        {
            return Brushes.White;
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }
        field = value;
        Raise(name);
        return true;
    }

    private void Raise(string? name) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
