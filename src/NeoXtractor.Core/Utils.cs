using System.Globalization;

namespace NeoXtractor.Core;

/// <summary>Shared utility functions (core/utils.py).</summary>
public static class Utils
{
    /// <summary>
    /// Get the filename for a given index in the config (get_filename_in_config).
    /// </summary>
    public static string GetFilenameInConfig(GameConfig config, int index, Npk.NpkFile file)
    {
        var entryIndex = file.Indices[index];
        if (config.EntrySignatureNameMap.TryGetValue($"0x{entryIndex.FileSignature:x}", out var baseName))
        {
            if (file.IsEntryLoaded(index))
            {
                return baseName + "." + file.Entries[index].Extension;
            }
            return baseName;
        }

        return file.IsEntryLoaded(index) ? file.Entries[index].Filename : entryIndex.Filename;
    }

    /// <summary>Format bytes into a human-readable string with appropriate unit (format_bytes).</summary>
    public static string FormatBytes(long numBytes)
    {
        if (numBytes < 0)
        {
            return "0 B";
        }

        string[] units = ["B", "KB", "MB", "GB", "TB", "PB"];
        double size = numBytes;
        var unitIndex = 0;

        while (size >= 1024.0 && unitIndex < units.Length - 1)
        {
            size /= 1024.0;
            unitIndex += 1;
        }

        return unitIndex == 0
            ? $"{(int)size} {units[unitIndex]}"
            : $"{size.ToString("F2", CultureInfo.InvariantCulture)} {units[unitIndex]}";
    }
}
