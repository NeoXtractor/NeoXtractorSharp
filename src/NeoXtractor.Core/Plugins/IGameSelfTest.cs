using System.Text.Json;

namespace NeoXtractor.Core.Plugins;

/// <summary>
/// Game-specific regression vectors. The host reads the plugin's vector file and
/// delegates each case, so the CLI stays free of game-specific test code.
/// </summary>
public interface IGameSelfTest
{
    /// <summary>Vector file looked up in the tests directory.</summary>
    string VectorsFileName { get; }

    /// <summary>Runs one case; returns false when the kind is not handled here.</summary>
    bool TryRun(string kind, JsonElement entry, out string actual);
}
