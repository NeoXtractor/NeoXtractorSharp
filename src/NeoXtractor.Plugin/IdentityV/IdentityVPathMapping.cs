using System.Text;
using NeoXtractor.Plugin.IdentityV.Id5Mapping;
using NeoXtractor.Plugin.IdentityV.Id5Mapping.Tools;
using NeoXtractor.Core.Mapping;
using NeoXtractor.Core.Wpk;

namespace NeoXtractor.Plugin.IdentityV;

/// <summary>IDX path-restoration tables for Identity V (.thy/.thh + path_index.bin).</summary>
public sealed class IdentityVPathMapping : IGameMappingSupport
{
    public int RestorePaths(IdxWpkFile archive, IReadOnlyList<string>? thyPaths = null, string? pathIndexPath = null) =>
        PathRestorer.RestoreArchivePaths(archive, thyPaths, pathIndexPath);

    public IReadOnlyList<string> ThyCandidates(string idxPath) => PathRestorer.ThyCandidates(idxPath);

    public IReadOnlyDictionary<uint, string> LoadThyKeys(string thyPath) => Thy.LoadThyKeys(thyPath);

    public uint HashPath(string path) =>
        PathHashIndex.Xxh32(Encoding.UTF8.GetBytes(path), PathHashIndex.SeedKey);

    public string? GuessThyPath(string idxPath) => Thy.GuessThyPath(idxPath);

    public string? BundledPathIndexPath() => PathRestorer.BundledPathIndexPath();

    public IWwiseMapping CreateWwiseMapping() => new IdentityVWwiseMapping();
}
