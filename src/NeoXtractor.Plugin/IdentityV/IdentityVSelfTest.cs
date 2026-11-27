using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using NeoXtractor.Core.Python;
using NeoXtractor.Core.Hashing;
using NeoXtractor.Core.Plugins;
using NeoXtractor.Plugin.IdentityV.Id5Mapping;
using NeoXtractor.Plugin.IdentityV.Id5Mapping.Tools;

namespace NeoXtractor.Plugin.IdentityV;

/// <summary>ID5 hash/index vectors, run by the CLI through <see cref="IGameSelfTest"/>.</summary>
public sealed class IdentityVSelfTest : IGameSelfTest
{
    public string VectorsFileName => "id5mapping_vectors.json";

    public bool TryRun(string kind, JsonElement entry, out string actual)
    {
        switch (kind)
        {
            case "hash":
            {
                var input = entry.GetProperty("input").GetString() ?? string.Empty;
                var seed = entry.TryGetProperty("seed", out var seedElement) ? seedElement.GetUInt32() : 0u;
                actual = $"fnv1={Fnv.Hash1(input)} xxh32={XxHash.Hash32(Encoding.UTF8.GetBytes(input), seed)}";
                return true;
            }
            case "path_lookup":
            {
                var index = PathRestorer.GetPathIndex();
                var key = entry.GetProperty("key").GetUInt32();
                var item = entry.GetProperty("item").GetUInt32();
                actual = index?.Lookup(key, item) ?? "MISSING-INDEX";
                return true;
            }
            case "wwise_lookup":
            {
                var eventName = entry.GetProperty("name").GetString() ?? string.Empty;
                var index = PathRestorer.GetWwiseEventIndex();
                actual = index is null
                    ? "MISSING-INDEX"
                    : index.NameByHash.TryGetValue(Fnv.Hash1(eventName), out var resolved)
                        ? resolved
                        : "NOT-FOUND";
                return true;
            }
            case "marshal_filename":
            {
                var input = Convert.FromHexString(entry.GetProperty("input").GetString() ?? string.Empty);
                actual = MarshalCodeReader.ReadFilename(input) ?? string.Empty;
                return true;
            }
            case "pathindex_roundtrip":
            {
                var input = Convert.FromHexString(entry.GetProperty("input").GetString() ?? string.Empty);
                var buildTime = entry.GetProperty("build_time").GetUInt32();
                var json = PathIndexJson.BuildJsonText(input);
                actual = Convert.ToHexString(PathIndexJson.JsonToBinBytes(json, buildTime)).ToLowerInvariant();
                return true;
            }
            case "path_index_build":
            {
                var paths = entry.GetProperty("paths").EnumerateArray()
                    .Select(item => item.GetString() ?? string.Empty)
                    .ToList();
                var buildTime = entry.GetProperty("build_time").GetUInt32();
                actual = Convert.ToHexString(PathIndexBuilder.BuildIndex(paths, buildTime)).ToLowerInvariant();
                return true;
            }
            case "pathindex_bundled_json":
            {
                var bin = PathRestorer.BundledPathIndexPath();
                if (bin is null)
                {
                    actual = "MISSING-ASSET";
                }
                else
                {
                    var text = PathIndexJson.BuildJsonText(File.ReadAllBytes(bin));
                    actual = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
                }
                return true;
            }
            default:
                actual = string.Empty;
                return false;
        }
    }
}
