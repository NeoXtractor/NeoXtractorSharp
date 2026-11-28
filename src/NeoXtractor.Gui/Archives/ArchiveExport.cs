using NeoXtractor.Core.Archives;
using NeoXtractor.Core.Audio;
using NeoXtractor.Core.Infrastructure;
using NeoXtractor.Core.Video.NewBasis;

namespace NeoXtractor.Gui.Archives;

internal readonly record struct ArchiveExportItem(int Index, string DisplayName, ArchiveEntry? Entry);

internal readonly record struct ArchiveExportOptions(bool Decoded, string AudioTarget, string VideoTarget)
{
    public string? NbsOnlyTarget { get; init; }
}

internal static class ArchiveExport
{
    public static IReadOnlyList<string> Run(
        IArchiveReader reader,
        IReadOnlyList<ArchiveExportItem> items,
        string destination,
        ArchiveExportOptions options,
        IProgress<int> progress,
        CancellationToken cancellationToken)
    {
        var failures = new List<string>();
        for (var i = 0; i < items.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            progress.Report(i);

            var (index, displayName, previous) = items[i];
            var filename = displayName;
            try
            {
                var previousError = previous?.GetLoadError();
                ArchiveEntry entry;
                if (previous is { DataReleased: false } && previousError is null)
                {
                    entry = previous;
                }
                else
                {
                    entry = reader.DecodeEntry(index);
                    if (previousError is null && previous?.Filename is { Length: > 0 } cachedName)
                    {
                        entry.Filename = cachedName;
                    }
                }
                cancellationToken.ThrowIfCancellationRequested();

                if (entry.GetLoadError() is { } error)
                {
                    failures.Add($"{filename}: {error}");
                    continue;
                }
                if (options.NbsOnlyTarget is not null &&
                    !entry.Extension.Equals("nbs", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                WriteEntry(destination, index, entry, options, failures, cancellationToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                Log.Warning($"Export failed for {filename}: {exception.Message}");
                failures.Add($"{filename}: {exception.Message}");
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        progress.Report(items.Count);
        return failures;
    }

    private static void WriteEntry(
        string root, int index, ArchiveEntry entry, ArchiveExportOptions options,
        List<string> failures, CancellationToken cancellationToken)
    {
        var relative = ArchiveExportPath.FromEntryName(entry.GetExportFilename(options.Decoded), $"unknown_file_{index}");
        var output = Path.Combine(root, relative);

        if (options.NbsOnlyTarget is { } kind)
        {
            var video = Nbs.Parse(entry.Data);
            var payload = kind == "mp3" ? video.Audio?.Mp3 : Nbs.ToMkv(video);
            if (payload is not null)
            {
                WriteFile(Path.ChangeExtension(output, kind), payload);
            }

            return;
        }

        if (options.Decoded)
        {
            var extension = entry.Extension.ToLowerInvariant();
            if (options.AudioTarget != "origin" && extension == "wem")
            {
                var clip = new AudioClip(entry.Data, "wem").ConvertTo(options.AudioTarget);
                WriteFile(Path.ChangeExtension(output, clip.Extension), clip.Data);
                return;
            }

            if (options.AudioTarget != "origin" && AudioBank.IsBankExtension(extension))
            {
                var bank = AudioBank.Open(entry.Data);
                var folder = Path.Combine(Path.GetDirectoryName(output) ?? root, Path.GetFileNameWithoutExtension(output));
                for (var trackIndex = 0; trackIndex < bank.Tracks.Count; trackIndex++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var track = bank.Tracks[trackIndex];
                    try
                    {
                        var clip = bank.ReadTrack(trackIndex).ConvertTo(options.AudioTarget);
                        cancellationToken.ThrowIfCancellationRequested();
                        WriteFile(Path.Combine(folder, $"{track.FileStem}.{clip.Extension}"), clip.Data);
                    }
                    catch (Exception exception) when (exception is not OperationCanceledException)
                    {
                        var failure = $"{entry.Filename} ({track.Name}): {exception.Message}";
                        Log.Warning($"Export failed for {failure}");
                        failures.Add(failure);
                    }
                }

                return;
            }

            if (options.VideoTarget != "origin" && extension == "nbs")
            {
                WriteFile(Path.ChangeExtension(output, options.VideoTarget), ExportFormats.NbsVideo(entry.Data, options.VideoTarget));
                return;
            }
        }

        WriteFile(output, entry.GetExportData(options.Decoded));
    }

    private static void WriteFile(string path, byte[] bytes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, bytes);
    }
}
