using NeoXtractor.Gui.Models;

namespace NeoXtractor.Gui.Archives;

internal sealed class ArchiveEntryTree
{
    private readonly HashSet<string> _open = new(StringComparer.Ordinal);
    private readonly HashSet<string> _closedDuringSearch = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ArchiveDirectoryRow> _directories = new(StringComparer.Ordinal);
    private ArchiveDirectoryRow _root = new("", "", 0);
    private string _search = string.Empty;

    public void Reset()
    {
        _open.Clear();
        _closedDuringSearch.Clear();
        Rebuild([], string.Empty);
    }

    public void Rebuild(IEnumerable<EntryRow> files, string search)
    {
        if (_search != search)
        {
            _closedDuringSearch.Clear();
        }
        _search = search;
        _directories.Clear();
        _root = new ArchiveDirectoryRow("", "", 0);
        foreach (var file in files)
        {
            var nameHasPath = file.DisplayName.AsSpan().IndexOfAny('/', '\\') >= 0;
            var sourcePath = nameHasPath ? file.DisplayName : file.IndexedName;
            if (sourcePath.AsSpan().IndexOfAny('/', '\\') < 0)
            {
                file.SetTreeDisplay(file.DisplayName, 0);
                _root.Files.Add(file);
                continue;
            }

            var parts = sourcePath.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
            var directory = _root;
            var depth = 0;
            for (var i = 0; i + 1 < parts.Length; i++)
            {
                var part = parts[i];
                if (part == ".")
                {
                    continue;
                }
                if (!directory.Directories.TryGetValue(part, out var child))
                {
                    var path = directory.Path.Length == 0 ? part : $"{directory.Path}/{part}";
                    child = new ArchiveDirectoryRow(part, path, depth) { IsExpanded = IsExpanded(path) };
                    directory.Directories.Add(part, child);
                    _directories.Add(path, child);
                }
                directory = child;
                depth++;
            }

            var name = nameHasPath && parts.Length != 0 ? parts[^1] : file.DisplayName;
            file.SetTreeDisplay(name, depth);
            directory.Files.Add(file);
        }
    }

    public ArchiveDirectoryRow? FindDirectory(string path) => _directories.GetValueOrDefault(path);

    public bool SetExpanded(ArchiveDirectoryRow folder, bool expanded)
    {
        if (!ReferenceEquals(FindDirectory(folder.Path), folder) || folder.IsExpanded == expanded)
        {
            return false;
        }

        if (IsSearching)
        {
            if (expanded)
            {
                _closedDuringSearch.Remove(folder.Path);
            }
            else
            {
                _closedDuringSearch.Add(folder.Path);
            }
        }
        else if (expanded)
        {
            _open.Add(folder.Path);
        }
        else
        {
            _open.Remove(folder.Path);
        }

        folder.IsExpanded = expanded;
        return true;
    }

    public List<object> VisibleItems()
    {
        var items = new List<object>();
        var pending = new Stack<object>();
        AddChildren(_root);
        while (pending.TryPop(out var item))
        {
            items.Add(item);
            if (item is ArchiveDirectoryRow { IsExpanded: true } folder)
            {
                AddChildren(folder);
            }
        }
        return items;

        void AddChildren(ArchiveDirectoryRow folder)
        {
            for (var i = folder.Files.Count - 1; i >= 0; i--)
            {
                pending.Push(folder.Files[i]);
            }
            foreach (var child in folder.Directories.Values.OrderByDescending(row => row.Name, StringComparer.OrdinalIgnoreCase)
                         .ThenByDescending(row => row.Name, StringComparer.Ordinal))
            {
                pending.Push(child);
            }
        }
    }

    public List<EntryRow> SelectedFiles(IEnumerable<object> selection)
    {
        var files = new HashSet<EntryRow>();
        foreach (var item in selection)
        {
            if (item is EntryRow file)
            {
                files.Add(file);
                continue;
            }
            if (item is not ArchiveDirectoryRow folder || FindDirectory(folder.Path) is not { } current)
            {
                continue;
            }

            var pending = new Stack<ArchiveDirectoryRow>();
            pending.Push(current);
            while (pending.TryPop(out var directory))
            {
                files.UnionWith(directory.Files);
                foreach (var child in directory.Directories.Values)
                {
                    pending.Push(child);
                }
            }
        }
        return files.OrderBy(file => file.Row).ToList();
    }

    private bool IsSearching => _search.Length != 0;

    private bool IsExpanded(string path) =>
        IsSearching ? !_closedDuringSearch.Contains(path) : _open.Contains(path);
}
