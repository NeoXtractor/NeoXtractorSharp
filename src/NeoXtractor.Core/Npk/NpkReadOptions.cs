using System.Text.Json.Serialization;

namespace NeoXtractor.Core.Npk;

/// <summary>Options for reading NPK files (class_types.py NPKReadOptions).</summary>
public sealed record NpkReadOptions
{
    public uint? DecryptionKey { get; init; }
    public byte[]? AesKey { get; init; }
    public int? InfoSize { get; init; }

    [JsonIgnore]
    public IReadOnlyDictionary<string, string>? EntryPaths { get; init; }

    internal IReadOnlyDictionary<string, string>? IndexedEntryPaths { get; init; }
}
