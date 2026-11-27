namespace NeoXtractor.Core.Mapping;

/// <summary>Looks up original resource paths using VFS name and collision hashes.</summary>
public interface IVfsPathIndex
{
    /// <summary>Returns the path for a matching key and item hash, or null.</summary>
    string? Lookup(uint key, uint? item);
}
