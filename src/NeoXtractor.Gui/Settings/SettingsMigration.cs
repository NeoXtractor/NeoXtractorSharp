using System.Text.Json.Nodes;
using NeoXtractor.Core.Infrastructure;

namespace NeoXtractor.Gui.Settings;

/// <summary>Settings schema migrations (gui/settings_migration).</summary>
public static class SettingsMigration
{
    public static bool Run(JsonObject settings)
    {
        if (!settings.ContainsKey("schema_version"))
        {
            MigrateV1ToV2(settings);
            return true;
        }
        return false;
    }

    private static void MigrateV1ToV2(JsonObject settings)
    {
        settings["schema_version"] = 2;
        if (settings["gameconfigs"] is not JsonArray configs)
        {
            return;
        }

        foreach (var node in configs)
        {
            if (node is not JsonObject config)
            {
                continue;
            }
            if (config.TryGetPropertyValue("decryption_key", out var key))
            {
                config["read_options"] = new JsonObject { ["decryption_key"] = key?.DeepClone() };
                config.Remove("decryption_key");
            }
        }

        Log.Info("Migrated settings from v1 to v2.");
    }
}
