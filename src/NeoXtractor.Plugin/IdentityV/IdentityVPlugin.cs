using Avalonia.Controls;
using NeoXtractor.Core;
using NeoXtractor.Core.Mapping;
using NeoXtractor.Core.Plugins;
using NeoXtractor.Core.Wpk;
using NeoXtractor.Gui.Abstractions;
using NeoXtractor.Plugin.IdentityV.Ui;

namespace NeoXtractor.Plugin.IdentityV;

public sealed class IdentityVPlugin : GamePlugin, IGameUiExtension
{
    public override string GameId => "identity_v";

    public override string DisplayName => "Identity V";

    public override GameConfig CreateConfig() => new()
    {
        Name = DisplayName,
        WwiseEventMap = true,
    };

    public string PathMappingMenuTitle => "ID5 Path Mapping...";

    public override IReadOnlyList<IGameCommand> Commands =>
    [
        new Cli.PathIndexCommand(),
        new Cli.WwiseIndexCommand(),
    ];

    public override IGameSelfTest? SelfTest => new IdentityVSelfTest();

    public override void Initialize() => PathMapping.Register(GameId, new IdentityVPathMapping());

    public async Task<IWwiseMapping?> ShowPathMappingDialogAsync(
        Window owner, IdxWpkFile archive, IWwiseMapping? existing)
    {
        var window = new IdentityVPathMappingWindow(archive, archive.IdxPath, existing);
        return await window.ShowDialog<bool>(owner) ? window.Index : null;
    }
}
