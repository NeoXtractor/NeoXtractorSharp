using NeoXtractor.Core;
using NeoXtractor.Core.Mesh;
using NeoXtractor.Core.Npk;
using NeoXtractor.Core.Plugins;
using NeoXtractor.Plugin.EggyParty.Mesh;
using NeoXtractor.Plugin.EggyParty.Npk;

namespace NeoXtractor.Plugin.EggyParty;

public sealed class EggyPartyPlugin : GamePlugin
{
    public override string GameId => "eggyparty";
    public override string DisplayName => "EggyParty (蛋仔派对)";

    public override GameConfig CreateConfig() => new() { GameId = GameId, Name = DisplayName };

    public override INpkExtension NpkExtension { get; } = new EggyPartyNpkExtension();
    public override IMeshParser MeshParser { get; } = new EggyPartyMeshParser();
    public override IGameSelfTest SelfTest { get; } = new EggyPartySelfTest();
}
