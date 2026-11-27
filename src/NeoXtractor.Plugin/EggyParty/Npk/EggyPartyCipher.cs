using System.Buffers.Binary;

namespace NeoXtractor.Plugin.EggyParty.Npk;

/// <summary>
/// EggyParty indice_encrypt=3 mode-3 decryption, ported from core/npk/eggyparty_codes.py.
/// Table data lives in the generated EggyPartyTables.g.cs file.
/// </summary>
internal static partial class EggyPartyCipher
{
    private const uint Mask = 0xFFFFFFFF;

    /// <summary>NeoX Transform: custom byte-swap mask (rot8 ^ mask).</summary>
    private static uint N(uint v, uint r = 0)
    {
        var rk = (v >> 8 | v << 24) & Mask;
        return rk ^ r ^ ((rk ^ ((v << 8 | v >> 24) & Mask)) & 0xFF00FF);
    }

    internal static void DecryptBlock(ReadOnlySpan<byte> block, Span<byte> output, ReadOnlySpan<uint> k)
    {
        var t0 = EggyPartyTables.AesDecT0;
        var t1 = EggyPartyTables.AesDecT1;
        var t2 = EggyPartyTables.AesDecT2;
        var t3 = EggyPartyTables.AesDecT3;
        var s = EggyPartyTables.AesInvSbox;

        Span<uint> x = stackalloc uint[4];
        for (var i = 0; i < 4; i++)
        {
            x[i] = BinaryPrimitives.ReadUInt32LittleEndian(block[(i * 4)..]);
        }

        Span<uint> st = [N(x[0], k[0]), N(x[1], k[1]), N(x[2], k[2]), N(x[3], k[3])];

        // Initial state mapping: a=v17, b=v18, c=v19, d=v21
        var a = (k[4] ^ t0[st[1] & 255] ^ t1[st[0] >> 24] ^ t2[st[3] >> 16 & 255] ^ t3[st[2] >> 8 & 255]) & Mask;
        var b = (k[5] ^ t0[st[2] & 255] ^ t1[st[1] >> 24] ^ t3[st[3] >> 8 & 255] ^ t2[st[0] >> 16 & 255]) & Mask;
        var c = (k[6] ^ t0[st[3] & 255] ^ t1[st[2] >> 24] ^ t3[st[0] >> 8 & 255] ^ t2[st[1] >> 16 & 255]) & Mask;
        var d = (k[7] ^ t0[st[0] & 255] ^ t1[st[3] >> 24] ^ t2[st[2] >> 16 & 255] ^ t3[st[1] >> 8 & 255]) & Mask;

        var j = 8;
        for (var round = 0; round < (k[60] >> 1) - 1; round++)
        {
            var w = (k[j + 3] ^ t0[a & 255] ^ t1[d >> 24] ^ t2[c >> 16 & 255] ^ t3[b >> 8 & 255]) & Mask;
            var xx = (k[j + 2] ^ t0[d & 255] ^ t1[c >> 24] ^ t2[b >> 16 & 255] ^ t3[a >> 8 & 255]) & Mask;
            var y = (k[j + 1] ^ t0[c & 255] ^ t1[b >> 24] ^ t3[d >> 8 & 255] ^ t2[a >> 16 & 255]) & Mask;
            var z = (k[j + 0] ^ t0[b & 255] ^ t1[a >> 24] ^ t2[d >> 16 & 255] ^ t3[c >> 8 & 255]) & Mask;

            var na = (k[j + 4] ^ t0[y & 255] ^ t1[z >> 24] ^ t2[w >> 16 & 255] ^ t3[xx >> 8 & 255]) & Mask;
            var nb = (k[j + 5] ^ t0[xx & 255] ^ t1[y >> 24] ^ t3[w >> 8 & 255] ^ t2[z >> 16 & 255]) & Mask;
            var nc = (k[j + 6] ^ t0[w & 255] ^ t1[xx >> 24] ^ t2[y >> 16 & 255] ^ t3[z >> 8 & 255]) & Mask;
            var nd = (k[j + 7] ^ t0[z & 255] ^ t1[w >> 24] ^ t2[xx >> 16 & 255] ^ t3[y >> 8 & 255]) & Mask;

            a = na;
            b = nb;
            c = nc;
            d = nd;
            j += 8;
        }

        Span<uint> r =
        [
            (k[j] ^ s[b & 255] ^ (uint)(s[c >> 8 & 255] << 8) ^ (uint)(s[d >> 16 & 255] << 16) ^ (uint)(s[a >> 24 & 255] << 24)) & Mask,
            (k[j + 1] ^ s[c & 255] ^ (uint)(s[d >> 8 & 255] << 8) ^ (uint)(s[a >> 16 & 255] << 16) ^ (uint)(s[b >> 24 & 255] << 24)) & Mask,
            (k[j + 2] ^ s[d & 255] ^ (uint)(s[a >> 8 & 255] << 8) ^ (uint)(s[b >> 16 & 255] << 16) ^ (uint)(s[c >> 24 & 255] << 24)) & Mask,
            (k[j + 3] ^ s[a & 255] ^ (uint)(s[b >> 8 & 255] << 8) ^ (uint)(s[c >> 16 & 255] << 16) ^ (uint)(s[d >> 24 & 255] << 24)) & Mask,
        ];

        for (var i = 0; i < 4; i++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(output[(i * 4)..], N(r[i]));
        }
    }

