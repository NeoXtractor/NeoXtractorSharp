using System.Text;
using NeoXtractor.Core.Npk;
using NeoXtractor.Gui.Models;

namespace NeoXtractor.Gui.Filter;

/// <summary>Visibility rules for NPK entries (gui/npk_entry_filter.py).</summary>
public sealed class NpkEntryFilter
{
    public string FilterString { get; set; } = string.Empty;

    public string? FilterType { get; set; }

    public bool IncludeText { get; set; } = true;

    public bool IncludeBinary { get; set; } = true;

    public bool IncludeSlot { get; set; } = true;

    public bool MeshBipedHead { get; set; }

    public bool IsVisible(EntryRow row)
    {
        var entry = row.Entry;
        var isSlot = entry?.IsSlotFile ?? false;

        if (isSlot)
        {
            if (!IncludeSlot)
            {
                return false;
            }
        }
        else
        {
            if (!IncludeText && !IncludeBinary)
            {
                return false;
            }

            if (IncludeText != IncludeBinary)
            {
                var isText = entry is not null && entry.DataFlags.HasFlag(NpkEntryDataFlags.Text);
                if ((IncludeText && !isText) || (IncludeBinary && isText))
                {
                    return false;
                }
            }
        }

        if (FilterString.Length > 0 &&
            !row.DisplayName.ToLowerInvariant().Contains(FilterString.ToLowerInvariant(),
                StringComparison.Ordinal))
        {
            return false;
        }

        if (FilterType is null)
        {
            return true;
        }

        var category = entry?.Category;
        if (category is null || category == NpkEntryFileCategories.Other)
        {
            var extension = Path.GetExtension(row.DisplayName).TrimStart('.');
            category = Detection.GetFileCategory(extension);
        }

        if (!string.Equals(FilterType, category, StringComparison.Ordinal))
        {
            return false;
        }

        if (FilterType == NpkEntryFileCategories.Mesh && MeshBipedHead)
        {
            return entry is not null && RansackAgent(entry.Data, "biped head");
        }

        return true;
    }

    public static bool RansackAgent(byte[] data, string search)
    {
        if (data.Length == 0)
        {
            return false;
        }
        var text = Encoding.UTF8.GetString(data).ToLowerInvariant();
        return text.Contains(search, StringComparison.Ordinal);
    }
}
