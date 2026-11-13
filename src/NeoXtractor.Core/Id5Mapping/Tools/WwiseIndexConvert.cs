using NeoXtractor.Core.Id5Mapping.Wwise;

namespace NeoXtractor.Core.Id5Mapping.Tools;

/// <summary>
/// Conversion between the binary and JSON forms of the Wwise event hash index
/// (id5mapping/tools/wwise_index_convert.py). The binary form is preferred for
/// shipping; the JSON form is what a human reviews in a diff.
/// </summary>
public static class WwiseIndexConvert
{
    private static ReadOnlySpan<byte> BinMagic => "NXWE\0\0\0\0"u8;

    /// <summary>True when the file starts with the NXWE binary magic.</summary>
    public static bool IsBinary(string path)
    {
        using var stream = File.OpenRead(path);
        var head = new byte[8];
        var read = stream.Read(head, 0, head.Length);
        return read == 8 && head.AsSpan().SequenceEqual(BinMagic);
    }

    /// <summary>Convert in either direction and verify the result round-trips.</summary>
    public static int Convert(string sourcePath, string targetPath)
    {
        sourcePath = Path.GetFullPath(sourcePath);
        targetPath = Path.GetFullPath(targetPath);
        if (string.Equals(sourcePath, targetPath, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("Source and target must differ");
        }

        var events = IndexBuilder.LoadIndexEvents(sourcePath);
        var binary = IsBinary(sourcePath);

        if (binary)
        {
            var index = new WwiseIndex
            {
                Built = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss'Z'"),
                Events = events,
            };
            if (targetPath.EndsWith(".bin", StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException("Input is already a binary index; use a .json target");
            }
            IndexBuilder.SaveIndex(index, targetPath);
        }
        else
        {
            if (!targetPath.EndsWith(".bin", StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException("Input is JSON; the target must be a .bin file");
            }
            IndexBuilder.SaveBinaryEvents(events, targetPath);
        }

        var written = IndexBuilder.LoadIndexEvents(targetPath);
        if (written.Count != events.Count)
        {
            throw new InvalidDataException(
                $"Round-trip mismatch: wrote {written.Count} events, expected {events.Count}");
        }
        foreach (var (hash, name) in events)
        {
            if (!written.TryGetValue(hash, out var other) || other != name)
            {
                throw new InvalidDataException($"Round-trip mismatch for hash {hash}");
            }
        }

        Console.WriteLine($"events {events.Count}");
        Console.WriteLine($"converted {sourcePath} -> {targetPath}");
        return events.Count;
    }

    /// <summary>Human readable description of an index file.</summary>
    public static string Describe(string path)
    {
        var events = IndexBuilder.LoadIndexEvents(path);
        var binary = IsBinary(path);
        return $"format {IndexBuilder.IndexFormat}\nversion {IndexBuilder.IndexVersion}\n" +
               $"storage {(binary ? "binary" : "json")}\nevents {events.Count}";
    }
}
