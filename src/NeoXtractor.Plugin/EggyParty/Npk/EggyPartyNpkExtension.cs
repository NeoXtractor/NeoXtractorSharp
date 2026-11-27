using System.Globalization;
using NeoXtractor.Core.Mapping.Nxtr;
using NeoXtractor.Core.Npk;

namespace NeoXtractor.Plugin.EggyParty.Npk;

internal sealed class EggyPartyNpkExtension : INpkExtension
{
    private static readonly Lazy<IReadOnlyDictionary<string, string>> ScriptPaths = new(LoadScriptPaths);
    private const uint CustomIndexEncryption = 3;

    public byte[]? TryDecryptIndex(uint mode, ReadOnlySpan<byte> data, Func<byte[], bool> validate) =>
        mode == CustomIndexEncryption ? EggyPartyCipher.DecryptIndex(data, validate) : null;

    public string? FindEntryPath(ulong signature) => ScriptPaths.Value.GetValueOrDefault($"0x{signature:x}");

    public IReadOnlyDictionary<string, string> BuildEntryPathIndex(IReadOnlyList<string> paths) =>
        ScriptPathIndex.Build(paths);

    public NpkPayloadLayer? UnwrapPayload(ulong signature, string entryPath, byte[] data, string? configuredPath = null)
    {
        if (!data.AsSpan().StartsWith("XN"u8))
        {
            return null;
        }

        var knownPath = FindEntryPath(signature);
        if (!XnScript.TryReadHeader(data, out var compressedSize, out var decodedSize))
        {
            if (knownPath is not null || entryPath.EndsWith(".nxs", StringComparison.OrdinalIgnoreCase)
                || configuredPath?.EndsWith(".nxs", StringComparison.OrdinalIgnoreCase) == true)
            {
                throw new InvalidDataException($"Invalid EggyParty XN header for entry 0x{signature:x}.");
            }
            return null;
        }

        foreach (var path in new[] { configuredPath, entryPath, knownPath }.Distinct(StringComparer.Ordinal))
        {
            if (string.IsNullOrWhiteSpace(path) || IsSignatureName(path, signature))
            {
                continue;
            }
            var stem = XnScript.GetScriptStem(path).Replace('\\', '/');
            var decoded = XnScript.TryDecode(data, compressedSize, decodedSize, stem);
            // The Windows importer may look up a platform-prefixed path and pass the unprefixed module to XN.
            if (decoded is null &&
                (stem.StartsWith("clients/", StringComparison.Ordinal) || stem.StartsWith("editor/", StringComparison.Ordinal)))
            {
                decoded = XnScript.TryDecode(data, compressedSize, decodedSize, stem[(stem.IndexOf('/') + 1)..]);
            }
            if (decoded is not null)
            {
                return new NpkPayloadLayer("XN", decoded, stem + ".pyc");
            }
        }

        return new NpkPayloadLayer("XN", data, $"0x{signature:x}.nxs", IsEncrypted: true);
    }

    private static bool IsSignatureName(string path, ulong signature) =>
        path.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
        && ulong.TryParse(path.AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var value)
        && value == signature;

    private static IReadOnlyDictionary<string, string> LoadScriptPaths()
    {
        using var stream = typeof(EggyPartyNpkExtension).Assembly.GetManifestResourceStream("EggyParty.ScriptPathIndex")
            ?? throw new InvalidDataException("Missing embedded EggyParty script path index.");
        var data = new byte[stream.Length];
        stream.ReadExactly(data);
        return ScriptPathIndex.Build(NxtrPathIndexReader.Read(data).Paths);
    }
}
