using System.Text;
using NeoXtractor.Core.Hashing;
using NeoXtractor.Core.Infrastructure;

namespace NeoXtractor.Plugin.EggyParty.Npk;

internal static class ScriptPathIndex
{
    private const uint PathHashSeed = 0x9747B28C;

    public static uint GetSignature(string stem)
    {
        var archivePath = stem.Replace('/', '\\') + ".nxs";
        return MurmurHash3.Hash32(Encoding.UTF8.GetBytes(archivePath), PathHashSeed);
    }

    public static bool IsModulePath(string path) =>
        !path.Contains(':') && !path.Any(char.IsControl)
        && !path.Split('/').Any(part => part is "" or "." or "..");

    public static IReadOnlyDictionary<string, string> Build(IReadOnlyList<string> paths)
    {
        var index = new Dictionary<string, string>(paths.Count, StringComparer.Ordinal);
        var collisions = new HashSet<string>(StringComparer.Ordinal);
        foreach (var path in paths)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                throw new InvalidDataException("EggyParty script paths must be nonempty strings.");
            }
            var stem = XnScript.GetScriptStem(path).Replace('\\', '/');
            if (!IsModulePath(stem))
            {
                throw new InvalidDataException($"Invalid EggyParty script path '{path}'.");
            }
            var signature = $"0x{GetSignature(stem):x}";
            if (!index.TryAdd(signature, stem) && !string.Equals(index[signature], stem, StringComparison.Ordinal))
            {
                collisions.Add(signature);
            }
        }

        foreach (var signature in collisions)
        {
            index.Remove(signature);
        }
        if (collisions.Count > 0)
        {
            Log.Warning($"EggyParty script paths contain {collisions.Count} ambiguous signatures. Use explicit mappings to resolve them.");
        }
        return index;
    }
}
