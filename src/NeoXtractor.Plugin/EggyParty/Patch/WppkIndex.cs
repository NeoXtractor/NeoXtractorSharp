using System.Buffers.Binary;
using System.Text;
using NeoXtractor.Core.Infrastructure;

namespace NeoXtractor.Plugin.EggyParty.Patch;

/// <summary>Reads NXFN records and replays their writable index journal.</summary>
internal static class WppkIndex
{
    private const int HeaderSize = 12;
    private const int RecordSize = 40;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    private readonly record struct Row(ulong Signature, uint ShardId, long Offset, uint StoredSize,
        uint DecodedSize, byte Compression, byte Encryption, byte Status, byte NameSize);

    public static List<PatchEntry> Read(string path)
    {
        path = Path.GetFullPath(path);
        var isJournal = Path.GetExtension(path).Equals(".wppki", StringComparison.OrdinalIgnoreCase);
        var indexPath = isJournal ? Path.ChangeExtension(path, ".wppk") : path;
        var journalPath = isJournal ? path : Path.ChangeExtension(path, ".wppki");
        var rows = new Dictionary<ulong, Row>();

        if (!isJournal || File.Exists(indexPath))
        {
            ReadRows(indexPath, hasHeader: true, rows);
        }
        if (File.Exists(journalPath))
        {
            ReadRows(journalPath, hasHeader: false, rows);
        }

        var directory = Path.GetDirectoryName(path)!;
        var entries = new List<PatchEntry>();
        var missingRows = 0;
        var missingShards = 0;
        foreach (var group in rows.Values.GroupBy(row => row.ShardId))
        {
            var shard = Path.Combine(directory, $"{group.Key:x8}");
            if (!File.Exists(shard))
            {
                missingRows += group.Count();
                missingShards++;
                continue;
            }
            using var stream = SharedFile.OpenRead(shard);
            AddShardEntries(stream, shard, group, entries);
        }
        if (missingShards > 0)
        {
            Log.Warning($"WPPK '{Path.GetFileName(path)}' has {missingRows} entries in {missingShards} missing data shards.");
        }
        return entries;
    }

    private static void ReadRows(string path, bool hasHeader, Dictionary<ulong, Row> rows)
    {
        using var stream = SharedFile.OpenRead(path);
        if (hasHeader)
        {
            Span<byte> header = stackalloc byte[HeaderSize];
            stream.ReadExactly(header);
            if (!header[..4].SequenceEqual("NXFN"u8)
                || BinaryPrimitives.ReadUInt32LittleEndian(header[4..]) != 1
                || BinaryPrimitives.ReadUInt32LittleEndian(header[8..]) != 256)
            {
                throw new InvalidDataException($"Unsupported EggyParty WPPK header in '{path}'.");
            }
        }

        var remaining = stream.Length - stream.Position;
        if (remaining % RecordSize != 0)
        {
            throw new InvalidDataException($"Truncated WPPK record in '{path}'.");
        }

        Span<byte> record = stackalloc byte[RecordSize];
        while (remaining > 0)
        {
            stream.ReadExactly(record);
            remaining -= RecordSize;
            var row = new Row(
                BinaryPrimitives.ReadUInt64LittleEndian(record),
                BinaryPrimitives.ReadUInt32BigEndian(record[8..]),
                BinaryPrimitives.ReadUInt32LittleEndian(record[12..]),
                BinaryPrimitives.ReadUInt32LittleEndian(record[16..]),
                BinaryPrimitives.ReadUInt32LittleEndian(record[20..]),
                record[28], record[29], record[30], record[31]);
            if ((row.Status & 1) != 0)
            {
                rows.Remove(row.Signature);
            }
            else
            {
                rows[row.Signature] = row;
            }
        }
    }

    private static void AddShardEntries(FileStream stream, string shard, IEnumerable<Row> rows,
        List<PatchEntry> entries)
    {
        var previousEnd = 0L;
        foreach (var row in rows.OrderBy(row => row.Offset))
        {
            if (row.Offset > stream.Length || row.StoredSize > stream.Length - row.Offset)
            {
                throw new InvalidDataException($"WPPK entry 0x{row.Signature:x16} exceeds shard '{shard}'.");
            }

            // Writable shards can store the UTF-8 path in the gap immediately before the payload.
            var path = row.NameSize != 0 && row.Offset - previousEnd == row.NameSize
                ? ReadPath(stream, previousEnd, row.NameSize)
                : null;
            entries.Add(new PatchEntry(row.Signature, shard, row.Offset, row.StoredSize, row.DecodedSize,
                row.Compression, row.Encryption, path ?? $"0x{row.Signature:x16}"));
            previousEnd = Math.Max(previousEnd, row.Offset + row.StoredSize);
        }
    }

    private static string? ReadPath(FileStream stream, long offset, int size)
    {
        Span<byte> bytes = stackalloc byte[size];
        stream.Position = offset;
        stream.ReadExactly(bytes);
        try
        {
            var path = StrictUtf8.GetString(bytes).Replace('\\', '/');
            if (path.IndexOfAny([':', '*', '?', '"', '<', '>', '|']) >= 0
                || path.Any(char.IsControl)
                || path.Split('/').Any(part => part is "" or "." or ".."))
            {
                return null;
            }
            return path;
        }
        catch (DecoderFallbackException)
        {
            return null;
        }
    }
}
