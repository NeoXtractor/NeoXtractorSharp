using Avalonia.Controls;
using NeoXtractor.Core.Mapping;
using NeoXtractor.Core.Wpk;
using NeoXtractor.Gui.Abstractions;

namespace NeoXtractor.Plugin.IdentityV.Ui;

/// <summary>
/// GUI half of the Identity V plugin. It lives in a separate assembly so the
/// command-line host never has to load Avalonia.
/// </summary>
public sealed class IdentityVUiExtension : IGameUiExtension
{
    public string GameId => "identity_v";

    public string PathMappingMenuTitle => "ID5 Path Mapping...";

    public async Task<IWwiseMapping?> ShowPathMappingDialogAsync(
        Window owner, IdxWpkFile archive, IWwiseMapping? existing)
    {
        var window = new IdentityVPathMappingWindow(archive, archive.IdxPath, existing);
        return await window.ShowDialog<bool>(owner) ? window.Index : null;
    }
}
