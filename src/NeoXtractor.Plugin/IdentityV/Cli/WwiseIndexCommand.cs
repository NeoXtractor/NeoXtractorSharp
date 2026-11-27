using NeoXtractor.Core.Plugins;
using NeoXtractor.Plugin.IdentityV.Id5Mapping;
using NeoXtractor.Plugin.IdentityV.Id5Mapping.Tools;
using NeoXtractor.Core.Audio.Wwise.Mapping;

namespace NeoXtractor.Plugin.IdentityV.Cli;

/// <summary>CLI entry point for Wwise event hash index conversion and inspection.</summary>
public sealed class WwiseIndexCommand : IGameCommand
{
    public string Name => "wwiseindex";

    public string Usage => "wwiseindex --mode convert|info|build <input> [--out <file>]";

    public int Run(IReadOnlyDictionary<string, string> options)
    {
        var mode = options.GetValueOrDefault("file")?.ToLowerInvariant();
        if (string.IsNullOrEmpty(mode))
        {
            throw new ArgumentException("wwiseindex requires a mode: convert, info or build");
        }

        var input = options.GetValueOrDefault("arg1");
        switch (mode)
        {
            case "convert":
            {
                if (string.IsNullOrWhiteSpace(input))
                {
                    throw new ArgumentException("wwiseindex convert requires an input index");
                }
                if (!File.Exists(input))
                {
                    throw new ArgumentException($"input not found: {input}");
                }
                var binary = WwiseIndexConvert.IsBinary(input);
                var output = options.TryGetValue("out", out var outPath) && !string.IsNullOrWhiteSpace(outPath)
                    ? outPath
                    : Path.ChangeExtension(input, binary ? ".json" : ".bin");
                WwiseIndexConvert.Convert(input, output);
                return 0;
            }
            case "info":
            {
                if (string.IsNullOrWhiteSpace(input))
                {
                    throw new ArgumentException("wwiseindex info requires an index file");
                }
                if (!File.Exists(input))
                {
                    throw new ArgumentException($"input not found: {input}");
                }
                Console.WriteLine(WwiseIndexConvert.Describe(input));
                return 0;
            }
            case "build":
            {
                if (string.IsNullOrWhiteSpace(input))
                {
                    throw new ArgumentException("wwiseindex build requires an event list (.py or .json)");
                }
                if (!File.Exists(input))
                {
                    throw new ArgumentException($"input not found: {input}");
                }
                var output = options.TryGetValue("out", out var outPath) && !string.IsNullOrWhiteSpace(outPath)
                    ? outPath
                    : Path.Combine("id5mapping", "wwise", WwiseIndexFile.IndexFileName);
                var index = IdentityVWwiseIndex.Build(input);
                index = WwiseIndexFile.MergeIndex(index, output);
                var size = WwiseIndexFile.SaveIndex(index, output);
                Console.WriteLine($"events={index.Events.Count} size={(size + 1023) / 1024}KB -> {output}");
                return 0;
            }
            default:
                throw new ArgumentException($"unknown wwiseindex mode: {mode}");
        }
    }
}
