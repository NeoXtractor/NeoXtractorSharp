using NeoXtractor.Core;
using NeoXtractor.Core.Npk;
using NeoXtractor.Gui.Utils;

namespace NeoXtractor.Gui;

/// <summary>View model for one row in the archive file list.</summary>
public sealed class EntryItem
{
    private readonly NpkIndex _index;

    public EntryItem(int id, NpkIndex index)
    {
        Id = id;
        _index = index;
    }

    public int Id { get; }

    public string Name => _index.Filename;

    public string Offset => $"0x{_index.FileOffset:X8}";

    public string Size => NpkUtil.FormatBytes(_index.FileLength);

    public string OriginalSize => NpkUtil.FormatBytes(_index.FileOriginalLength);

    public string Compression => _index.ZipFlag.ToString();

    public string Encryption => _index.EncryptFlag.ToString();

    public string Extension { get; private set; } = "-";

    public string Category { get; private set; } = "-";

    public string Flags { get; private set; } = "-";

    public string Display => $"{Id,6}  {Name}";

    public void UpdateFrom(NpkEntry entry)
    {
        Extension = entry.Extension;
        Category = Detection.GetFileCategory(entry.Extension);
        Flags = entry.DataFlags.ToString();
    }

    internal NpkIndex Index => _index;
}
