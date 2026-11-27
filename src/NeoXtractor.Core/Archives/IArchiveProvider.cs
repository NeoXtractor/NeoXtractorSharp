namespace NeoXtractor.Core.Archives;

/// <summary>Opens archive formats contributed by a game plugin.</summary>
public interface IArchiveProvider
{
    IReadOnlyList<string> FileExtensions { get; }

    /// <summary>Returns null for an unrelated format. A recognized but invalid archive throws.</summary>
    IArchiveReader? TryOpen(string path, ReadOnlySpan<byte> magic);
}
