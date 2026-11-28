using NeoXtractor.Core;
using NeoXtractor.Core.Archives;
using NeoXtractor.Core.Mapping;
using NeoXtractor.Gui.Filter;
using NeoXtractor.Gui.Models;
using NeoXtractor.Gui.Utils;

namespace NeoXtractor.Gui.Archives;

/// <summary>Owns the entry rows, filter and folder projection for the active archive.</summary>
internal sealed class ArchiveEntryList
{
    private readonly List<EntryRow> _rows = [];
    private readonly List<EntryRow> _matches = [];
    private readonly ArchiveEntryTree _tree = new();

    public ArchiveEntryFilter Filter { get; } = new();

    public IReadOnlyList<EntryRow> Rows => _rows;

    public IReadOnlyList<EntryRow> Matches => _matches;

    public void SetEntries(IArchiveReader? archive, GameConfig? config)
    {
        _rows.Clear();
        if (archive is null)
        {
            return;
        }

        for (var index = 0; index < archive.FileCount; index++)
        {
            var info = archive.GetEntryInfo(index);
            _rows.Add(new EntryRow
            {
                Row = index,
                IndexedName = info.Filename,
                DisplayName = NpkUtil.GetFilenameInConfig(config, info),
            });
        }
    }

    public bool Contains(EntryRow row) =>
        row.Row >= 0 && row.Row < _rows.Count && ReferenceEquals(_rows[row.Row], row);

    public void ApplyCachedEntry(int index, IArchiveReader archive, GameConfig? config, IWwiseMapping? mapping)
    {
        if (index < 0 || index >= _rows.Count || archive.FindEntryById(index) is not { } entry)
        {
            return;
        }

        var row = _rows[index];
        row.Entry = entry;
        row.IsLoaded = true;
        row.State = entry.State;
        row.IsError = entry.DataFlags.HasFlag(ArchiveEntryDataFlags.Error);
        row.IsEncrypted = entry.DataFlags.HasFlag(ArchiveEntryDataFlags.Encrypted);

        var info = archive.GetEntryInfo(index);
        row.IndexedName = info.Filename;
        row.DisplayName = NpkUtil.GetFilenameInConfig(config, info, entry);
        if (mapping?.LabelForMd5(info.IndexHash) is { Length: > 0 } label)
        {
            row.DisplayName = label;
        }
    }

    public void Refresh(IReadOnlySet<ArchiveEntry> bipedHeadEntries)
    {
        _matches.Clear();
        foreach (var row in _rows)
        {
            var hasBipedHead = Filter.RequiresBipedHead && row.Entry is { } entry && bipedHeadEntries.Contains(entry);
            row.IsVisible = Filter.IsVisible(row, hasBipedHead);
            if (row.IsVisible)
            {
                _matches.Add(row);
            }
        }

        _tree.Rebuild(_matches, Filter.FilterString);
    }

    public List<object> VisibleItems() => _tree.VisibleItems();

    public List<EntryRow> SelectedFiles(IEnumerable<object> selection) => _tree.SelectedFiles(selection);

    public object? RemapSelection(object item) =>
        item is ArchiveDirectoryRow folder ? _tree.FindDirectory(folder.Path) : item;

    public bool SetExpanded(ArchiveDirectoryRow folder, bool expanded) => _tree.SetExpanded(folder, expanded);

    public void Reset()
    {
        _tree.Reset();
        _matches.Clear();
        _rows.Clear();
    }
}
