using NeoXtractor.Core.Archives;
using NeoXtractor.Core.Audio.Wwise;
using NeoXtractor.Core.Infrastructure;
using NeoXtractor.Core.Npk;
using NeoXtractor.Core.Video.NewBasis;

namespace NeoXtractor.Gui.Archives;

internal readonly record struct ArchiveExportItem(int Index, ArchiveEntry? Entry);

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

            var (index, previous) = items[i];
            if (previous is null || (options.NbsOnlyTarget is not null &&
                !previous.Extension.Equals("nbs", StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            var filename = previous.Filename;
            try
            {
                var entry = previous;
                if (previous.DataReleased)
                {
                    entry = reader.DecodeEntry(index);
                    if (!previous.FormatMetadata.ContainsKey("load_error") && !string.IsNullOrEmpty(filename))
                    {
                        entry.Filename = filename;
                    }
                }

                filename = entry.Filename;
                if (entry.FormatMetadata.TryGetValue("load_error", out var error))
                {
                    failures.Add($"{filename}: {error}");
                    continue;
                }

                WriteEntry(destination, index, entry, options, cancellationToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                Log.Warning($"Export failed for {filename}: {exception.Message}");
                failures.Add($"{filename}: {exception.Message}");
            }
        }

        progress.Report(items.Count);
        return failures;
    }

    private static void WriteEntry(
        string root, int index, ArchiveEntry entry, ArchiveExportOptions options, CancellationToken cancellationToken)
    {
        var relative = ExportRelativePath(entry.GetExportFilename(options.Decoded), index);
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
                WriteFile(Path.ChangeExtension(output, options.AudioTarget), EncodeWem(entry.Data, options.AudioTarget));
                return;
            }

            if (options.AudioTarget != "origin" && extension == "bnk")
            {
                var bank = new BnkContainer.Bnk(entry.Data);
                var folder = Path.Combine(Path.GetDirectoryName(output) ?? root, Path.GetFileNameWithoutExtension(output));
                Directory.CreateDirectory(folder);
                foreach (var (id, data) in bank.Files)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    File.WriteAllBytes(Path.Combine(folder, $"{id}.{options.AudioTarget}"), EncodeWem(data, options.AudioTarget));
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

    private static byte[] EncodeWem(byte[] data, string target) =>
        target == "ogg" ? ExportFormats.WwiseOgg(data) : Wem.Convert(data, target);

    private static void WriteFile(string path, byte[] bytes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, bytes);
    }

    private static string ExportRelativePath(string filename, int rowIndex)
    {
        var parts = filename
            .Replace('\\', '/')
            .Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Where(part => part is not "." and not "..")
            .ToArray();
        if (parts.Length == 0)
        {
            return $"unknown_file_{rowIndex}";
        }
        foreach (var invalid in Path.GetInvalidFileNameChars())
        {
            parts[^1] = parts[^1].Replace(invalid, '_');
        }
        return Path.Combine(parts);
    }
}
