using System.Buffers.Binary;
using System.IO.Hashing;

namespace NeoXtractor.Core.Hashing;

/// <summary>
/// xxHash32 helpers for NeoX path keys (id5mapping/wwise/hashes.py).
/// The game uses seed 163 for vfs path keys.
/// </summary>
public static class XxHash
{
    /// <summary>xxHash32 of a byte span with an arbitrary seed.</summary>
    public static uint Hash32(ReadOnlySpan<byte> data, uint seed = 0) =>
        XxHash32.HashToUInt32(data, unchecked((int)seed));

    /// <summary>xxHash32 of a little-endian u32 key.</summary>
    internal static uint Key(uint key, uint seed)
    {
        Span<byte> buffer = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(buffer, key);
        return Hash32(buffer, seed);
    }
}
