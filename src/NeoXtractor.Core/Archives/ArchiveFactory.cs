using NeoXtractor.Core.Infrastructure;
using NeoXtractor.Core.Npk;
using NeoXtractor.Core.Wpk;

namespace NeoXtractor.Core.Archives;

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
