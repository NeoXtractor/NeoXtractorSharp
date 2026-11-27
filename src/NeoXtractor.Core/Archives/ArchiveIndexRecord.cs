namespace NeoXtractor.Core.Archives;

internal abstract class ArchiveIndexRecord
{
    public ulong FileSignature { get; set; }
    public long FileOffset { get; set; }
    public uint FileLength { get; set; }
    public uint FileOriginalLength { get; set; }
    public string Filename { get; set; } = string.Empty;
    public string IndexHash { get; set; } = string.Empty;

    protected virtual string Compression => "NONE";
    protected virtual string Encryption => "NONE";

    public ArchiveEntryInfo GetInfo() => new(
        Filename, FileSignature, FileOffset, FileLength, FileOriginalLength, Compression, Encryption, IndexHash);
}
