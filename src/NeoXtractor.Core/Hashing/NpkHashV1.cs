namespace NeoXtractor.Core.Hashing;

/// <summary>
/// Default NeoX NPK filename hashing algorithm (npkhash_v1.py),
/// reimplemented by aexadev on 22/06/25.
/// </summary>
public static class NpkHashV1
{
    private const uint Mask32 = 0xFFFFFFFF;

    public static uint MeshHash(string text)
    {
        // Python uses text.encode("ascii", "ignore"): non-ASCII characters are dropped.
        var raw = System.Text.Encoding.ASCII.GetBytes(
            string.Concat(text.Where(c => c <= 0x7F)));
        var length = (raw.Length + 3) >> 2;
        var padded = new byte[length * 4];
        raw.CopyTo(padded, 0);

        var data = new uint[length + 2];
        for (var i = 0; i < length; i++)
        {
            data[i] = BitConverter.ToUInt32(padded, i * 4);
        }
        data[length] = 0x9BE74448;
        data[length + 1] = 0x66F42C48;

        uint hash = 0xF4FA8928;
        uint state = 0x37A8470E;
        uint tweak = 0x7758B42B;

        foreach (var chunk in data)
        {
            uint e = 0x267B0B11;
            hash = (hash << 1) | (hash >> 31);
            e ^= hash;

            var a = chunk & Mask32;
            state ^= a;
            tweak ^= a;

            var b = ((e + tweak) | 0x02040801u) & 0xBFEF7FDFu;
            var f = (ulong)b * state;
            a = (uint)(f & Mask32);
            b = (uint)(f >> 32);
            if (b != 0)
            {
                a = (a + 1) & Mask32;
            }

            f = (ulong)a + b;
            a = (uint)(f & Mask32);
            var g = (uint)(f >> 32);
            if (g != 0)
            {
                a = (a + 1) & Mask32;
            }

            b = ((e + state) | 0x00804021u) & 0x7DFEFBFFu;
            state = a;
            f = (ulong)tweak * b;
            a = (uint)(f & Mask32);
            b = (uint)(f >> 32);

            f = (ulong)b + b;
            b = (uint)(f & Mask32);
            g = (uint)(f >> 32);
            if (g != 0)
            {
                a = (a + 1) & Mask32;
            }

            f = (ulong)a + b;
            a = (uint)(f & Mask32);
            g = (uint)(f >> 32);
            if (g != 0)
            {
                a = (a + 2) & Mask32;
            }

            tweak = a;
        }

        return state ^ tweak;
    }
}
