namespace NeoXtractor.Core.Archives;

/// <summary>
/// A reader-issued reference to one entry. Use it while its reader is open
/// and reacquire it if the reader replaces its index.
/// </summary>
public readonly struct ArchiveEntryHandle
{
    private readonly IArchiveReader _reader;
    private readonly Func<int, ArchiveEntryInfo> _readInfo;

    private ArchiveEntryHandle(IArchiveReader reader, Func<int, ArchiveEntryInfo> readInfo, int ordinal)
    {
        _reader = reader;
        _readInfo = readInfo;
        Ordinal = ordinal;
    }

    internal int Ordinal { get; }

    /// <summary>Reads current metadata without decoding the payload.</summary>
    public ArchiveEntryInfo Info => _readInfo(Ordinal);

    public ArchiveEntry? FindCached() => _reader.FindEntryById(Ordinal);

    public ArchiveEntry Decode() => _reader.DecodeEntry(Ordinal);

    public ArchiveEntry Load() => _reader.LoadEntry(Ordinal);

    public void Publish(ArchiveEntry entry) => _reader.PublishEntry(Ordinal, entry);

    /// <summary>Creates handles for readers backed by an ordered index.</summary>
    public static IEnumerable<ArchiveEntryHandle> FromIndex(IArchiveReader reader, Func<int, ArchiveEntryInfo> readInfo)
    {
        var count = reader.FileCount;
        for (var ordinal = 0; ordinal < count; ordinal++)
        {
            yield return new ArchiveEntryHandle(reader, readInfo, ordinal);
        }
    }
}
