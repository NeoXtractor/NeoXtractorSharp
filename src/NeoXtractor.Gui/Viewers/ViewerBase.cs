using Avalonia.Controls;
using NeoXtractor.Core.Archives;
using NeoXtractor.Core.Npk;

namespace NeoXtractor.Gui.Viewers;

/// <summary>Base class for all file previewers (gui/widgets/viewer.py).</summary>
public abstract class ViewerBase : UserControl
{
    /// <summary>Archive the current entry came from, used to resolve sibling resources.</summary>
    public IArchiveReader? Archive { get; set; }

    public abstract string ViewerName { get; }

    public virtual IReadOnlySet<string> AcceptedExtensions { get; } = new HashSet<string>();

    public virtual bool AllowUnsupportedExtensions => false;

    public virtual void SetFile(NpkEntry entry)
    {
        throw new NotSupportedException("This viewer cannot display the file.");
    }

    public virtual void UnloadFile()
    {
    }

    public bool Accepts(string extension) =>
        AcceptedExtensions.Contains(extension.ToLowerInvariant());
}
