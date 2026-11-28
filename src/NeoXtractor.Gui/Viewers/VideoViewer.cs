using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using LibVLCSharp.Avalonia;
using LibVLCSharp.Shared;
using NeoXtractor.Core.Archives;
using NeoXtractor.Core.Video.NewBasis;

namespace NeoXtractor.Gui.Viewers;

/// <summary>Plays MP4 media and remuxed NewBasis video.</summary>
public sealed class VideoViewer : ViewerBase
{
    private readonly TextBlock _info = new() { Text = "No video loaded." };
    private readonly VideoView _videoView = new() { MinHeight = 240 };
    private readonly Button _play = new() { Content = "Play", IsEnabled = false };
    private readonly Button _stop = new() { Content = "Stop", IsEnabled = false };
    private readonly Slider _slider = new() { Minimum = 0, Maximum = 1, IsEnabled = false };
    private readonly TextBlock _time = new() { Text = "0:00 / 0:00" };
    private readonly Slider _volume = new() { Minimum = 0, Maximum = 100, Value = 100, Width = 90 };
    private readonly Button _export = new() { Content = "Export MKV...", IsEnabled = false };
    private readonly Button _ivf = new() { Content = "Export IVF...", IsEnabled = false };
    private readonly Button _audio = new() { Content = "Export Audio...", IsEnabled = false };
    private readonly TextBlock _status = new();
    private readonly StackPanel _exports = new()
    {
        Orientation = Orientation.Horizontal,
        Spacing = 6,
        IsVisible = false,
    };
    private readonly DispatcherTimer _timer;
    private NbsVideoData? _video;
    private Media? _media;
    private string? _previewPath;
    private double _duration;
    private bool _suppressSlider;
    private bool _playerReady;
    private int _loadGeneration;

    public VideoViewer()
    {
        _export.Click += async (_, _) => await ExportAsync("mkv");
        _ivf.Click += async (_, _) => await ExportAsync("ivf");
        _audio.Click += async (_, _) => await ExportAsync("mp3");
        _play.Click += (_, _) => TogglePlay();
        _stop.Click += (_, _) => Stop();
        _volume.ValueChanged += (_, _) => SetVolume();

        _slider.ValueChanged += (_, _) =>
        {
            if (_suppressSlider || MediaPlayer is null)
            {
                return;
            }
            MediaPlayer.Time = (long)(_slider.Value * 1000);
        };

        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        _timer.Tick += (_, _) => Tick();

        // A horizontal StackPanel measures its children with infinite width, so
        // the slider would collapse; use a grid column that absorbs the space.
        var controls = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*,Auto,Auto"),
            ColumnSpacing = 6,
        };
        Grid.SetColumn(_play, 0);
        Grid.SetColumn(_stop, 1);
        Grid.SetColumn(_slider, 2);
        Grid.SetColumn(_time, 3);
        Grid.SetColumn(_volume, 4);
        _time.VerticalAlignment = VerticalAlignment.Center;
        _volume.VerticalAlignment = VerticalAlignment.Center;
        controls.Children.Add(_play);
        controls.Children.Add(_stop);
        controls.Children.Add(_slider);
        controls.Children.Add(_time);
        controls.Children.Add(_volume);

        _exports.Children.Add(_export);
        _exports.Children.Add(_ivf);
        _exports.Children.Add(_audio);

