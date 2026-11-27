using NeoXtractor.Core.Archives;

namespace NeoXtractor.Core.Mapping;

/// <summary>
/// Wwise event/media mapping for one game. The GUI drives it through this
/// contract so it never references a plugin assembly directly.
/// </summary>
/// <remarks>Plugins can use <see cref="Audio.Wwise.Mapping.WwiseEventIndex"/> to resolve events.</remarks>
public interface IWwiseMapping
{
    /// <summary>Index shipped next to the application, when the game bundles one.</summary>
    string? BundledIndexPath();

    /// <summary>Default file name used when saving a rebuilt index.</summary>
    string IndexFileName { get; }

    int LoadIndex(string path);

    int LoadBundledIndex();

    int LoadThyFiles(IReadOnlyList<string> thyPaths);

    int LoadThy(string path);

    void AutodetectThy(string? idxPath);

    /// <summary>Base/hot .thy pair that belongs to <paramref name="thyPath"/> (two entries).</summary>
    IReadOnlyList<string>? ThyPair(string thyPath);

    string? ThyPath { get; }

    int NameCount { get; }

    int ShortIdEventCount { get; }

    int Md5EventCount { get; }

    int ThyKeyCount { get; }

    /// <summary>Event label for an entry md5, when the tables resolved one.</summary>
    string? LabelForMd5(string md5Hex);

    int MountArchiveBanks(IArchiveReader archive);

    int ExpandBanks(IArchiveIndexEditor archive, bool dedupe);

    void ApplyBankLabels(IArchiveIndexEditor archive);

    /// <summary>Rebuilds the hash index from an event list and saves it.</summary>
    int BuildAndSaveIndex(string eventsPath, string outPath);

    /// <summary>Forces the next load to re-read the index file.</summary>
    void InvalidateHashIndex();
}
