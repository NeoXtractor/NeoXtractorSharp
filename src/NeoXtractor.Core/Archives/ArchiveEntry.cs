namespace NeoXtractor.Core.Archives;

/// <summary>Materialized archive entry and its exportable payloads.</summary>
public sealed class ArchiveEntry
{
    private string? _extension;
    private string _sourceExtension = string.Empty;

    public ArchiveEntry()
    {
    }

    internal ArchiveEntry(ArchiveIndexRecord index)
    {
        Filename = index.Filename;
        FileSignature = index.FileSignature;
        FileOffset = index.FileOffset;
        FileLength = index.FileLength;
        FileOriginalLength = index.FileOriginalLength;
        IndexHash = index.IndexHash;
    }

    public string Filename { get; set; } = string.Empty;
    public ulong FileSignature { get; set; }
    public long FileOffset { get; set; }
    public uint FileLength { get; set; }
    public uint FileOriginalLength { get; set; }
    public string IndexHash { get; set; } = string.Empty;

    public byte[] Data { get; set; } = [];

    /// <summary>Entry bytes were synthesized in memory (bank media) and cannot be reloaded.</summary>
    public bool IsSynthetic { get; set; }

    /// <summary>
    /// The payload was discarded to keep large archives out of memory; calling
    /// <c>LoadEntry</c> again restores it from the package.
    /// </summary>
    public bool DataReleased { get; internal set; }

    /// <summary>Drop the payload while keeping every metadata field.</summary>
    public void ReleaseData()
    {
        if (IsSynthetic)
        {
            return;
        }

        Data = [];
        SourceData = null;
        DataReleased = true;
    }

    public ArchiveEntryDataFlags DataFlags { get; set; } = ArchiveEntryDataFlags.None;

    public ArchiveEntryState State { get; set; } = ArchiveEntryState.Unloaded;

    /// <summary>Wrappers removed during payload decoding.</summary>
    public List<string> UnwrapLayers { get; } = [];

    /// <summary>Original source bytes when a format processor produced a decoded view.</summary>
    public byte[]? SourceData { get; set; }

    public string SourceExtension
    {
        get => _sourceExtension;
        set => _sourceExtension = value;
    }

    public string? ProcessedBy { get; set; }

    public bool HasDecodedView { get; set; }

    public Dictionary<string, object?> FormatMetadata { get; } = [];

    /// <summary>Category determined by the file extension (WPK loader stores it here).</summary>
    public string Category { get; set; } = ArchiveEntryCategories.Other;

    /// <summary>The payload came from a loose file adjacent to the archive.</summary>
    public bool IsLooseFile { get; set; }

    public string Name => Filename;

    public string Basename => Path.GetFileName(Name);

    public string Extension
    {
        get => _extension ?? Path.GetExtension(Name).TrimStart('.');
        set => _extension = value;
    }

    public string? GetLoadError()
    {
        if (FormatMetadata.GetValueOrDefault("load_error")?.ToString() is { Length: > 0 } message)
        {
            return message;
        }

        return DataFlags.HasFlag(ArchiveEntryDataFlags.Error) ? "Could not decode the archive entry." : null;
    }

    public byte[] GetExportData(bool decoded = true)
    {
        if (decoded || !HasDecodedView || SourceData is null)
        {
            return Data;
        }
        return SourceData;
    }

    public string GetExportFilename(bool decoded = true)
    {
        var filename = Filename;
        var baseName = Path.Combine(
            Path.GetDirectoryName(filename) ?? string.Empty,
            Path.GetFileNameWithoutExtension(filename));
        var existingExt = Path.GetExtension(filename);

        if (decoded)
        {
            if (HasDecodedView && _extension is not null)
            {
                return existingExt.Length > 0 ? $"{baseName}.{_extension}" : $"{filename}.{_extension}";
            }
            return filename;
        }

        if (!HasDecodedView)
        {
            return filename;
        }

        var sourceExt = SourceExtension.Length > 0 ? SourceExtension : Extension;
        if (existingExt.Length > 0)
        {
            return sourceExt.Length > 0 ? $"{baseName}.{sourceExt}" : filename;
        }
        return sourceExt.Length > 0 ? $"{filename}.{sourceExt}" : filename;
    }

    public void SaveToFile(string path, bool decoded = true)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }
        File.WriteAllBytes(path, GetExportData(decoded));
    }

    public override string ToString() =>
        $"ArchiveEntry(filename='{Filename}', length={FileLength})";
}
