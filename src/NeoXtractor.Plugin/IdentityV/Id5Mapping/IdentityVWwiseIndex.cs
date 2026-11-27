using NeoXtractor.Core.Audio.Wwise.Mapping;
using NeoXtractor.Core.Infrastructure;
using NeoXtractor.Plugin.IdentityV.Id5Mapping.Wwise;

namespace NeoXtractor.Plugin.IdentityV.Id5Mapping;

/// <summary>Locates Identity V event data and reads its decompiled event lists.</summary>
internal static class IdentityVWwiseIndex
{
    private const string JsonFileName = "wwise_event_hash_index.json";
    private const string GzFileName = JsonFileName + ".gz";

    /// <summary>Path of the index bundled with the Identity V mapping folder.</summary>
    public static string? BundledIndexPath()
    {
        foreach (var root in AssetPaths.SearchRoots())
        {
            // Data shipped inside the plugin folder.
            var pluginData = Path.Combine(root, "plugins", "IdentityV", "data");
            foreach (var name in new[] { WwiseIndexFile.IndexFileName, GzFileName, JsonFileName })
            {
                var bundled = Path.Combine(pluginData, name);
                if (File.Exists(bundled))
                {
                    return bundled;
                }
            }

            var dataDir = Path.Combine(root, "id5mapping", "wwise");
            foreach (var name in new[] { WwiseIndexFile.IndexFileName, GzFileName, JsonFileName })
            {
                var path = Path.Combine(dataDir, name);
                if (File.Exists(path))
                {
                    return path;
                }
            }
            var direct = Path.Combine(root, WwiseIndexFile.IndexFileName);
            if (File.Exists(direct))
            {
                return direct;
            }
        }
        return null;
    }

    /// <summary>
    /// Return the bare event name of a possibly prefixed entry (tables such as
    /// wwise_replace_event store names as
    /// amb/Event|P_amb_static_racecourse_horse_vo_hit; banks always hash the
    /// part after the last |).
    /// </summary>
    public static string NormalizeEventName(string name)
    {
        var index = name.LastIndexOf('|');
        return (index >= 0 ? name[(index + 1)..] : name).Trim();
    }

    public static WwiseIndex Build(string eventsPath)
    {
        var names = eventsPath.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ||
                    eventsPath.EndsWith(".gz", StringComparison.OrdinalIgnoreCase)
            ? WwiseIndexFile.ReadJsonEventNames(eventsPath)
            : PythonEventTable.ReadKeys(Path.GetFullPath(eventsPath));
        return WwiseIndexFile.BuildHashIndex(names.Select(NormalizeEventName));
    }
}
