using NeoXtractor.Core.Archives;
using NeoXtractor.Core.Formats;
using NeoXtractor.Core.Infrastructure;

namespace NeoXtractor.Core.Npk;

/// <summary>Removes NeoX resource wrappers and detects the decoded payload format.</summary>
public static class NpkPayloadProcessing
{
    public static void Process(ArchiveEntry entry, string entryPath,
        Func<ArchiveEntry, string, NpkPayloadLayer?>? unwrap = null)
    {
        // Continuously strip simple wrappers and unpack nested payloads.
        entry.UnwrapLayers.Clear();
        string? outputFilename = null;
        var seenSignatures = new HashSet<(int, byte[])>(new ByteArrayKeyComparer());
        const int maxLayers = 32;
        for (var layer = 0; layer < maxLayers; layer++)
        {
            var headLen = Math.Min(16, entry.Data.Length);
            var signature = (entry.Data.Length, entry.Data[0..headLen]);
            if (!seenSignatures.Add(signature))
            {
                break;
            }

            var stripped = Decompression.StripNoneWrapper(entry.Data);
            if (!stripped.AsSpan().SequenceEqual(entry.Data))
            {
                entry.Data = stripped;
                entry.UnwrapLayers.Add("NONE");
                continue;
            }

            if (Decompression.CheckLz4Like(entry.Data))
            {
                byte[] unpacked;
                try
                {
                    unpacked = Decompression.UnpackLz4Like(entry.Data);
                }
                catch
                {
                    break;
                }
                if (unpacked.Length > 0 && !unpacked.AsSpan().SequenceEqual(entry.Data))
                {
                    entry.Data = unpacked;
                    entry.UnwrapLayers.Add("LZ4_LIKE");
                    continue;
                }
            }

            if (Decompression.CheckRotor(entry.Data))
            {
                byte[] unpacked;
                try
                {
                    unpacked = Decompression.UnpackRotor(entry.Data);
                }
                catch (Exception exc)
                {
                    // The 2-byte marker can collide with ordinary payloads;
                    // keep the original bytes rather than dropping the entry.
                    Decompression.LogRotorFailure(entry.Filename, exc);
                    break;
                }

                entry.DataFlags |= ArchiveEntryDataFlags.RotorPacked;
                entry.Data = unpacked;
                entry.UnwrapLayers.Add("ROTOR");
                continue;
            }

            if (Decompression.CheckNxs3(entry.Data))
            {
                entry.DataFlags |= ArchiveEntryDataFlags.Nxs3Packed;
                entry.Data = Decompression.UnpackNxs3(entry.Data);
                entry.UnwrapLayers.Add("NXS3");
                continue;
            }

            var gameLayer = unwrap?.Invoke(entry, entryPath);
            if (gameLayer is not null)
            {
                entry.Data = gameLayer.Data;
                outputFilename = gameLayer.OutputFilename ?? outputFilename;
                if (gameLayer.IsEncrypted)
                {
                    entry.DataFlags |= ArchiveEntryDataFlags.Encrypted;
                    ApplyFilename(entry, outputFilename);
                    return;
                }
                entry.UnwrapLayers.Add(gameLayer.Name);
                continue;
            }

            break;
        }

        var binary = Detection.IsBinary(entry.Data);
        if (!binary)
        {
            entry.DataFlags |= ArchiveEntryDataFlags.Text;
        }

        var processed = FormatRegistry.ProcessEntryWithProcessors(entry);
        if (processed && !Detection.IsBinary(entry.Data))
        {
            entry.DataFlags |= ArchiveEntryDataFlags.Text;
        }

        if (outputFilename is null)
        {
            entry.Extension = Detection.GetExt(entry.Data, entry.DataFlags);
        }
        else
        {
            ApplyFilename(entry, outputFilename);
        }
        var category = Detection.GetFileCategory(entry.Extension);

        Log.Debug($"Entry {entry.Filename}: {category}");
    }

    private static void ApplyFilename(ArchiveEntry entry, string? filename)
    {
        if (filename is not null)
        {
            entry.Filename = filename;
            entry.Extension = Path.GetExtension(filename).TrimStart('.');
        }
    }

    private sealed class ByteArrayKeyComparer : IEqualityComparer<(int, byte[])>
    {
        public bool Equals((int, byte[]) x, (int, byte[]) y) =>
            x.Item1 == y.Item1 && x.Item2.AsSpan().SequenceEqual(y.Item2.AsSpan());

        public int GetHashCode((int, byte[]) obj)
        {
            var hash = new HashCode();
            hash.Add(obj.Item1);
            foreach (var b in obj.Item2)
            {
                hash.Add(b);
            }
            return hash.ToHashCode();
        }
    }
}
