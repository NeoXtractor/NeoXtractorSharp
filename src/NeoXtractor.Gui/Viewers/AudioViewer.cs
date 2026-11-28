using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using LibVLCSharp.Shared;
using NeoXtractor.Core.Archives;
using NeoXtractor.Core.Audio;
using NeoXtractor.Core.Audio.Wwise;

namespace NeoXtractor.Gui.Viewers;

/// <summary>Audio playback through the cross-platform LibVLC backend.</summary>
public sealed class AudioViewer : ViewerBase
{
    private readonly TextBlock _info = new() { Text = "No audio loaded." };
    private readonly Button _play = new() { Content = "Play", IsEnabled = false };
    private readonly Button _stop = new() { Content = "Stop", IsEnabled = false };
    private readonly TextBlock _time = new() { Text = "0:00 / 0:00" };
    private readonly Slider _slider = new() { Minimum = 0, Maximum = 1, IsEnabled = false };
    private readonly Button _export = new() { Content = "Export audio...", IsEnabled = false };
    private readonly TextBlock _status = new();
    private readonly DispatcherTimer _timer;
    private string? _temporaryAudio;
    private string _exportName = "audio.wav";
    private double _duration;
    private MediaPlayer? _player;
    private Media? _media;
    private bool _suppressSlider;
    private long _generation;

    public AudioViewer()
    {
        _play.Click += (_, _) => TogglePlay();
        _stop.Click += (_, _) => Stop();
        _export.Click += async (_, _) => await ExportAsync();
        _slider.ValueChanged += (_, _) =>
        {
            if (!_suppressSlider && _player is not null && _player.IsSeekable)
                _player.Time = (long)(_slider.Value * 1000);
        };
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        _timer.Tick += (_, _) => Tick();
        var playback = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        playback.Children.Add(_play);
        playback.Children.Add(_stop);
        var layout = new StackPanel { Spacing = 8, Margin = new Thickness(8) };
        layout.Children.Add(_info);
        layout.Children.Add(playback);
        layout.Children.Add(_slider);
        layout.Children.Add(_time);
        layout.Children.Add(_export);
        layout.Children.Add(_status);
        Content = layout;
    }

    public override string ViewerName => "Audio Viewer";
    public override IReadOnlySet<string> AcceptedExtensions { get; } = new HashSet<string> { "wem", "wav", "ogg", "opus" };

    public override void SetFile(ArchiveEntry entry)
    {
        UnloadFile();
        ApplyPrepared(Prepare(entry));
    }

    public override async Task SetFileAsync(ArchiveEntry entry)
    {
        UnloadFile();
        var generation = _generation;
        var prepared = await Task.Run(() => Prepare(entry));
        if (generation != _generation)
        {
            TryDeleteFile(prepared.Path);
            return;
        }

        ApplyPrepared(prepared);
    }

    private sealed record PreparedAudio(
        string Codec, int Channels, int SampleRate, long DurationSamples,
        string Target, int ConvertedLength, string Path, string ExportName);

    private static PreparedAudio Prepare(ArchiveEntry entry)
    {
        var clip = new AudioClip(entry.Data, entry.Extension.ToLowerInvariant());
        var info = clip.Extension is "wem" or "wav"
            ? Wem.Probe(clip.Data)
            : new Wem.WemInfo(clip.Extension == "ogg" ? "vorbis" : clip.Extension, 0, 0, 0, false);
        if (info.IsBank) throw new NotSupportedException("Select a track in the Audio Bank Viewer.");
        var target = clip.Extension == "wem"
            ? AudioClip.PlayableWemFormat(info.Codec)
            : clip.Extension;
        var converted = clip.ConvertTo(target).Data;

        var stem = Path.GetFileNameWithoutExtension(entry.Basename);
        var path = Path.Combine(Path.GetTempPath(), $"neox_{Guid.NewGuid():N}.{target}");
        try { File.WriteAllBytes(path, converted); }
        catch (Exception exception)
        {
            TryDeleteFile(path);
            throw new NotSupportedException($"Failed to prepare audio: {exception.Message}", exception);
        }

        return new PreparedAudio(info.Codec, info.Channels, info.SampleRate, info.DurationSamples,
            target, converted.Length, path, $"{stem}.{target}");
    }

