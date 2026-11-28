using NeoXtractor.Core;
using NeoXtractor.Core.Archives;
using NeoXtractor.Core.Plugins;
using NeoXtractor.Plugin.LifeAfter.Archives;

namespace NeoXtractor.Plugin.LifeAfter;

public sealed class LifeAfterPlugin : GamePlugin
{
    public override string GameId => "lifeafter";
    public override string DisplayName => "LifeAfter (明日之后)";

    public override GameConfig CreateConfig() => new() { GameId = GameId, Name = DisplayName };

    public override IArchiveProvider ArchiveProvider { get; } = new LifeAfterArchiveProvider();
}
