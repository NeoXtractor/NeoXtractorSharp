using System.Buffers.Binary;
using System.Numerics;

namespace NeoXtractor.Plugin.EggyParty.Npk;

internal static partial class EggyPartyCipher
{
    private static readonly uint[] ForwardSbox = InvertSbox();

    // XN uses the mode-3 cipher tables and word transform, with a 32-byte key.
    internal static void ExpandScriptDecryptionKey(ReadOnlySpan<byte> key, Span<uint> schedule)
    {
        const int wordsPerKey = 8;
        const int rounds = 14;
        Span<uint> words = stackalloc uint[(rounds + 1) * 4];
        for (var i = 0; i < wordsPerKey; i++)
        {
            words[i] = N(BinaryPrimitives.ReadUInt32LittleEndian(key[(i * 4)..]));
        }

        uint roundConstant = 1;
        for (var i = wordsPerKey; i < words.Length; i++)
        {
            var previous = words[i - 1];
            if (i % wordsPerKey == 0)
            {
                previous = Substitute(BitOperations.RotateLeft(previous, 8)) ^ (roundConstant << 24);
                roundConstant <<= 1;
            }
            else if (i % wordsPerKey == 4)
            {
                previous = Substitute(previous);
            }
            words[i] = words[i - wordsPerKey] ^ previous;
        }

        for (var round = 0; round <= rounds; round++)
        {
            words.Slice((rounds - round) * 4, 4).CopyTo(schedule[(round * 4)..]);
        }
        for (var i = 4; i < rounds * 4; i++)
        {
            var word = schedule[i];
            schedule[i] = EggyPartyTables.AesDecT1[ForwardSbox[word >> 24]]
                ^ EggyPartyTables.AesDecT2[ForwardSbox[(word >> 16) & 255]]
                ^ EggyPartyTables.AesDecT3[ForwardSbox[(word >> 8) & 255]]
                ^ EggyPartyTables.AesDecT0[ForwardSbox[word & 255]];
        }
        schedule[60] = rounds;
    }

    private static uint Substitute(uint value) =>
        (ForwardSbox[value >> 24] << 24)
        | (ForwardSbox[(value >> 16) & 255] << 16)
        | (ForwardSbox[(value >> 8) & 255] << 8)
        | ForwardSbox[value & 255];

    private static uint[] InvertSbox()
    {
        var forward = new uint[256];
        for (uint i = 0; i < forward.Length; i++)
        {
            forward[EggyPartyTables.AesInvSbox[i]] = i;
        }
        return forward;
    }
}
