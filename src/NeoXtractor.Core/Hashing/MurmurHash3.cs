using System.Buffers.Binary;
using System.Numerics;

namespace NeoXtractor.Core.Hashing;

public static class MurmurHash3
{
    private static uint MixBlock(uint block) =>
        unchecked(BitOperations.RotateLeft(block * 0xCC9E2D51u, 15) * 0x1B873593u);

    public static uint Hash32(ReadOnlySpan<byte> data, uint seed)
    {
        unchecked
        {
            var hash = seed;
            var remaining = data;
            while (remaining.Length >= sizeof(uint))
            {
                hash ^= MixBlock(BinaryPrimitives.ReadUInt32LittleEndian(remaining));
                hash = BitOperations.RotateLeft(hash, 13) * 5 + 0xE6546B64u;
                remaining = remaining[sizeof(uint)..];
            }

            uint tail = 0;
            for (var i = 0; i < remaining.Length; i++)
            {
                tail |= (uint)remaining[i] << (8 * i);
            }
            hash ^= MixBlock(tail);
            hash ^= (uint)data.Length;
            hash = (hash ^ (hash >> 16)) * 0x85EBCA6Bu;
            hash = (hash ^ (hash >> 13)) * 0xC2B2AE35u;
            return hash ^ (hash >> 16);
        }
    }
}
