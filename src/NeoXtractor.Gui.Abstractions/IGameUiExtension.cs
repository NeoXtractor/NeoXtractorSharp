using Avalonia.Controls;
using NeoXtractor.Core.Mapping;
using NeoXtractor.Core.Wpk;

namespace NeoXtractor.Gui.Abstractions;

/// <summary>
/// UI surface a game plugin may implement. The GUI only knows this contract, so
/// game-specific dialogs live inside the plugin instead of the host.
/// </summary>
public interface IGameUiExtension
{
    string GameId { get; }

    /// <summary>Label of the Tools-menu entry that opens the dialog.</summary>
    string PathMappingMenuTitle { get; }

    /// <summary>
    /// Shows the path/Wwise mapping dialog for <paramref name="archive"/>.
    /// Returns the mapping state to keep, or null when the user cancelled.
    /// </summary>
    Task<IWwiseMapping?> ShowPathMappingDialogAsync(
        Window owner,
        IdxWpkFile archive,
        IWwiseMapping? existing);
}
