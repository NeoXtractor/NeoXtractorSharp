namespace NeoXtractor.Core.Npk;

/// <summary>NPK container file types (core/npk/enums.py).</summary>
public enum NpkFileType : byte
{
    Nxpk = 0,
    Expk = 1,
}

/// <summary>Compression types used in NPK files. Values may be raw flags not present here.</summary>
public readonly record struct CompressionType
{
    public const ushort None = 0;
    public const ushort Zlib = 1;
    public const ushort Lz4 = 2;
    public const ushort Zstandard = 3;

    public ushort Value { get; }

    public CompressionType(ushort value) => Value = value;

    public override string ToString() => Value switch
    {
        None => "NONE",
        Zlib => "ZLIB",
        Lz4 => "LZ4",
        Zstandard => "ZSTANDARD",
        _ => $"UNKNOWN({Value})",
    };
}

/// <summary>Entry-data encryption flags. Values may be raw flags not present here.</summary>
public readonly record struct DecryptionType
{
    public const ushort None = 0;
    public const ushort BasicXor = 1;
    public const ushort AdvancedXor = 2;
    public const ushort IncrementalXor = 4;

    public ushort Value { get; }

    public DecryptionType(ushort value) => Value = value;

    public override string ToString() => Value switch
    {
        None => "NONE",
        BasicXor => "BASIC_XOR",
        AdvancedXor => "ADVANCED_XOR",
        IncrementalXor => "INCREMENTAL_XOR",
        _ => $"UNKNOWN({Value})",
    };
}

/// <summary>Entry categories (core/npk/enums.py NPKEntryFileCategories).</summary>
public static class NpkEntryFileCategories
{
    public const string Mesh = "Mesh";
    public const string Texture = "Texture";
    public const string Character = "Character";
    public const string Bank = "Bank";
    public const string Skin = "Skin";
    public const string Xml = "NeoX XML";
    public const string Csb = "Cocos2D UI";
    public const string Other = "Other";
}

/// <summary>Flags for NPK entry data (class_types.py NPKEntryDataFlags).</summary>
[Flags]
public enum NpkEntryDataFlags
{
    None = 0,
    Text = 1,
    Nxs3Packed = 2,
    RotorPacked = 4,
    Encrypted = 8,
    Error = 16,
}

/// <summary>Entry load state (class_types.py State).</summary>
[Flags]
public enum NpkEntryState
{
    Unloaded = 0,
    Cached = 1,
    PrimaryLoad = 2,
    SecondaryLoad = 4,
}
