namespace NeoXtractor.Core.Npk;

/// <summary>Options for reading NPK files (class_types.py NPKReadOptions).</summary>
public sealed record NpkReadOptions
{
    public uint? DecryptionKey { get; init; }
    public byte[]? AesKey { get; init; }
    public int? InfoSize { get; init; }
}

/// <summary>An index entry inside an NPK file (class_types.py NPKIndex).</summary>
public class NpkIndex
{
    public ulong FileSignature { get; set; }

    public uint FileOffset { get; set; }

    public uint FileLength { get; set; }

    public uint FileOriginalLength { get; set; }

    /// <summary>Compressed CRC.</summary>
    public uint Zcrc { get; set; }

    /// <summary>Decompressed CRC.</summary>
    public uint Crc { get; set; }

    public CompressionType ZipFlag { get; set; } = new(CompressionType.None);

    public DecryptionType EncryptFlag { get; set; } = new(DecryptionType.None);

    /// <summary>NXFN file structure name, when available.</summary>
    public byte[]? FileStructure { get; set; }

    public string Filename { get; set; } = string.Empty;

    /// <summary>WPK/IDX extras (class_types.py WPKIndexExtra).</summary>
    public uint PkgId { get; set; }

    public uint HdrSize { get; set; }

    public uint PayloadSize { get; set; }

    public string RawHashHex { get; set; } = string.Empty;

    /// <summary>
    /// Directory of the WPK package this row belongs to (IDX base/hot overlay).
    /// Mirrors the dynamic ``_alt_dir`` attribute in the Python reader.
    /// </summary>
    public string? AltDir { get; set; }

    public override string ToString() =>
        $"NpkIndex(offset=0x{FileOffset:X}, length={FileLength}, orig_length={FileOriginalLength}, " +
        $"compression={ZipFlag}, encryption={EncryptFlag})";
}

/// <summary>
/// A fully materialized NPK file entry (class_types.py NPKEntry), including actual data.
/// </summary>
public sealed class NpkEntry : NpkIndex
{
    private string? _extension;
    private string _sourceExtension = string.Empty;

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
        Data = [];
        SourceData = null;
        RawData = null;
        PayloadData = null;
        DataReleased = true;
    }

    public NpkEntryDataFlags DataFlags { get; set; } = NpkEntryDataFlags.None;

    public NpkEntryState State { get; set; } = NpkEntryState.Unloaded;

    /// <summary>Layers unwrapped during load (NONE / LZ4_LIKE / ROTOR / NXS3).</summary>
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
    public string Category { get; set; } = NpkEntryFileCategories.Other;

    // ----- WPK/IDX extras (class_types.py WPKExtra) -----
    public bool NoneHeaderStripped { get; set; }
    public bool EnonHeaderStripped { get; set; }
    public bool IsSlotFile { get; set; }
    public string SourceMode { get; set; } = string.Empty;
    public bool Stage1Decoded { get; set; }
    public int? Stage1Tag { get; set; }
    public byte[]? RawData { get; set; }
    public byte[]? PayloadData { get; set; }
    public bool DtszUnpacked { get; set; }
    public bool CoblUnpacked { get; set; }
    public bool Stage1SkipHeaderDecode { get; set; }
    public string? PayloadWindowSource { get; set; }

    public string Name => Filename;

    public string Basename => Path.GetFileName(Name);

    public string Extension
    {
        get => _extension ?? Path.GetExtension(Name).TrimStart('.');
        set => _extension = value;
    }

    public bool IsCompressed => ZipFlag.Value != CompressionType.None;

    public bool IsEncrypted => EncryptFlag.Value != DecryptionType.None;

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
        $"NpkEntry(filename='{Filename}', length={FileLength}, compression={ZipFlag}, encryption={EncryptFlag})";
}
