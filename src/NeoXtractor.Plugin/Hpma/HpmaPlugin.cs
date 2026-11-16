using NeoXtractor.Core;
using NeoXtractor.Core.Npk;
using NeoXtractor.Core.Plugins;

namespace NeoXtractor.Plugin.Hpma;

public sealed class HpmaPlugin : GamePlugin
{
    public override string GameId => "hpma";

    public override string DisplayName => "Harry Potter: Magic Awakened";

    public override GameConfig CreateConfig() => new()
    {
        Name = DisplayName,
        ReadOptions = new NpkReadOptions { DecryptionKey = unchecked((uint)-250) },
    };
}
