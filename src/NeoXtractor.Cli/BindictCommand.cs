using System.Text.Json;
using NeoXtractor.Core.Bindict;
using NeoXtractor.Core.Infrastructure;

namespace NeoXtractor.Cli;

/// <summary>CLI entry point for binary dictionary (.pyc) parsing.</summary>
internal static class BindictCommand
{
    public static int Run(Dictionary<string, string> options)
    {
        if (!options.TryGetValue("file", out var file) || string.IsNullOrWhiteSpace(file) || !File.Exists(file))
        {
            throw new ArgumentException("A valid bindict/.pyc file path is required.");
        }

        var data = File.ReadAllBytes(file);
        var parser = new BindictParser();
        object? result = parser.IsBindictPyc(data)
            ? parser.ExtractFromPyc(data)
            : parser.Parse(data);

        var compact = options.ContainsKey("json");
        var text = BindictParser.ToCanonicalJson(result, pretty: !compact);

        if (options.TryGetValue("out", out var outPath) && !string.IsNullOrWhiteSpace(outPath))
        {
            File.WriteAllText(outPath, text);
            Console.WriteLine($"{data.Length} bytes -> {outPath}");
            return 0;
        }

        Console.WriteLine(text);
        return 0;
    }

    public static void RunVectors(string testsDirectory, Action<string, string, string> check)
    {
        var path = Path.Combine(testsDirectory, "bindict_vectors.json");
        if (!File.Exists(path))
        {
            return;
        }

        using var document = JsonDocument.Parse(File.ReadAllText(path));
        if (document.RootElement.ValueKind != JsonValueKind.Array)
        {
            Log.Debug("bindict: bindict_vectors.json is not an array; skipping");
            return;
        }

        foreach (var item in document.RootElement.EnumerateArray())
        {
            var name = item.TryGetProperty("name", out var nameElement) ? nameElement.GetString() ?? "?" : "?";
            var expected = ReadExpected(item);
            var pyc = item.TryGetProperty("pyc", out var pycElement) && pycElement.ValueKind == JsonValueKind.True;
            var input = Convert.FromHexString(item.GetProperty("input").GetString() ?? string.Empty);

            string actual;
            try
            {
                // A fresh parser per vector: the parser keeps string-pool state.
                var parser = new BindictParser();
                if (pyc)
                {
                    var result = parser.ExtractFromPyc(input);
                    actual = result is null ? "null" : BindictParser.ToCanonicalJson(result);
                }
                else
                {
                    actual = BindictParser.ToCanonicalJson(parser.Parse(input));
                }
            }
            catch (Exception exc)
            {
                actual = $"EXCEPTION: {exc.Message}";
                Log.Debug($"bindict: vector '{name}' threw: {exc}");
            }

            check($"bindict.parse({name})", expected, actual);
        }
    }

    private static string ReadExpected(JsonElement item)
    {
        if (!item.TryGetProperty("expected", out var expected))
        {
            Log.Debug("bindict: vector without an 'expected' member");
            return string.Empty;
        }

        return expected.ValueKind switch
        {
            JsonValueKind.Null => "null",
            JsonValueKind.String => expected.GetString() ?? string.Empty,
            _ => expected.GetRawText(),
        };
    }
}
