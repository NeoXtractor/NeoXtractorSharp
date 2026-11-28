namespace NeoXtractor.Core.Archives;

/// <summary>Read-only metadata for one indexed archive entry.</summary>
/// <param name="Filename">Name currently recorded by the reader, which may be restored or generated.</param>
/// <param name="Signature">Numeric entry identifier used by signature-based lookups.</param>
/// <param name="Offset">Byte offset in the underlying archive or companion package.</param>
/// <param name="StoredLength">Byte length recorded for the stored entry.</param>
/// <param name="OriginalLength">Original byte length reported by the index.</param>
/// <param name="Compression">Display label for the compression mode.</param>
/// <param name="Encryption">Display label for the encryption mode.</param>
/// <param name="IndexHash">Hexadecimal index hash if stored by the container, otherwise empty.</param>
public readonly record struct ArchiveEntryInfo(
    string Filename,
    ulong Signature,
    long Offset,
    long StoredLength,
    long OriginalLength,
    string Compression,
    string Encryption,
    string IndexHash)
{
    /// <summary>Whether the index points to a loose file instead of a package payload.</summary>
    public bool IsLooseFile { get; init; }
}
