using NeoXtractor.Core.Archives;
using NeoXtractor.Gui.Viewers;
using NeoXtractor.Gui.Views;

namespace NeoXtractor.Gui.Services;

/// <summary>Owns the detached resource viewers on the UI thread.</summary>
internal sealed class ViewerWindows
{
    private readonly Dictionary<Type, ViewerTabWindow> _windows = [];

    public bool HasVisibleWindows => _windows.Values.Any(window => window.IsVisible);

    public Task OpenAsync(ArchiveEntry entry, Type viewerType, string title, IArchiveReader? archive,
        string? gameId, bool activate, Func<ViewerBase, Task>? load = null)
    {
        if (!_windows.TryGetValue(viewerType, out var window))
        {
            window = new ViewerTabWindow(
                () => Activator.CreateInstance(viewerType) as ViewerBase
                      ?? throw new InvalidOperationException($"Cannot create viewer {viewerType.Name}"),
                title);
            var created = window;
            created.Closed += (_, _) =>
            {
                if (_windows.TryGetValue(viewerType, out var cached) && ReferenceEquals(cached, created))
                {
                    _windows.Remove(viewerType);
                }
            };
            _windows[viewerType] = created;
        }

        window.Show();
        if (activate)
        {
            window.Activate();
        }
        return window.OpenAsync(entry, archive, gameId, load);
    }

    public void Activate(Type viewerType)
    {
        if (_windows.TryGetValue(viewerType, out var window))
        {
            window.Activate();
        }
    }

    public void CloseAll()
    {
        foreach (var window in _windows.Values.ToArray())
        {
            window.Close();
        }
        _windows.Clear();
    }
}
