using Avalonia.Controls;
using NeoXtractor.Core.Archives;
using NeoXtractor.Core.Npk;

namespace NeoXtractor.Gui.Viewers;

/// <summary>Base class for all file previewers (gui/widgets/viewer.py).</summary>
public abstract class ViewerBase : UserControl
{
    /// <summary>Archive the current entry came from, used to resolve sibling resources.</summary>
    public IArchiveReader? Archive { get; set; }

    /// <summary>Game selected when the current archive was opened.</summary>
    public string? GameId { get; set; }

    public abstract string ViewerName { get; }

    public virtual IReadOnlySet<string> AcceptedExtensions { get; } = new HashSet<string>();

    public virtual bool AllowUnsupportedExtensions => false;

    public virtual void SetFile(ArchiveEntry entry)
    {
        throw new NotSupportedException("This viewer cannot display the file.");
    }

    /// <summary>
    /// Loads <paramref name="entry"/> without blocking the caller's thread.
    /// Viewers that parse or decode heavy payloads override this and keep the
    /// control updates on the UI thread; the default keeps the synchronous path.
    /// </summary>
    public virtual Task SetFileAsync(ArchiveEntry entry)
    {
        SetFile(entry);
        return Task.CompletedTask;
    }

    public virtual void UnloadFile()
    {
    }

    public bool Accepts(string extension) =>
        AcceptedExtensions.Contains(extension.ToLowerInvariant());
}
