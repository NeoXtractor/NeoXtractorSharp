using System.Text.Json.Serialization;

namespace NeoXtractor.Core.Npk;

/// <summary>Logical paths whose signatures are calculated by the named game plugin.</summary>
public sealed record NpkEntryPathList(
    [property: JsonPropertyName("game_id")] string GameId,
    [property: JsonPropertyName("paths")] IReadOnlyList<string> Paths);
