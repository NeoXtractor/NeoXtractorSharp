using NeoXtractor.Core;
using NeoXtractor.Core.Archives;
using NeoXtractor.Core.Mesh;
using NeoXtractor.Core.Npk;
using NeoXtractor.Core.Plugins;
using NeoXtractor.Plugin.EggyParty.Mesh;
using NeoXtractor.Plugin.EggyParty.Npk;
using NeoXtractor.Plugin.EggyParty.Patch;

namespace NeoXtractor.Plugin.EggyParty;

public sealed class EggyPartyPlugin : GamePlugin
{
    internal const string Id = "eggyparty";
    public override string GameId => Id;
    public override string DisplayName => "EggyParty";

    public override GameConfig CreateConfig() => new() { GameId = GameId, Name = DisplayName };

    public override IArchiveProvider ArchiveProvider { get; } = new PatchArchiveProvider();

    public override INpkExtension NpkExtension { get; } = new EggyPartyNpkExtension();
    public override IMeshParser MeshParser { get; } = new EggyPartyMeshParser();
    public override IGameSelfTest SelfTest { get; } = new EggyPartySelfTest();
    public override IReadOnlyList<IGameCommand> Commands { get; } = [new ScriptPathsCommand()];
}
