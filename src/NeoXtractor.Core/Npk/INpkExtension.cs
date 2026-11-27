namespace NeoXtractor.Core.Npk;

/// <summary>Game-specific NPK index and payload decoding.</summary>
public interface INpkExtension
{
    byte[]? TryDecryptIndex(uint mode, ReadOnlySpan<byte> data, Func<byte[], bool> validate) => null;

    string? FindEntryPath(ulong signature) => null;

    IReadOnlyDictionary<string, string>? BuildEntryPathIndex(IReadOnlyList<string> paths) => null;

    NpkPayloadLayer? UnwrapPayload(ulong signature, string entryPath, byte[] data, string? configuredPath = null) => null;
}

/// <summary>The result of recognizing a game-specific payload wrapper.</summary>
public sealed record NpkPayloadLayer(string Name, byte[] Data, string? OutputFilename = null, bool IsEncrypted = false);