    internal static readonly uint[] EggyPartyRoundKeys =
    [
        1466294906, 1460669224, 2458039086, 3599020919,
        687260292, 2570908058, 1885258245, 245923009,
        1693573352, 2982818590, 3915527071, 2130099908,
        448182585, 3577467894, 1487405185, 2543095131,
        909181480, 3482151631, 2375275383, 3476852186,
        4146422541, 4189874407, 1109309880, 1118789293,
        1149249532, 244911082, 3148009823, 11659029,
        2003874988, 1243163670, 3040598709, 3138598474,
        3914532381, 1030330554, 4280481443, 237563135,
        1147416806, 3560611495, 3259723289, 4043971164,
        2557374349, 813845727, 4047979994, 2489865706,
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
        10,
    ];

    // Alternate mode-3 key used by the Windows EggyParty samples.
    // Expanded from the second raw key in the Python reference.
    private static readonly uint[] AlternateEggyPartyRoundKeys =
    [
        4094850923, 2497917986, 39900930, 2329885178,
        1264912973, 3831885046, 1574803919, 1462268717,
        252762695, 2936071867, 3115873593, 183888610,
        3336237796, 2685418748, 381195138, 3008208859,
        2024611831, 1724567064, 3064508286, 2784300121,
        2192854106, 510120431, 3496108390, 324903719,
        1883457970, 2631114165, 3456479369, 3275735617,
        2024489903, 3968914439, 1389767996, 221934280,
        1663943377, 2486933416, 3192322363, 1609326580,
        3628815080, 4145436025, 712863379, 3786057423,
        3283104902, 789434900, 3417105379, 2069984743,
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
        10,
    ];

    internal static byte[]? DecryptIndex(ReadOnlySpan<byte> indexData, Func<byte[], bool> isValidIndex)
    {
        var buffer = indexData.ToArray();
        foreach (var key in new[] { EggyPartyRoundKeys, AlternateEggyPartyRoundKeys })
        {
            // Full blocks are encrypted. A trailing partial block stays unchanged.
            for (var offset = 0; offset + 16 <= buffer.Length; offset += 16)
            {
                DecryptBlock(indexData.Slice(offset, 16), buffer.AsSpan(offset, 16), key);
            }
            if (isValidIndex(buffer))
            {
                return buffer;
            }
        }
        return null;
    }
}
