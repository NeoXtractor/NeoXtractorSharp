using Avalonia.Controls;
using NeoXtractor.Core.Mapping;

namespace NeoXtractor.Gui.Abstractions;

/// <summary>Optional desktop capability for editing path and Wwise event mappings.</summary>
public interface IGamePathMappingUiExtension : IGameUiExtension
{
    string PathMappingMenuTitle { get; }

    /// <summary>Returns the updated mapping, or null when the dialog is cancelled.</summary>
    Task<IWwiseMapping?> ShowPathMappingDialogAsync(
        Window owner,
        IPathMappedArchive archive,
        IWwiseMapping? existing);
}
