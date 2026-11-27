using System.Text;
using NeoXtractor.Plugin.IdentityV.Id5Mapping;
using NeoXtractor.Core.VFSHashTable;
using NeoXtractor.Core.Mapping;
using NeoXtractor.Core.Wpk;

namespace NeoXtractor.Plugin.IdentityV;

/// <summary>IDX path-restoration tables for Identity V (.thy/.thh + path_index.bin).</summary>
public sealed class IdentityVPathMapping : IGameMappingSupport
{
    public int RestorePaths(IdxWpkFile archive, IReadOnlyList<string>? thyPaths = null, string? pathIndexPath = null) =>
        PathRestorer.RestoreArchivePaths(archive, thyPaths, pathIndexPath);

    public IReadOnlyList<string> FindNameTables(string idxPath, bool requireItemTable) =>
        IdentityVHashTablePaths.FindForArchive(idxPath, requireCompanion: requireItemTable);

    public IReadOnlyDictionary<uint, string> ReadNameTableKeys(string path) => VfsHashTable.ReadKeys(path);

    public uint HashPath(string path) => HashVfsPath(path);

    internal static uint HashVfsPath(string path) =>
        PathHashIndex.Xxh32(Encoding.UTF8.GetBytes(path), PathHashIndex.SeedKey);

    public string? GuessThyPath(string idxPath) => IdentityVHashTablePaths.FindForArchive(idxPath, requireCompanion: false).FirstOrDefault();

    public string? BundledPathIndexPath() => PathRestorer.BundledPathIndexPath();

    public IWwiseMapping CreateWwiseMapping() => new IdentityVWwiseMapping();
}
