using NeoXtractor.Core;
using NeoXtractor.Core.Npk;
using NeoXtractor.Core.Plugins;

namespace NeoXtractor.Plugin.InflaNew;

public sealed class InflaNewPlugin : GamePlugin
{
    public override string GameId => "infla_new";

    public override string DisplayName => "Infinite Lagrange - New";

    public override GameConfig CreateConfig() => new()
    {
        Name = DisplayName,
        ReadOptions = new NpkReadOptions { DecryptionKey = 83, InfoSize = 28 },
    };
}