    private void ApplyPrepared(PreparedAudio prepared)
    {
        _temporaryAudio = prepared.Path;
        _exportName = prepared.ExportName;
        _info.Text = prepared.SampleRate > 0
            ? FormattableString.Invariant(
                $"Codec: {prepared.Codec.ToUpperInvariant()} | {prepared.Channels} ch | {prepared.SampleRate} Hz | {prepared.DurationSamples / (double)prepared.SampleRate:F2} s")
            : $"Codec: {prepared.Codec.ToUpperInvariant()}";

        var sampleRate = prepared.Target == "opus" ? 48000 : prepared.SampleRate;
        _duration = prepared.DurationSamples > 0 && sampleRate > 0
            ? prepared.DurationSamples / (double)sampleRate
            : 0;
        _slider.Maximum = Math.Max(0.001, _duration);
        _time.Text = $"{FormatTime(0)} / {FormatTime(_duration)}";
        _status.Text = $"Prepared {prepared.Target.ToUpperInvariant()} ({prepared.ConvertedLength:N0} bytes).";
        _play.IsEnabled = true;
        _stop.IsEnabled = true;
        _slider.IsEnabled = true;
        _export.IsEnabled = true;
    }

    public override void UnloadFile()
    {
        _generation++;
        Stop();
        if (_player is not null)
        {
            _player.Media = null;
            _player.Dispose();
            _player = null;
        }
        _media?.Dispose();
        _media = null;
        DeleteTemporaryFile();
        _info.Text = "No audio loaded.";
        _status.Text = string.Empty;
        _time.Text = "0:00 / 0:00";
        _play.IsEnabled = false;
        _stop.IsEnabled = false;
        _slider.IsEnabled = false;
        _export.IsEnabled = false;
    }

    private bool EnsurePlayer()
    {
        if (_player is not null) return true;
        if (_temporaryAudio is null) throw new InvalidOperationException("No audio loaded.");
        var vlc = LibVlcProvider.Instance;
        if (vlc is null)
        {
            _status.Text = "LibVLC is not available on this platform. "
                + "Install the VLC runtime to play audio.";
            return false;
        }

        var player = new MediaPlayer(vlc);
        try
        {
            var media = new Media(vlc, _temporaryAudio, FromType.FromPath);
            _media = media;
            player.Media = media;
            var generation = _generation;
            player.EndReached += (_, _) => Dispatcher.UIThread.Post(() =>
            {
                if (generation == _generation && ReferenceEquals(_player, player) &&
                    player.State == VLCState.Ended) Stop();
            });
            player.EncounteredError += (_, _) => Dispatcher.UIThread.Post(() =>
            {
                if (generation != _generation || !ReferenceEquals(_player, player)) return;
                _timer.Stop();
                _play.Content = "Play";
                _status.Text = "Playback failed: LibVLC could not decode or play this audio.";
            });
            _player = player;
        }
        catch { player.Dispose(); _media?.Dispose(); _media = null; throw; }

        return true;
    }

    private void TogglePlay()
    {
        if (_temporaryAudio is null) return;
        try
        {
            if (!EnsurePlayer())
            {
                return;
            }
            if (_player!.IsPlaying)
            {
                _player.Pause();
                _play.Content = "Resume";
                _timer.Stop();
                return;
            }
            if (!_player.Play()) { _status.Text = "Playback failed: LibVLC could not start this audio."; return; }
            _play.Content = "Pause";
            _timer.Start();
        }
        catch (Exception exception)
        {
            _timer.Stop();
            _play.Content = "Play";
            _status.Text = $"Playback failed: {exception.Message}";
        }
    }

    private void Tick()
    {
        if (_player is null) return;
        var length = _player.Length;
        if (length > 0) { _duration = length / 1000.0; _slider.Maximum = Math.Max(0.001, _duration); }
        var position = Math.Max(0, _player.Time) / 1000.0;
        _suppressSlider = true;
        _slider.Value = Math.Min(position, _slider.Maximum);
        _suppressSlider = false;
        _time.Text = $"{FormatTime(position)} / {FormatTime(_duration)}";
    }

    private void Stop()
    {
        _timer.Stop();
        try { _player?.Stop(); } catch { /* Output may already be gone. */ }
        _play.Content = "Play";
        _suppressSlider = true;
        _slider.Value = 0;
        _suppressSlider = false;
        _time.Text = $"{FormatTime(0)} / {FormatTime(_duration)}";
    }

    private void DeleteTemporaryFile()
    {
        if (_temporaryAudio is null) return;
        TryDeleteFile(_temporaryAudio);
        _temporaryAudio = null;
    }

    private static void TryDeleteFile(string path)
    {
        try { File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private async Task ExportAsync()
    {
        if (TopLevel.GetTopLevel(this) is not { } top || _temporaryAudio is null) return;
        var sourcePath = _temporaryAudio;
        var file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        { Title = "Export audio", SuggestedFileName = _exportName });
        if (file is null) return;
        try { File.Copy(sourcePath, file.Path.LocalPath, true); _status.Text = $"Exported {Path.GetFileName(file.Path.LocalPath)}"; }
        catch (Exception exception) { _status.Text = $"Export failed: {exception.Message}"; }
    }

    private static string FormatTime(double seconds)
    {
        var total = (int)Math.Max(0, seconds);
        return $"{total / 60}:{total % 60:00}";
    }
}
