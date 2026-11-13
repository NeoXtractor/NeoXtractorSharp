using NeoXtractor.Core.Id5Mapping.Tools;
using NeoXtractor.Core.Id5Mapping.Wwise;

namespace NeoXtractor.Cli;

/// <summary>CLI entry point for Wwise event hash index conversion and inspection.</summary>
internal static class WwiseIndexCommand
{
    public static int Run(Dictionary<string, string> options)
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
                    : Path.Combine("id5mapping", "wwise", IndexBuilder.IndexFileName);
                var index = IndexBuilder.BuildHashIndex(input);
                index = IndexBuilder.MergeIndex(index, output);
                var size = IndexBuilder.SaveIndex(index, output);
                Console.WriteLine($"events={index.Events.Count} size={(size + 1023) / 1024}KB -> {output}");
                return 0;
            }
            default:
                throw new ArgumentException($"unknown wwiseindex mode: {mode}");
        }
    }
}
