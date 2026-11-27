using NeoXtractor.Core.Archives;

namespace NeoXtractor.Plugin.EggyParty.Patch;

internal sealed class PatchArchiveProvider : IArchiveProvider
{
    public IReadOnlyList<string> FileExtensions { get; } = Array.AsReadOnly<string>(
        [".ppk", ".ppkn", ".wppk", ".wppki"]);

    public IArchiveReader? TryOpen(string path, ReadOnlySpan<byte> magic)
    {
        var extension = Path.GetExtension(path);
        if (magic.SequenceEqual("NXPP"u8))
        {
            return new PatchArchive(path, "PPK", PpkIndex.Read(path));
        }
        if (extension.Equals(".wppk", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".wppki", StringComparison.OrdinalIgnoreCase))
        {
            return new PatchArchive(path, "WPPK", WppkIndex.Read(path));
        }
        return null;
    }
}
