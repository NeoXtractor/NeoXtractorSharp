using System.Buffers.Binary;
using NeoXtractor.Core.Infrastructure;
using NeoXtractor.Plugin.EggyParty.Npk;

namespace NeoXtractor.Plugin.EggyParty.Patch;

/// <summary>Reads NXPP shard references and the encrypted resource table at the start of each shard.</summary>
internal static class PpkIndex
{
    private const int ManifestHeaderSize = 24;
    private const int ManifestRecordSize = 8;
    private const int ManifestFooterSize = 4;
    private const int ShardRecordSize = 24;

    private static readonly uint[][] IndexSchedules =
    [
        CreateSchedule("d5d8c05e4ee6ce2756fc73781979f4df"), // Android
        CreateSchedule("70b2215f04d6373f3a7c3ebe21a7ef76"), // Windows
    ];

    public static List<PatchEntry> Read(string path)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
        var shards = ReadShardNames(path);
        var entries = new List<PatchEntry>();
        var missingShards = 0;
        foreach (var shardName in shards)
        {
            var shard = Path.Combine(directory, shardName);
            if (!File.Exists(shard))
            {
                missingShards++;
                continue;
            }
            using var stream = SharedFile.OpenRead(shard);
            entries.AddRange(ReadShardIndex(stream, shard));
        }

        if (missingShards > 0)
        {
            Log.Warning($"PPK '{Path.GetFileName(path)}' has {missingShards} missing data shards out of {shards.Count}.");
        }

        // The same 32-bit id can be present in more than one shard.
        var duplicateIds = entries.GroupBy(entry => entry.Signature)
            .Where(group => group.Count() > 1).Select(group => group.Key).ToHashSet();
        for (var i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            if (duplicateIds.Contains(entry.Signature))
            {
                entries[i] = entry with { Path = $"{Path.GetFileName(entry.Shard)}/{entry.Path}" };
            }
        }
        return entries;
    }

    private static HashSet<string> ReadShardNames(string path)
    {
        using var stream = SharedFile.OpenRead(path);
        Span<byte> header = stackalloc byte[ManifestHeaderSize];
        stream.ReadExactly(header);

        var count = BinaryPrimitives.ReadUInt32LittleEndian(header[4..]);
        if (stream.Length != ManifestHeaderSize + (long)count * ManifestRecordSize + ManifestFooterSize)
        {
            throw new InvalidDataException($"Invalid NXPP shard table in '{path}'.");
        }
        var indexMode = BinaryPrimitives.ReadUInt32LittleEndian(header[12..]);
        if (indexMode != 3)
        {
            throw new InvalidDataException($"Unsupported NXPP shard index mode {indexMode} in '{path}'.");
        }

        var shards = new HashSet<string>(StringComparer.Ordinal);
        Span<byte> reference = stackalloc byte[ManifestRecordSize];
        for (var i = 0U; i < count; i++)
        {
            stream.ReadExactly(reference);
            // Shard filenames are the four stored id bytes written in hex.
            shards.Add(Convert.ToHexStringLower(reference[..4]));
        }
        return shards;
    }

    private static List<PatchEntry> ReadShardIndex(FileStream stream, string shard)
    {
        Span<byte> countData = stackalloc byte[4];
        stream.ReadExactly(countData);
        var count = BinaryPrimitives.ReadUInt32LittleEndian(countData);
        var indexSize = (long)count * ShardRecordSize;
        var dataStart = stream.Position + indexSize;
        if (dataStart > stream.Length || indexSize > Array.MaxLength)
        {
            throw new InvalidDataException($"Invalid PPK index length in shard '{shard}'.");
        }

        var encrypted = new byte[(int)indexSize];
        stream.ReadExactly(encrypted);
        var index = encrypted.ToArray();
        foreach (var schedule in IndexSchedules)
        {
            for (var offset = 0; offset < encrypted.Length / 16 * 16; offset += 16)
            {
                EggyPartyCipher.DecryptBlock(encrypted.AsSpan(offset, 16), index.AsSpan(offset, 16), schedule);
            }
            if (TryParseShardIndex(index, dataStart, stream.Length, shard) is { } entries)
            {
                return entries;
            }
        }
        throw new InvalidDataException($"No known EggyParty PPK key could decode shard '{shard}'.");
    }

    private static List<PatchEntry>? TryParseShardIndex(ReadOnlySpan<byte> index, long dataStart, long fileSize,
        string shard)
    {
        var entries = new List<PatchEntry>();
        var previousEnd = dataStart;
        for (var i = 0; i < index.Length; i += ShardRecordSize)
        {
            var record = index.Slice(i, ShardRecordSize);
            var signature = BinaryPrimitives.ReadUInt32LittleEndian(record);
            var offset = (long)BinaryPrimitives.ReadUInt32LittleEndian(record[4..]);
            var stored = BinaryPrimitives.ReadUInt32LittleEndian(record[8..]);
            var decoded = BinaryPrimitives.ReadUInt32LittleEndian(record[12..]);

            if (offset < previousEnd || offset > fileSize || stored > fileSize - offset)
            {
                return null;
            }
            previousEnd = offset + stored;
            entries.Add(new PatchEntry(signature, shard, offset, stored, decoded, record[20], record[21],
                $"0x{signature:x8}"));
        }
        return entries;
    }

    private static uint[] CreateSchedule(string key)
    {
        var schedule = new uint[61];
        EggyPartyCipher.ExpandDecryptionKey(Convert.FromHexString(key), schedule);
        return schedule;
    }
}
