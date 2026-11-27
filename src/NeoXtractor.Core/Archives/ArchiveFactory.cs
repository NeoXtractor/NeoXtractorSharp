using NeoXtractor.Core.Infrastructure;
using NeoXtractor.Core.Npk;
using NeoXtractor.Core.Wpk;

namespace NeoXtractor.Core.Archives;

/// <summary>
/// Uniform archive interface implemented by both NPK/EXPK and IDX/WPK readers.
/// This is the boundary the GUI and CLI depend on: no format knowledge leaks
/// into the presentation layer.
/// </summary>
public interface IArchiveReader : IDisposable
{
    string FilePath { get; }
    string ArchiveType { get; }
    int FileCount { get; }
    IReadOnlyList<NpkIndex> Indices { get; }
    bool IsEntryLoaded(int index);
    bool HasEntryData(int index);
    void ReleaseEntryData(int index);
    NpkEntry LoadEntry(int index);
    NpkEntry? FindEntryById(int index);

    /// <summary>
    /// Whether entries can be decoded concurrently without changing the results.
    /// </summary>
    /// <remarks>
    /// Formats that chain a single cipher stream across entries report
    /// <c>false</c>; hosts must decode those in index order.
    /// </remarks>
    bool CanDecodeConcurrently { get; }

    /// <summary>
    /// Decodes an entry without publishing it to the entry cache.
    /// </summary>
    /// <remarks>
    /// Implementations must be safe to call from several threads at once. The
    /// caller owns the returned entry until it is handed back through
    /// <see cref="PublishEntry"/>.
    /// </remarks>
    NpkEntry DecodeEntry(int index);

    /// <summary>Publishes an entry produced by <see cref="DecodeEntry"/> into the cache.</summary>
    void PublishEntry(int index, NpkEntry entry);
}

/// <summary>Options that only apply to IDX/WPK archives.</summary>
public sealed record WpkOpenOptions
{
    public bool MergeCounterpart { get; init; }
    public bool RestorePaths { get; init; }

    /// <summary>Game plugin id, so path restoration uses that game's tables.</summary>
    public string? GameId { get; init; }
}

/// <summary>Detects the container magic and opens the matching reader.</summary>
public static class ArchiveFactory
{
    public static IArchiveReader Open(string path, NpkReadOptions? options = null,
        WpkOpenOptions? wpkOptions = null)
    {
        Span<byte> magic = stackalloc byte[4];
        using (var probe = SharedFile.OpenRead(path))
        {
            probe.ReadExactly(magic);
        }

        if (magic.SequenceEqual("NXPK"u8) || magic.SequenceEqual("EXPK"u8))
        {
            return new NpkFile(path, options);
        }

        if (magic.SequenceEqual(WpkConstants.IdxMagic) || magic.SequenceEqual(WpkConstants.WpkMagic))
        {
            var wpk = wpkOptions ?? new WpkOpenOptions();
            return new IdxWpkFile(path, options, wpk.MergeCounterpart, wpk.RestorePaths, wpk.GameId);
        }

        throw new InvalidDataException($"Unsupported archive: {path} (magic {Convert.ToHexString(magic)})");
    }
}
