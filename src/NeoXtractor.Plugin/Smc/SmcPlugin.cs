using NeoXtractor.Core;
using NeoXtractor.Core.Npk;
using NeoXtractor.Core.Plugins;

namespace NeoXtractor.Plugin.Smc;

public sealed class SmcPlugin : GamePlugin
{
    public override string GameId => "smc";

    public override string DisplayName => "Super Mecha Champions";

    public override GameConfig CreateConfig() => new()
    {
        Name = DisplayName,
        ReadOptions = new NpkReadOptions { InfoSize = 32 },
    };
}
