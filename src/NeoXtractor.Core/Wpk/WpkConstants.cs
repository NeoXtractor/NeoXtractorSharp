namespace NeoXtractor.Core.Wpk;

/// <summary>Shared constants for IDX/WPK readers (core/wpk/constants.py).</summary>
public static class WpkConstants
{
    public const int IdxHeadSize = 0x20;
    public const int IdxRecSize = 0x24;
    public const int IdxRecSizeCompact = 0x1C;

    public static ReadOnlySpan<byte> WpkMagic => "FKPW"u8;
    public static ReadOnlySpan<byte> EmbeddedMagic => "1DPW"u8;
    public static ReadOnlySpan<byte> IdxMagic => "SKPW"u8;

    public const int MinEmbeddedHeaderSize = 0x30;
}
