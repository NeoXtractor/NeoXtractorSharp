using NeoXtractor.Core.Mapping;
using NeoXtractor.Core.Wpk;
using NeoXtractor.Plugin.IdentityV.Id5Mapping.Wwise;

namespace NeoXtractor.Plugin.IdentityV;

/// <summary>Wwise tables and bank expansion for Identity V, driven by the GUI through <see cref="IWwiseMapping"/>.</summary>
internal sealed class IdentityVWwiseMapping : IWwiseMapping
{
    private readonly WwiseEventIndex _index = new();

    public string? BundledIndexPath() => IndexBuilder.BundledIndexPath();

    public string IndexFileName => IndexBuilder.IndexFileName;

    public int LoadIndex(string path) => _index.LoadHashIndex(path);

    public int LoadBundledIndex() => _index.LoadBundledIndex();

    public int LoadThyFiles(IReadOnlyList<string> thyPaths) => _index.LoadThyFiles(thyPaths);

    public int LoadThy(string path) => _index.LoadThy(path);

    public void AutodetectThy(string? idxPath) => _index.AutodetectThy(idxPath);

    public IReadOnlyList<string>? ThyPair(string thyPath) => WwiseEventIndex.ThyPairFromThy(thyPath);

    public string? ThyPath => _index.ThyPath;

    public int NameCount => _index.NameByHash.Count;

    public int ShortIdEventCount => _index.ShortIdEvents.Count;

    public int Md5EventCount => _index.Md5Events.Count;

    public int ThyKeyCount => _index.ThyKeyCount;

    public string? LabelForMd5(string md5Hex) => _index.LabelForMd5(md5Hex);

    public int MountArchiveBanks(IdxWpkFile archive) => BnkMedia.MountArchiveBanks(archive, _index);

    public int ExpandBanks(IdxWpkFile archive, bool dedupe) => BnkMedia.ExpandBanks(archive, _index, dedupe);

    public void ApplyBankLabels(IdxWpkFile archive) => BnkMedia.ApplyBankLabels(archive, _index);

    public void InvalidateHashIndex() => _index.InvalidateHashIndex();

    public int BuildAndSaveIndex(string eventsPath, string outPath)
    {
        var built = IndexBuilder.BuildHashIndex(eventsPath);
        built = IndexBuilder.MergeIndex(built, outPath);
        IndexBuilder.SaveIndex(built, outPath);
        return built.Events.Count;
    }
}
