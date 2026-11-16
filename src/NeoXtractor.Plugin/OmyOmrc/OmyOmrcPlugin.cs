using NeoXtractor.Core;
using NeoXtractor.Core.Npk;
using NeoXtractor.Core.Plugins;

namespace NeoXtractor.Plugin.OmyOmrc;

public sealed class OmyOmrcPlugin : GamePlugin
{
    public override string GameId => "omy_omrc";

    public override string DisplayName => "Onmyoji";

    public override GameConfig CreateConfig() => new()
    {
        Name = DisplayName,
        ReadOptions = new NpkReadOptions { DecryptionKey = 150 },
    };
}
