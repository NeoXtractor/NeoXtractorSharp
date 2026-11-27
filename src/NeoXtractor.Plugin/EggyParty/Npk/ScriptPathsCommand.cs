using System.Text.Json;
using System.Text.Json.Serialization;
using NeoXtractor.Core;
using NeoXtractor.Core.Archives;
using NeoXtractor.Core.Npk;
using NeoXtractor.Core.Plugins;
using NeoXtractor.Core.Python;

namespace NeoXtractor.Plugin.EggyParty.Npk;

/// <summary>Builds a signature map from the original paths in companion bytecode.</summary>
internal sealed class ScriptPathsCommand : IGameCommand
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault,
    };

    public string Name => "eggyparty-script-paths";
    public string Usage => "eggyparty-script-paths <android-script.npk> [-o <config.json>]";

    public int Run(IReadOnlyDictionary<string, string> options)
    {
        if (options.ContainsKey("help"))
        {
            Console.WriteLine(Usage);
            return 0;
        }
        if (options.GetValueOrDefault("file") is not { Length: > 0 } input)
        {
            throw new ArgumentException($"Usage: {Usage}");
        }

        var output = Path.GetFullPath(options.GetValueOrDefault("out") ?? Path.ChangeExtension(input, ".paths.json"));
        if (!string.Equals(Path.GetExtension(output), ".json", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("The output path must end in .json.");
        }

        using var archive = ArchiveFactory.Open(input);
        if (archive is not NpkFile)
        {
            throw new InvalidDataException("Script path recovery requires an NPK archive.");
        }
        var config = new GameConfig { Name = $"EggyParty Scripts ({Path.GetFileNameWithoutExtension(input)})" };
        var paths = config.EntrySignatureNameMap;
        var ambiguous = new HashSet<string>();
        var unreadable = 0;
        for (var i = 0; i < archive.FileCount; i++)
        {
            ArchiveEntry entry;
            try
            {
                entry = archive.DecodeEntry(i);
            }
            catch (Exception exception) when (exception is InvalidDataException or IOException)
            {
                unreadable++;
                continue;
            }

            if ((entry.DataFlags & (ArchiveEntryDataFlags.Encrypted | ArchiveEntryDataFlags.Error)) != 0)
            {
                unreadable++;
                continue;
            }
            var path = GetModulePath(MarshalCodeReader.ReadFilename(entry.GetExportData(decoded: false)));
            if (path is null)
            {
                continue;
            }
            var signature = $"0x{entry.FileSignature:x}";
            if (!paths.TryAdd(signature, path) && !string.Equals(paths[signature], path, StringComparison.Ordinal))
            {
                ambiguous.Add(signature);
            }
        }

        foreach (var signature in ambiguous)
        {
            paths.Remove(signature);
        }
        if (paths.Count == 0)
        {
            throw new InvalidDataException($"No script paths found in '{input}'. Use the corresponding Android script archive.");
        }

        using var stream = File.Create(output);
        JsonSerializer.Serialize(stream, config, JsonOptions);
        Console.WriteLine($"Recovered {paths.Count} paths from {archive.FileCount} entries " +
                          $"({unreadable} unreadable or encrypted, {ambiguous.Count} ambiguous signatures) -> {output}");
        return 0;
    }

    private static string? GetModulePath(string? source)
    {
        if (source is null || !source.EndsWith(".py", StringComparison.Ordinal))
        {
            return null;
        }

        var path = source[..^3].Replace('\\', '/');
        return path.Contains(':') || path.Any(char.IsControl) || path.Split('/').Any(part => part is "" or "." or "..")
            ? null
            : path;
    }
}
