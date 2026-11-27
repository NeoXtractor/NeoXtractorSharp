using NeoXtractor.Core.Archives;

namespace NeoXtractor.Core.Wpk;

internal sealed class WpkIndexRecord : ArchiveIndexRecord
{
    public uint PkgId { get; set; }
    public uint HdrSize { get; set; }
    public uint PayloadSize { get; set; }
    public string? AltDir { get; set; }

    public static WpkIndexRecord FromSyntheticMedia(ArchiveEntry entry) => new()
    {
        FileSignature = entry.FileSignature,
        FileLength = entry.FileLength,
        FileOriginalLength = entry.FileOriginalLength,
        Filename = entry.Filename,
        IndexHash = entry.IndexHash,
    };
}
