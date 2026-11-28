using Avalonia.Controls;
using NeoXtractor.Core.Mapping;
using NeoXtractor.Gui.Abstractions;

namespace NeoXtractor.Plugin.IdentityV.Ui;

/// <summary>
/// GUI half of the Identity V plugin. It lives in a separate assembly so the
/// command-line host never has to load Avalonia.
/// </summary>
public sealed class IdentityVUiExtension : IGamePathMappingUiExtension
{
    public string GameId => "identity_v";

    public string PathMappingMenuTitle => "ID5 Path Mapping...";

    public async Task<IWwiseMapping?> ShowPathMappingDialogAsync(
        Window owner, IPathMappedArchive archive, IWwiseMapping? existing)
    {
        var window = new IdentityVPathMappingWindow(archive, archive.IndexPath, existing);
        return await window.ShowDialog<bool>(owner) ? window.Index : null;
    }
}
