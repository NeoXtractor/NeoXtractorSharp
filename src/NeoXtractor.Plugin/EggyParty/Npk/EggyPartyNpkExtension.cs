using System.Globalization;
using System.Text.Json;
using NeoXtractor.Core.Npk;

namespace NeoXtractor.Plugin.EggyParty.Npk;

internal sealed class EggyPartyNpkExtension : INpkExtension
{
    private static readonly Lazy<IReadOnlyDictionary<string, string>> ScriptPaths = new(LoadScriptPaths);
    private const uint CustomIndexEncryption = 3;

    public byte[]? TryDecryptIndex(uint mode, ReadOnlySpan<byte> data, Func<byte[], bool> validate) =>
        mode == CustomIndexEncryption ? EggyPartyCipher.DecryptIndex(data, validate) : null;

    public string? FindEntryPath(ulong signature) => ScriptPaths.Value.GetValueOrDefault($"0x{signature:x}");

    public NpkPayloadLayer? UnwrapPayload(ulong signature, string entryPath, byte[] data)
    {
        if (!data.AsSpan().StartsWith("XN"u8))
        {
            return null;
        }

        var knownPath = FindEntryPath(signature);
        if (!XnScript.TryReadHeader(data, out var compressedSize, out var decodedSize))
        {
            if (knownPath is not null || entryPath.EndsWith(".nxs", StringComparison.Ordinal))
            {
                throw new InvalidDataException($"Invalid EggyParty XN header for entry 0x{signature:x}.");
            }
            return null;
        }

        var path = IsSignatureName(entryPath, signature) ? knownPath : entryPath;
        if (path is null)
        {
            throw new InvalidDataException(
                $"EggyParty XN entry 0x{signature:x} requires a script path in entry_signature_name_map.");
        }

        var decoded = XnScript.TryDecode(data, compressedSize, decodedSize, path);
        if (decoded is null && knownPath is not null && !string.Equals(path, knownPath, StringComparison.Ordinal))
        {
            decoded = XnScript.TryDecode(data, compressedSize, decodedSize, knownPath);
        }
        return decoded is not null
            ? new NpkPayloadLayer("XN", decoded)
            : throw new InvalidDataException(
                $"Could not decode EggyParty XN entry 0x{signature:x} using script path '{path}'.");
    }

    private static bool IsSignatureName(string path, ulong signature) =>
        path.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
        && ulong.TryParse(path.AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var value)
        && value == signature;

    private static IReadOnlyDictionary<string, string> LoadScriptPaths()
    {
        using var stream = typeof(EggyPartyNpkExtension).Assembly.GetManifestResourceStream("EggyParty.ScriptPaths.json")
            ?? throw new InvalidDataException("Missing embedded EggyParty script paths.");
        return JsonSerializer.Deserialize<Dictionary<string, string>>(stream)
            ?? throw new InvalidDataException("Invalid embedded EggyParty script paths.");
    }
}
