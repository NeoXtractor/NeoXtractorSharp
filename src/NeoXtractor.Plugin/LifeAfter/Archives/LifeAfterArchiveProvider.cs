using System.Security.Cryptography;
using NeoXtractor.Core.Archives;
using NeoXtractor.Core.Infrastructure;

namespace NeoXtractor.Plugin.LifeAfter.Archives;

internal sealed class LifeAfterArchiveProvider : IArchiveProvider
{
    // The shared archive picker already includes NPK.
    public IReadOnlyList<string> FileExtensions { get; } = Array.AsReadOnly([".gpk", ".fpk"]);

    public IArchiveReader? TryOpen(string path, ReadOnlySpan<byte> magic)
    {
        if (magic.Length < 4)
        {
            return null;
        }

        var stream = SharedFile.OpenRead(path, FileOptions.RandomAccess);
        LifeAfterArchive? archive = null;
        try
        {
            archive = Probe(path, stream);
            return archive;
        }
        finally
        {
            if (archive is null)
            {
                stream.Dispose();
            }
        }
    }

    private static LifeAfterArchive? Probe(string path, FileStream stream)
    {
        Span<byte> diskHeader = stackalloc byte[32];
        Span<byte> header = stackalloc byte[32];
        var length = stream.ReadAtLeast(diskHeader, diskHeader.Length, throwOnEndOfStream: false);
        var cipherLength = length - length % 16;
        if (cipherLength == 0)
        {
            return null;
        }

        using var aes = LifeAfterFormat.CreateCipher();
        aes.DecryptEcb(diskHeader[..cipherLength], header, PaddingMode.None);
        if (header.Slice(8, 4).SequenceEqual("NXPK"u8))
        {
            if (cipherLength < 32)
            {
                throw new InvalidDataException("Truncated LifeAfter NXPK header.");
            }

            var type = Path.GetExtension(path).Equals(".fpk", StringComparison.OrdinalIgnoreCase) ? "FPK" : "NPK";
            var entries = LifeAfterIndex.ReadNxpk(stream, aes, header);
            var script = Path.GetFileName(path).Equals("script.py314.lc.npk", StringComparison.OrdinalIgnoreCase);
            return new LifeAfterArchive(path, stream, $"LifeAfter {type} v3", entries, script);
        }

        var version = LifeAfterFormat.UInt32(header, 8);
        var blockCount = LifeAfterFormat.UInt32(header, 12);
        var signature = LifeAfterFormat.UInt32(header, 4);
        if (signature == (LifeAfterIndex.GpkMagic ^ version ^ blockCount) ||
            (version == 1 && signature == LifeAfterIndex.GpkMagic))
        {
            var entries = LifeAfterIndex.ReadGpk(stream, aes, version, blockCount);
            return new LifeAfterArchive(path, stream, "LifeAfter GPK v2", entries, false);
        }

        return null;
    }
}