        var layout = new Grid
        {
            Margin = new Thickness(8),
            RowDefinitions = new RowDefinitions("Auto,*,Auto,Auto,Auto"),
        };
        Grid.SetRow(_info, 0);
        Grid.SetRow(_videoView, 1);
        Grid.SetRow(controls, 2);
        Grid.SetRow(_exports, 3);
        Grid.SetRow(_status, 4);
        controls.Margin = new Thickness(0, 8, 0, 0);
        _exports.Margin = new Thickness(0, 8, 0, 0);
        _status.Margin = new Thickness(0, 8, 0, 0);
        layout.Children.Add(_info);
        layout.Children.Add(_videoView);
        layout.Children.Add(controls);
        layout.Children.Add(_exports);
        layout.Children.Add(_status);
        Content = layout;
    }

    public override string ViewerName => "Video Viewer";

    public override IReadOnlySet<string> AcceptedExtensions { get; } = new HashSet<string> { "nbs", "mp4" };

    private static LibVLC? _sharedLibVlc;
    private MediaPlayer? _mediaPlayer;

    private MediaPlayer? MediaPlayer => _mediaPlayer;

    private bool EnsurePlayer()
    {
        if (_playerReady)
        {
            return true;
        }

        _sharedLibVlc ??= LibVlcProvider.Instance;
        if (_sharedLibVlc is null)
        {
            _status.Text = "LibVLC is not available on this platform. "
                + "Install the VLC runtime to play video.";
            return false;
        }

        var generation = _loadGeneration;
        var player = new MediaPlayer(_sharedLibVlc);
        player.EndReached += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            if (generation == _loadGeneration && ReferenceEquals(_mediaPlayer, player))
            {
                Stop();
            }
        });
        player.EncounteredError += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            if (generation == _loadGeneration && ReferenceEquals(_mediaPlayer, player))
            {
                _timer.Stop();
                _play.Content = "Play";
                _status.Text = "Playback failed: libVLC could not decode this video.";
            }
        });
        _mediaPlayer = player;
        _videoView.MediaPlayer = player;
        _playerReady = true;
        SetVolume();
        return true;
    }

    public override void SetFile(ArchiveEntry entry)
    {
        UnloadFile();
        ApplyPrepared(Prepare(entry));
    }

    public override async Task SetFileAsync(ArchiveEntry entry)
    {
        UnloadFile();
        var generation = _loadGeneration;
        var prepared = await Task.Run(() => Prepare(entry));
        if (generation != _loadGeneration)
        {
            TryDeleteFile(prepared.Path);
            return;
        }

        ApplyPrepared(prepared);
    }

    internal void OpenLocalMp4(string path)
    {
        UnloadFile();
        ApplyPrepared(new PreparedVideo(path, IsTemporary: false));
    }

    private sealed record PreparedVideo(string Path, bool IsTemporary, NbsVideoData? Nbs = null);

    private static PreparedVideo Prepare(ArchiveEntry entry)
    {
        if (string.Equals(entry.Extension, "mp4", StringComparison.OrdinalIgnoreCase))
        {
            return WritePreviewFile(entry.Data, "mp4");
        }

        if (!string.Equals(entry.Extension, "nbs", StringComparison.OrdinalIgnoreCase))
        {
            throw new NotSupportedException($"Unsupported video extension: {entry.Extension}.");
        }

        var video = Nbs.Parse(entry.Data);
        // LibVLC uses Matroska for the NBS video and its optional MP3 track.
        return WritePreviewFile(Nbs.ToMkv(video), "mkv", video);
    }

    private static PreparedVideo WritePreviewFile(byte[] bytes, string extension, NbsVideoData? nbs = null)
    {
        var path = Path.Combine(Path.GetTempPath(), $"neox_video_{Guid.NewGuid():N}.{extension}");
        try
        {
            File.WriteAllBytes(path, bytes);
            return new PreparedVideo(path, IsTemporary: true, nbs);
        }
        catch
        {
            TryDeleteFile(path);
            throw;
        }
    }

    private void ApplyPrepared(PreparedVideo prepared)
    {
        _video = prepared.Nbs;
        _previewPath = prepared.IsTemporary ? prepared.Path : null;
        _exports.IsVisible = _video is not null;
        if (_video is { } video)
        {
            var audioText = video.Audio is not null
                ? string.Format(CultureInfo.InvariantCulture, "MP3 {0} Hz {1} ch {2:F2} s",
                    video.Audio.SampleRate, video.Audio.Channels, video.Audio.Seconds)
                : "none";
            _info.Text = string.Format(CultureInfo.InvariantCulture,
                "VP9 {0}x{1} | {2} fps | {3} frames | {4:F2} s | Audio: {5}",
                video.Width, video.Height, video.Fps, video.FrameCount,
                video.DurationMs / 1000.0, audioText);
            _status.Text = $"Unpacked {video.FrameCount} frames; previewing as Matroska.";
            _duration = video.DurationMs / 1000.0;
            _export.IsEnabled = true;
            _ivf.IsEnabled = true;
            _audio.IsEnabled = video.Audio is not null;
        }
        else
        {
            _info.Text = "MP4";
        }

        try
        {
            if (!EnsurePlayer())
            {
                DeletePreview();
                return;
            }

            _media = new Media(_sharedLibVlc!, prepared.Path, FromType.FromPath);
            _mediaPlayer!.Media = _media;
            _slider.Maximum = Math.Max(0.001, _duration);
            _time.Text = $"0:00 / {FormatTime(_duration)}";
            _play.IsEnabled = true;
            _stop.IsEnabled = true;
        }
        catch
        {
            UnloadFile();
            throw;
        }
    }

    public override void UnloadFile()
    {
        _loadGeneration++;
        Stop();
        ReleasePlayer();
        DeletePreview();
        _video = null;
        _duration = 0;
        _info.Text = "No video loaded.";
        _status.Text = string.Empty;
        _time.Text = "0:00 / 0:00";
        _play.IsEnabled = false;
        _stop.IsEnabled = false;
        _slider.IsEnabled = false;
        _exports.IsVisible = false;
        _export.IsEnabled = false;
        _ivf.IsEnabled = false;
        _audio.IsEnabled = false;
    }

    private void TogglePlay()
    {
        if (_mediaPlayer is null || _media is null)
        {
            return;
        }

        try
        {
            if (_mediaPlayer.IsPlaying)
            {
                _mediaPlayer.Pause();
                _play.Content = "Play";
                _timer.Stop();
                return;
            }
            if (!_mediaPlayer.Play())
            {
                _status.Text = "Playback failed: libVLC could not start this stream.";
                return;
            }
            _play.Content = "Pause";
            _timer.Start();
        }
        catch (Exception exception)
        {
            _status.Text = $"Playback failed: {exception.Message}";
        }
    }

    private void Stop()
    {
        _timer.Stop();
        try
        {
            _mediaPlayer?.Stop();
        }
        catch (Exception exception)
        {
            _status.Text = $"Stop failed: {exception.Message}";
        }
        _play.Content = "Play";
        _suppressSlider = true;
        _slider.Value = 0;
        _suppressSlider = false;
        _time.Text = $"{FormatTime(0)} / {FormatTime(_duration)}";
    }

    /// <summary>Tear the player down so the next file starts from a clean vout.</summary>
    private void ReleasePlayer()
    {
        _videoView.MediaPlayer = null;
        if (_mediaPlayer is { } player)
        {
            player.Media = null;
            player.Dispose();
        }
        _mediaPlayer = null;
        _media?.Dispose();
        _media = null;
        _playerReady = false;
    }

    private void Tick()
    {
        if (_mediaPlayer is null)
        {
            return;
        }

        var length = MediaPlayerLength();
        if (length > 0)
        {
            _duration = length / 1000.0;
        }

        var position = Math.Max(0, _mediaPlayer.Time) / 1000.0;
        _suppressSlider = true;
        _slider.Maximum = Math.Max(0.001, _duration);
        _slider.Value = Math.Min(position, _duration);
        _suppressSlider = false;
        _slider.IsEnabled = _duration > 0 && _mediaPlayer.IsSeekable;
        _time.Text = $"{FormatTime(position)} / {FormatTime(_duration)}";
    }

    private double MediaPlayerLength()
    {
        try
        {
            return _mediaPlayer?.Length ?? 0;
        }
        catch
        {
            return 0;
        }
    }

    private void SetVolume()
    {
        if (_mediaPlayer is null)
        {
            return;
        }
        _mediaPlayer.Volume = (int)Math.Clamp(_volume.Value, 0, 100);
    }

    private void DeletePreview()
    {
        if (_previewPath is null)
        {
            return;
        }
        TryDeleteFile(_previewPath);
        _previewPath = null;
    }

    private static void TryDeleteFile(string path)
    {
        try { File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private async Task ExportAsync(string kind)
    {
        if (_video is null || TopLevel.GetTopLevel(this) is not { } top)
        {
            return;
        }

        var (title, extension, payload) = kind switch
        {
            "ivf" => ("Export IVF", "ivf", Nbs.ToIvf(_video)),
            "mp3" => ("Export Audio", "mp3", _video.Audio?.Mp3),
            _ => ("Export MKV", "mkv", Nbs.ToMkv(_video)),
        };
        if (payload is null)
        {
            return;
        }

        var file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = title,
            SuggestedFileName = $"video.{extension}",
        });
        if (file is null)
        {
            return;
        }
        try
        {
            await File.WriteAllBytesAsync(file.Path.LocalPath, payload);
            _status.Text = $"Exported {Path.GetFileName(file.Path.LocalPath)}";
        }
        catch (Exception exception)
        {
            _status.Text = $"Export failed: {exception.Message}";
        }
    }

    private static string FormatTime(double seconds)
    {
        var total = (int)Math.Max(0, seconds);
        return $"{total / 60}:{total % 60:00}";
    }
}
