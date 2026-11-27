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
