using NeoXtractor.Core.Archives;
using NeoXtractor.Core.Npk;
using NeoXtractor.Core.Wpk;

namespace NeoXtractor.Cli;

internal static class ArchiveCommands
{
    public static int Info(Dictionary<string, string> options)
    {
        using var archive = Open(options);
        Console.WriteLine($"File:        {archive.FilePath}");
        Console.WriteLine($"Type:        {archive.ArchiveType}");
        Console.WriteLine($"Entries:     {archive.FileCount}");
        if (archive is NpkFile npk)
        {
            Console.WriteLine($"Var1:        {npk.Var1}");
            Console.WriteLine($"EncryptMode: {npk.EncryptMode}");
            Console.WriteLine($"HashMode:    {npk.HashMode}");
            Console.WriteLine($"IndexOffset: 0x{npk.IndexOffset:X}");
            Console.WriteLine($"InfoSize:    {npk.InfoSize}");
        }
        else if (archive is IdxWpkFile wpk)
        {
            Console.WriteLine($"Mode:        {wpk.Mode}");
            Console.WriteLine($"BaseDir:     {wpk.BaseDir}");
            Console.WriteLine($"Counterpart: {wpk.CounterpartIdxPath ?? "none"}");
        }
        return 0;
    }

    public static int List(Dictionary<string, string> options)
    {
        using var npk = Open(options);
        var filter = options.GetValueOrDefault("filter");
        Console.WriteLine($"{"ID",-8}{"Name",-56}{"Offset",-14}{"Length",-12}{"OrigLen",-12}{"Compression",-12}Encryption");
        for (var i = 0; i < npk.FileCount; i++)
        {
            var index = npk.GetEntryInfo(i);
            if (!Matches(index.Filename, filter))
            {
                continue;
            }
            Console.WriteLine(
                $"{i,-8}{Trim(index.Filename, 54),-56}{"0x" + index.Offset.ToString("X8"),-14}" +
                $"{index.StoredLength,-12}{index.OriginalLength,-12}{index.Compression,-12}{index.Encryption}");
        }
        return 0;
    }

    private static string Trim(string value, int max) =>
        value.Length <= max ? value : value[..(max - 3)] + "...";

    public static int Extract(Dictionary<string, string> options)
    {
        var file = ArchiveCommandOptions.RequireFile(options);
        var readOptions = ArchiveCommandOptions.BuildReadOptions(options);
        var decoded = !options.ContainsKey("raw");
        var filter = options.GetValueOrDefault("filter");
        var outputDir = options.GetValueOrDefault("out")
                        ?? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(file))!,
                            Path.GetFileNameWithoutExtension(file) + "_extracted");
        Directory.CreateDirectory(outputDir);

        using var npk = ArchiveFactory.Open(file, readOptions, new WpkOpenOptions
        {
            MergeCounterpart = options.ContainsKey("merge-counterpart"),
            RestorePaths = options.ContainsKey("restore-paths"),
            GameId = options.GetValueOrDefault("game"),
        });
        var exported = 0;
        var failed = 0;
        var encrypted = 0;

        for (var i = 0; i < npk.FileCount; i++)
        {
            var index = npk.GetEntryInfo(i);
            if (!Matches(index.Filename, filter))
            {
                continue;
            }

            try
            {
                // A one-pass export has no consumers of the decoded-entry cache.
                var entry = npk.DecodeEntry(i);

                var name = SanitizeRelativePath(entry.GetExportFilename(decoded));
                var target = Path.Combine(outputDir, name);
                entry.SaveToFile(target, decoded);
                if (entry.DataFlags.HasFlag(ArchiveEntryDataFlags.Encrypted))
                {
                    encrypted++;
                }
                exported++;
                if (exported % 100 == 0)
                {
                    Console.WriteLine($"[{exported}/{npk.FileCount}] extracted...");
                }
            }
            catch (Exception exc)
            {
                failed++;
                Console.Error.WriteLine($"entry {i} ({index.Filename}): {exc.Message}");
            }
        }

        Console.WriteLine($"Done: {exported} extracted, {failed} failed -> {outputDir}");
        if (encrypted > 0)
        {
            Console.WriteLine($"Encrypted payloads preserved: {encrypted}");
        }
        return failed > 0 ? 1 : 0;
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

    private static IArchiveReader Open(Dictionary<string, string> options)
    {
        return ArchiveFactory.Open(ArchiveCommandOptions.RequireFile(options), ArchiveCommandOptions.BuildReadOptions(options), new WpkOpenOptions
        {
            MergeCounterpart = options.ContainsKey("merge-counterpart"),
            RestorePaths = options.ContainsKey("restore-paths"),
            GameId = options.GetValueOrDefault("game"),
        });
    }

    private static bool Matches(string filename, string? filter)
    {
        if (string.IsNullOrEmpty(filter))
        {
            return true;
        }
        // Simple glob: supports '*' and '?' over the whole filename.
        var pattern = "^" + System.Text.RegularExpressions.Regex.Escape(filter)
            .Replace("\\*", ".*", StringComparison.Ordinal)
            .Replace("\\?", ".", StringComparison.Ordinal) + "$";
        return System.Text.RegularExpressions.Regex.IsMatch(filename, pattern,
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    }
}
