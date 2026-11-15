using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using NeoXtractor.Core.Audio.Wwise;
using NeoXtractor.Core.Infrastructure;
using NeoXtractor.Core.Npk;
using NeoXtractor.Core.Wpk;

namespace NeoXtractor.Core.Id5Mapping.Wwise;

/// <summary>
/// Turn banks stored inside a package into playable media entries
/// (id5mapping/wwise/bnk_media.py).
///
/// The package stores event banks (.bnk) whose embedded media are not directly
/// playable entries. This module expands every bank media into a synthetic
/// ".wem" entry, then labels those entries with the event names mounted in the
/// <see cref="WwiseEventIndex"/>.
/// </summary>
public static class BnkMedia
{
    private const string WwiseSidKey = "wwise_sid";

    private sealed class ArchiveState
    {
        public Dictionary<StreamKey, int>? StreamIndex;
    }

    private readonly record struct StreamKey(uint Total, ulong Lo, ulong Hi);

    private readonly record struct Digest(ulong Lo, ulong Hi);

    private static readonly ConditionalWeakTable<IdxWpkFile, ArchiveState> States = [];

    /// <summary>Wwise media shortID of a bank-media entry, if it was expanded from a bank.</summary>
    public static uint? GetWwiseSid(NpkEntry entry) =>
        entry.FormatMetadata.TryGetValue(WwiseSidKey, out var value) && value is not null
            ? Convert.ToUInt32(value)
            : null;

    private static bool HasWwiseSid(NpkEntry entry) => GetWwiseSid(entry) is > 0;

    /// <summary>Wwise media shortID -&gt; package entry data (bank_scan re-export).</summary>
    public static List<(uint ShortId, byte[] Wem)> ExtractWemMedia(byte[] bankData) =>
        BnkContainer.ExtractWemMedia(bankData);

    /// <summary>
    /// Display name for a bank media entry: event name when known, otherwise the
    /// generic Wwise shortID name.
    /// </summary>
    public static string WemDisplayName(uint sid, WwiseEventIndex? wwiseIndex = null)
    {
        var label = wwiseIndex?.LabelForSid(sid);
        return string.IsNullOrEmpty(label) ? $"{sid}.wem" : $"{label}.wem";
    }


