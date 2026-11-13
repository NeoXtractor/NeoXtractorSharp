using NeoXtractor.Core.Id5Mapping.Tools;

namespace NeoXtractor.Cli;

/// <summary>CLI entry point for building and converting the NXTR path index.</summary>
internal static class PathIndexCommand
{
    public static int Run(Dictionary<string, string> options)
    {
        var mode = options.GetValueOrDefault("file")?.ToLowerInvariant();
        if (string.IsNullOrEmpty(mode))
        {
            throw new ArgumentException("pathindex requires a mode: build, tojson or fromjson");
        }

        var input = options.GetValueOrDefault("arg1");
        switch (mode)
        {
            case "build":
            {
                if (string.IsNullOrWhiteSpace(input))
                {
                    throw new ArgumentException("pathindex build requires an input directory or JSON map");
                }
                if (!Directory.Exists(input) && !File.Exists(input))
                {
                    throw new ArgumentException($"input not found: {input}");
                }
                var output = OutputPath(options, input, ".bin");
                var size = PathIndexBuilder.Build(input, output);
                Console.WriteLine($"output {output} {size} bytes");
                return 0;
            }
            case "tojson":
            {
                var bin = RequireInput(input, "pathindex tojson");
                var output = OutputPath(options, bin, ".json");
                PathIndexJson.BinToJson(bin, output);
                return 0;
            }
            case "fromjson":
            {
                var json = RequireInput(input, "pathindex fromjson");
                var output = OutputPath(options, json, ".bin");
                PathIndexJson.JsonToBin(json, output);
                return 0;
            }
            default:
                throw new ArgumentException($"unknown pathindex mode: {mode}");
        }
    }

    private static string RequireInput(string? input, string usage)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            throw new ArgumentException($"{usage} requires an input file");
        }
        if (!File.Exists(input))
        {
            throw new ArgumentException($"input not found: {input}");
        }
        return input;
    }

    private static string OutputPath(Dictionary<string, string> options, string input, string extension)
    {
        if (options.TryGetValue("out", out var outPath) && !string.IsNullOrWhiteSpace(outPath))
        {
            return outPath;
        }
        return Path.ChangeExtension(input, extension);
    }
}
