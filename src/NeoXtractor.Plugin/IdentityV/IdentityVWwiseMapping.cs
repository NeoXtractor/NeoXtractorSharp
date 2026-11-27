using System.Globalization;
using NeoXtractor.Core.Audio.Wwise.Mapping;
using NeoXtractor.Core.Infrastructure;
using NeoXtractor.Core.Mapping;
using NeoXtractor.Core.VFSHashTable;
using NeoXtractor.Core.Archives;
using NeoXtractor.Plugin.IdentityV.Id5Mapping;

namespace NeoXtractor.Plugin.IdentityV;

/// <summary>Provides Identity V's data sources to the shared Wwise mapper.</summary>
internal sealed class IdentityVWwiseMapping : IWwiseMapping
{
    private readonly WwiseEventIndex _index = new();

    public string? BundledIndexPath() => IdentityVWwiseIndex.BundledIndexPath();

    public string IndexFileName => WwiseIndexFile.IndexFileName;

    public int LoadIndex(string path) => _index.LoadHashIndex(path);

    public int LoadBundledIndex()
    {
        var path = BundledIndexPath();
        if (path is null)
        {
            Log.Warning("Wwise: bundled Identity V event hash index was not found.");
            return 0;
        }
        return LoadIndex(path);
    }

    public int LoadThyFiles(IReadOnlyList<string> thyPaths)
    {
        var merged = new Dictionary<uint, string>();
        string? lastPath = null;
        foreach (var path in thyPaths)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
            {
                continue;
            }

            foreach (var (key, md5) in VfsHashTable.ReadKeys(path))
            {
                merged[key] = md5;
            }
            lastPath = Path.GetFullPath(path);
        }
        return merged.Count > 0 ? SetVfsKeys(merged, lastPath!) : 0;
    }

    public int LoadThy(string path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return 0;
        }

        path = Path.GetFullPath(path);
        return SetVfsKeys(VfsHashTable.ReadKeys(path), path);
    }

    public void AutodetectThy(string? idxPath)
    {
        if (ThyKeyCount == 0)
        {
            LoadThyFiles(IdentityVHashTablePaths.FindForArchive(idxPath, requireCompanion: false));
        }
    }

    public IReadOnlyList<string> ThyPair(string thyPath) => IdentityVHashTablePaths.FindForTable(thyPath);

    public string? ThyPath { get; private set; }

    public int NameCount => _index.NameByHash.Count;

    public int ShortIdEventCount => _index.ShortIdEvents.Count;

    public int Md5EventCount => _index.Md5Events.Count;

    public int ThyKeyCount { get; private set; }

    private int SetVfsKeys(Dictionary<uint, string> keys, string path)
    {
        _index.SetMediaHashResolver(sid =>
            keys.GetValueOrDefault(IdentityVPathMapping.HashVfsPath(sid.ToString(CultureInfo.InvariantCulture) + ".wem")));
        ThyKeyCount = keys.Count;
        ThyPath = path;
        Log.Info($"Wwise VFS table: {keys.Count} keys loaded through {path}");
        return keys.Count;
    }

    public string? LabelForMd5(string md5Hex) => _index.LabelForMd5(md5Hex);

    public int MountArchiveBanks(IArchiveReader archive) => BnkMedia.MountArchiveBanks(archive, _index);

    public int ExpandBanks(IArchiveIndexEditor archive, bool dedupe) => BnkMedia.ExpandBanks(archive, _index, dedupe);

    public void ApplyBankLabels(IArchiveIndexEditor archive) => BnkMedia.ApplyBankLabels(archive, _index);

    public void InvalidateHashIndex() => _index.InvalidateHashIndex();

    public int BuildAndSaveIndex(string eventsPath, string outPath)
    {
        var index = WwiseIndexFile.MergeIndex(IdentityVWwiseIndex.Build(eventsPath), outPath);
        WwiseIndexFile.SaveIndex(index, outPath);
        return index.Events.Count;
    }
}
