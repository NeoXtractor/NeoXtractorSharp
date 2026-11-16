using NeoXtractor.Core.Wpk;

namespace NeoXtractor.Core.Mapping;

/// <summary>
/// Game-specific IDX path/Wwise mapping. Implemented by a
/// <c>NeoXtractor.Plugin.&lt;Game&gt;</c> assembly and registered through
/// <see cref="PathMapping.Register"/>; Core only knows this contract.
/// </summary>
public interface IPathMappingSupport
{
    /// <summary>Restores entry names in <paramref name="archive"/>; returns the number renamed.</summary>
    int RestorePaths(IdxWpkFile archive, IReadOnlyList<string>? thyPaths = null, string? pathIndexPath = null);

    /// <summary>Default .thy tables that sit next to <paramref name="idxPath"/>.</summary>
    IReadOnlyList<string> ThyCandidates(string idxPath);

    /// <summary>Reads the key -> md5 table from a .thy/.thh pair.</summary>
    IReadOnlyDictionary<uint, string> LoadThyKeys(string thyPath);

    /// <summary>Hash used to look up a vfs path in the name tables.</summary>
    uint HashPath(string path);
}

/// <summary>Full game mapping surface used by the GUI.</summary>
public interface IGameMappingSupport : IPathMappingSupport
{
    /// <summary>Name table found next to <paramref name="idxPath"/>, when discoverable.</summary>
    string? GuessThyPath(string idxPath);

    /// <summary>Path index bundled with the application, when the game ships one.</summary>
    string? BundledPathIndexPath();

    /// <summary>Creates the Wwise mapping state for one dialog session.</summary>
    IWwiseMapping CreateWwiseMapping();
}