    /// <summary>Replace every bank entry by one entry per embedded media.</summary>
    public static int ExpandBanks(IdxWpkFile archive, WwiseEventIndex? wwiseIndex = null, bool dedupeMedia = true)
    {
        var indices = archive.Indices;
        var entries = archive.Entries;
        if (indices.Count == 0)
        {
            return 0;
        }

        var plans = new Dictionary<int, List<(uint Sid, byte[] Payload)>>();
        var seenMedia = new HashSet<(uint Sid, Digest Content)>();
        var usedRows = new HashSet<int>();
        var droppedRows = new HashSet<int>();
        var expandedBanks = 0;
        long droppedBanks = 0;

        var snapshot = indices.ToList();
        for (var oldRow = 0; oldRow < snapshot.Count; oldRow++)
        {
            if (!entries.TryGetValue(oldRow, out var entry))
            {
                continue;
            }
            if (!string.Equals(entry.Extension, "bnk", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            if (entry.Data.Length == 0 && entry.FileLength > 0)
            {
                try
                {
                    entry = archive.LoadEntry(oldRow);
                }
                catch (Exception)
                {
                    droppedBanks++;
                    droppedRows.Add(oldRow);
                    continue;
                }
            }
            List<(uint ShortId, byte[] Wem)> media;
            try
            {
                media = ExtractWemMedia(entry.Data);
            }
            catch (Exception)
            {
                droppedBanks++;
                droppedRows.Add(oldRow);
                continue;
            }
            finally
            {
                // ExtractWemMedia slices out copies, so the bank payload can be
                // released immediately instead of keeping every bank resident
                // until the whole expansion finishes.
                archive.ReleaseEntryData(oldRow);
            }

            var plan = new List<(uint Sid, byte[] Payload)>();
            foreach (var (rawSid, payload) in media)
            {
                if (payload.Length == 0)
                {
                    continue;
                }
                var sid = rawSid;
                if (dedupeMedia)
                {
                    var stream = StreamCopy(archive, payload);
                    if (stream is not null)
                    {
                        sid = stream.Value.Row >= 0 ? (uint)stream.Value.Row : sid;
                    }
                    var digest = ContentDigest(payload);
                    if (!seenMedia.Add((sid, digest)))
                    {
                        continue;
                    }
                    if (stream is not null)
                    {
                        usedRows.Add(stream.Value.Row);
                        plan.Add((sid, stream.Value.Data));
                        expandedBanks++;
                        continue;
                    }
                }
                plan.Add((sid, payload));
                expandedBanks++;
            }
            plans[oldRow] = plan;
        }

        if (expandedBanks == 0 && droppedBanks == 0)
        {
            return 0;
        }

        // Two media sharing one stream inside a bank means one of the two bank
        // entries is only a header describing the shared data. Only the first is
        // kept as a media entry, the others are pure duplicates.
        var claimedDigests = new HashSet<Digest>();
        var newIndices = new List<NpkIndex>(snapshot.Count);
        var newEntries = new Dictionary<int, NpkEntry>(snapshot.Count);
        int added = 0, dedupedStreams = 0, dropped = 0;
        for (var oldRow = 0; oldRow < snapshot.Count; oldRow++)
        {
            if (plans.TryGetValue(oldRow, out var plan))
            {
                foreach (var (sid, payload) in plan)
                {
                    var wem = MakeWemEntry(sid, payload, wwiseIndex);
                    newIndices.Add(wem);
                    newEntries[newIndices.Count - 1] = wem;
                    added++;
                }
                continue;
            }
            if (usedRows.Contains(oldRow) && dedupeMedia)
            {
                dedupedStreams++;
                continue;
            }
            if (droppedRows.Contains(oldRow))
            {
                continue;
            }
            if (!entries.TryGetValue(oldRow, out var entry))
            {
                continue;
            }
            // Payloads of real package entries may have been released after the
            // initial scan; reload the single entry that is examined here.
            var reloaded = entry.DataReleased;
            if (reloaded)
            {
                entry = archive.LoadEntry(oldRow);
            }
            if (IsTruncatedRiff(entry.Data))
            {
                dedupedStreams++;
                if (reloaded)
                {
                    archive.ReleaseEntryData(oldRow);
                }
                continue;
            }
            if (dedupeMedia && !HasWwiseSid(entry)
                && string.Equals(entry.Extension, "wem", StringComparison.OrdinalIgnoreCase))
            {
                // The same audio can be stored twice (external .wem and inline
                // bank media); keep the first entry only.
                var digest = ContentDigest(entry.Data);
                if (!claimedDigests.Add(digest))
                {
                    dropped++;
                    if (reloaded)
                    {
                        archive.ReleaseEntryData(oldRow);
                    }
                    continue;
                }
            }
            newIndices.Add(snapshot[oldRow]);
            newEntries[newIndices.Count - 1] = entry;
            if (reloaded)
            {
                archive.ReleaseEntryData(oldRow);
            }
        }

        archive.Indices.Clear();
        archive.Indices.AddRange(newIndices);
        archive.Entries.Clear();
        foreach (var (row, entry) in newEntries)
        {
            archive.Entries[row] = entry;
        }
        archive.FileCount = newIndices.Count;

        Log.Info($"Wwise: expanded {expandedBanks} bank media, dropped {dropped} duplicate(s), " +
                 $"{newIndices.Count} entries");
        return added;
    }

    private static NpkEntry MakeWemEntry(uint sid, byte[] payload, WwiseEventIndex? wwiseIndex)
    {
        var entry = new NpkEntry
        {
            Filename = WemDisplayName(sid, wwiseIndex),
            Data = payload,
            FileSignature = sid,
            FileLength = (uint)payload.Length,
            FileOriginalLength = (uint)payload.Length,
            DataFlags = NpkEntryDataFlags.None,
            Category = Detection.GetFileCategory("wem"),
            State = NpkEntryState.Cached,
            IsSynthetic = true,
        };
        entry.Extension = "wem";
        entry.FormatMetadata[WwiseSidKey] = sid;
        return entry;
    }

    /// <summary>Find the entry that already stores this media stream inside a bank.</summary>
    private static (int Row, byte[] Data)? StreamCopy(IdxWpkFile archive, byte[] payload)
    {
        var index = StreamMediaIndex(archive);
        var key = StreamKeyOf(payload);
        if (key is null || !index.TryGetValue(key.Value, out var row))
        {
            return null;
        }
        try
        {
            var data = archive.Entries.TryGetValue(row, out var entry) && entry.Data.Length > 0
                ? entry.Data
                : archive.LoadEntry(row).Data;
            return data.Length > 0 ? (row, data) : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static Dictionary<StreamKey, int> StreamMediaIndex(IdxWpkFile archive)
    {
        var state = States.GetOrCreateValue(archive);
        if (state.StreamIndex is not null)
        {
            return state.StreamIndex;
        }
        var index = new Dictionary<StreamKey, int>();
        for (var row = 0; row < archive.Indices.Count; row++)
        {
            if (!archive.Entries.TryGetValue(row, out var entry))
            {
                continue;
            }
            var released = entry.DataReleased;
            var data = entry.Data;
            if (data.Length == 0 && !released)
            {
                continue;
            }
            if (released)
            {
                try
                {
                    data = archive.LoadEntry(row).Data;
                }
                catch (Exception)
                {
                    continue;
                }
            }
            if (data.Length < 76 || !data.AsSpan(0, 4).SequenceEqual("RIFF"u8))
            {
                if (released)
                {
                    archive.ReleaseEntryData(row);
                }
                continue;
            }
            if (RiffTotal(data) != data.Length)
            {
                if (released)
                {
                    archive.ReleaseEntryData(row);
                }
                continue;
            }
            var key = StreamKeyOf(data);
            if (key is not null)
            {
                index.TryAdd(key.Value, row);
            }
            if (released)
            {
                archive.ReleaseEntryData(row);
            }
        }
        state.StreamIndex = index;
        return index;
    }

    private static StreamKey? StreamKeyOf(byte[] payload)
    {
        if (payload.Length < 76 || !payload.AsSpan(0, 4).SequenceEqual("RIFF"u8))
        {
            return null;
        }
        var total = RiffTotal(payload);
        if (total != payload.Length)
        {
            return null;
        }
        var (lo, hi) = Hash16(payload.AsSpan(12, 64));
        return new StreamKey((uint)total, lo, hi);
    }

    private static int RiffTotal(byte[] payload)
    {
        if (payload.Length < 12 || !payload.AsSpan(0, 4).SequenceEqual("RIFF"u8))
        {
            return 0;
        }
        return 8 + (int)BinaryPrimitives.ReadUInt32LittleEndian(payload.AsSpan(4, 4));
    }

    /// <summary>True when a RIFF header claims more data than the entry holds.</summary>
    private static bool IsTruncatedRiff(byte[] payload)
    {
        if (payload.Length < 12 || !payload.AsSpan(0, 4).SequenceEqual("RIFF"u8))
        {
            return false;
        }
        var declared = RiffTotal(payload);
        return declared > 0 && declared > payload.Length;
    }


    /// <summary>Rename expanded media entries to their event name.</summary>
    public static int ApplyBankLabels(IdxWpkFile archive, WwiseEventIndex? wwiseIndex)
    {
        if (wwiseIndex is null)
        {
            return 0;
        }
        var entries = archive.Entries;
        if (entries.Count == 0)
        {
            return 0;
        }

        var rows = entries.Keys.ToList();
        rows.Sort();
        var usedNames = new HashSet<string>(StringComparer.Ordinal);
        var renamed = 0;
        foreach (var row in rows)
        {
            var entry = entries[row];
            if (!string.Equals(entry.Extension, "wem", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            var sid = GetWwiseSid(entry);
            string? label = null;
            if (sid is not null)
            {
                label = wwiseIndex.LabelForSid(sid.Value);
            }
            else if (!string.IsNullOrEmpty(entry.RawHashHex))
            {
                label = wwiseIndex.LabelForMd5(entry.RawHashHex);
            }
            var name = !string.IsNullOrEmpty(label) ? $"{label}.wem" : entry.Filename;
            if (string.IsNullOrEmpty(name))
            {
                continue;
            }

            var stem = Path.GetFileNameWithoutExtension(name);
            var extension = Path.GetExtension(name);
            var candidate = name;
            var counter = 2;
            while (usedNames.Contains(candidate.ToLowerInvariant()))
            {
                candidate = $"{stem}_{counter:00}{extension}";
                counter++;
            }
            usedNames.Add(candidate.ToLowerInvariant());
            if (!string.Equals(candidate, entry.Filename, StringComparison.Ordinal))
            {
                entry.Filename = candidate;
                renamed++;
            }
        }
        return renamed;
    }

    /// <summary>Mount the banks stored in the package into a fresh event index.</summary>
    public static int MountArchiveBanks(IdxWpkFile archive, WwiseEventIndex wwiseIndex)
    {
        var started = Stopwatch.StartNew();
        var mounted = wwiseIndex.MountBanks(EnumerateBankData(archive));
        Log.Info($"Wwise: scanned package banks for {Path.GetFileName(archive.IdxPath ?? "archive")} in {started.Elapsed.TotalMilliseconds:F1} ms");
        return mounted;
    }

    private static IEnumerable<byte[]> EnumerateBankData(IdxWpkFile archive)
    {
        int? previous = null;
        for (var row = 0; row < archive.Indices.Count; row++)
        {
            if (!archive.Entries.TryGetValue(row, out var entry))
            {
                continue;
            }
            if (!string.Equals(entry.Extension, "bnk", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            // Entry payloads are released after the initial scan, so each bank is
            // loaded on demand. The previous one is freed before the next is
            // handed out, keeping a single payload resident while the index is
            // built.
            if (entry.Data.Length == 0)
            {
                if (entry.FileLength == 0)
                {
                    continue;
                }
                try
                {
                    entry = archive.LoadEntry(row);
                }
                catch (Exception)
                {
                    continue;
                }
            }

            if (previous is { } prevRow)
            {
                archive.ReleaseEntryData(prevRow);
            }
            previous = row;
            yield return entry.Data;
        }

        if (previous is { } lastRow)
        {
            archive.ReleaseEntryData(lastRow);
        }
    }


    private static Digest ContentDigest(byte[] payload)
    {
        // Only used for equality inside one package; a truncated SHA-256 keeps
        // the same grouping as the Python tool's blake2b digest.
        var (lo, hi) = Hash16(payload);
        return new Digest(lo, hi);
    }

    private static (ulong Lo, ulong Hi) Hash16(ReadOnlySpan<byte> data)
    {
        Span<byte> hash = stackalloc byte[32];
        SHA256.HashData(data, hash);
        return (BinaryPrimitives.ReadUInt64LittleEndian(hash),
            BinaryPrimitives.ReadUInt64LittleEndian(hash[8..]));
    }
}
