using NeoXtractor.Core;
using NeoXtractor.Core.Archives;
using NeoXtractor.Core.Npk;

namespace NeoXtractor.Gui.Utils;

/// <summary>Formatting and naming helpers (core/utils.py).</summary>
public static class NpkUtil
{
    public static string FormatBytes(long numBytes)
    {
        if (numBytes < 0)
        {
            return "0 B";
        }

        string[] units = ["B", "KB", "MB", "GB", "TB", "PB"];
        var size = (double)numBytes;
        var unitIndex = 0;
        while (size >= 1024.0 && unitIndex < units.Length - 1)
        {
            size /= 1024.0;
            unitIndex += 1;
        }

        return unitIndex == 0
            ? $"{(int)size} {units[unitIndex]}"
            : $"{size:F2} {units[unitIndex]}";
    }

    public static string GetFilenameInConfig(
        GameConfig? config,
        int index,
        IArchiveReader file,
        bool isLoaded,
        NpkEntry? entry)
    {
        if (index < 0 || index >= file.Indices.Count)
        {
            return string.Empty;
        }

        var entryIndex = file.Indices[index];
        var signatureKey = $"0x{entryIndex.FileSignature:x}";
        if (config is not null &&
            config.EntrySignatureNameMap.TryGetValue(signatureKey, out var baseName))
        {
            return isLoaded && entry is not null
                ? $"{baseName}.{entry.Extension}"
                : baseName;
        }

        return isLoaded && entry is not null ? entry.Filename : entryIndex.Filename;
    }
}
