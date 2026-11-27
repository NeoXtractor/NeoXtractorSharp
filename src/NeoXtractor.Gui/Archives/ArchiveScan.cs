using NeoXtractor.Core.Archives;
using NeoXtractor.Core.Mapping;
using NeoXtractor.Core.Npk;
using NeoXtractor.Core.Wpk;
using NeoXtractor.Gui.Filter;

namespace NeoXtractor.Gui.Archives;

internal static class ArchiveScan
{
    private const long CollectionThresholdBytes = 256L * 1024 * 1024;

    public static HashSet<ArchiveEntry> LoadEntries(
        IArchiveReader reader, CancellationToken cancellationToken, Action<int> reportProgress)
    {
        var matches = new HashSet<ArchiveEntry>(ReferenceEqualityComparer.Instance);
        var indices = new int[reader.FileCount];
        for (var i = 0; i < indices.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            indices[i] = i;
            RememberBipedHead(reader.FindEntryById(i));
        }

        var published = 0;
        long releasedBytes = 0;
        var degree = Math.Clamp(Environment.ProcessorCount - 1, 1, 8);
        ParallelEntryLoader.Load(reader, indices, degree, cancellationToken, retainData: false, index =>
        {
            // Payloads become reclaimable after publication. Keep the existing collection
            // threshold for long scans that release many large arrays.
            var entry = reader.FindEntryById(index);
            RememberBipedHead(entry);
            releasedBytes += entry?.FileOriginalLength ?? 0;
            if (releasedBytes > CollectionThresholdBytes)
            {
                releasedBytes = 0;
                GC.Collect(2, GCCollectionMode.Optimized, blocking: false);
            }

            if ((++published & 127) == 0)
            {
                reportProgress(published);
            }
        });
        return matches;

        void RememberBipedHead(ArchiveEntry? entry)
        {
            if (entry is not null && ArchiveEntryFilter.ContainsBipedHead(entry.Data))
            {
                matches.Add(entry);
            }
        }
    }

    public static IWwiseMapping? LoadWwiseMapping(
        IdxWpkFile archive, string path, bool dedupeMedia, CancellationToken cancellationToken)
    {
        var mapping = PathMapping.Resolve(archive.GameId)?.CreateWwiseMapping();
        if (mapping is null)
        {
            return null;
        }

        mapping.LoadBundledIndex();
        mapping.AutodetectThy(path);
        cancellationToken.ThrowIfCancellationRequested();
        mapping.MountArchiveBanks(archive);
        cancellationToken.ThrowIfCancellationRequested();
        mapping.ExpandBanks(archive, dedupeMedia);
        cancellationToken.ThrowIfCancellationRequested();
        mapping.ApplyBankLabels(archive);
        return mapping;
    }
}
