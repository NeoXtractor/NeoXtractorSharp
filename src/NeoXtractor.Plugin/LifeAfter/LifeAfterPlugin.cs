using NeoXtractor.Core;
using NeoXtractor.Core.Archives;
using NeoXtractor.Core.Mesh;
using NeoXtractor.Core.Plugins;
using NeoXtractor.Plugin.LifeAfter.Archives;
using NeoXtractor.Plugin.LifeAfter.Mesh;

namespace NeoXtractor.Plugin.LifeAfter;

public sealed class LifeAfterPlugin : GamePlugin
{
    public override string GameId => "lifeafter";
    public override string DisplayName => "LifeAfter";

    public override GameConfig CreateConfig() => new() { GameId = GameId, Name = DisplayName };

    public override IArchiveProvider ArchiveProvider { get; } = new LifeAfterArchiveProvider();

    public override IMeshParser MeshParser { get; } = new LifeAfterMeshParser();
}
