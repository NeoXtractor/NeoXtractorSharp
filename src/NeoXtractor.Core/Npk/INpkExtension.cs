namespace NeoXtractor.Core.Npk;

/// <summary>Game-specific NPK index and payload decoding.</summary>
public interface INpkExtension
{
    byte[]? TryDecryptIndex(uint mode, ReadOnlySpan<byte> data, Func<byte[], bool> validate) => null;

    string? FindEntryPath(ulong signature) => null;

    NpkPayloadLayer? UnwrapPayload(ulong signature, string entryPath, byte[] data) => null;
}

public sealed record NpkPayloadLayer(string Name, byte[] Data);
