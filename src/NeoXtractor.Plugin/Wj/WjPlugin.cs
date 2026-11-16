using NeoXtractor.Core;
using NeoXtractor.Core.Npk;
using NeoXtractor.Core.Plugins;

namespace NeoXtractor.Plugin.Wj;

public sealed class WjPlugin : GamePlugin
{
    public override string GameId => "wj";

    public override string DisplayName => "Westward Journey";

    public override GameConfig CreateConfig() => new()
    {
        Name = DisplayName,
        ReadOptions = new NpkReadOptions { DecryptionKey = 150, InfoSize = 28 },
    };
}
