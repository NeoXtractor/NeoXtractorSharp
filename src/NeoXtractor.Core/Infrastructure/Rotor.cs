namespace NeoXtractor.Core.Infrastructure;

/// <summary>
/// Rotor-based symmetric encryption/decryption, ported from core/rotor.py.
/// </summary>
public sealed class Rotor
{
    private const int Size = 256;

    private readonly int _nRotors;
    private readonly string _key;
    private (uint[][] E, uint[][] D)? _rotors;
    private int[]? _basePositions;
    private int[]? _encryptPositions;
    private int[]? _decryptPositions;

    public Rotor(string key, int nRotors = 6)
    {
        _key = key;
        _nRotors = nRotors;
    }

    public byte[] Encrypt(ReadOnlySpan<byte> buffer)
    {
        _encryptPositions = null;
        return CryptMore(buffer, decrypt: false);
    }

    public byte[] Decrypt(ReadOnlySpan<byte> buffer)
    {
        _decryptPositions = null;
        return CryptMore(buffer, decrypt: true);
    }

    private byte[] CryptMore(ReadOnlySpan<byte> buffer, bool decrypt)
    {
        var (rotors, positions) = GetRotors(decrypt);
        var nr = _nRotors;
        var output = new byte[buffer.Length];
        Span<int> pos = stackalloc int[nr];
        for (var i = 0; i < nr; i++)
        {
            pos[i] = positions[i];
        }

        for (var index = 0; index < buffer.Length; index++)
        {
            var c = buffer[index];
            if (decrypt)
            {
                for (var i = nr - 1; i >= 0; i--)
                {
                    c = (byte)(pos[i] ^ rotors[i][c]);
                }
            }
            else
            {
                for (var i = 0; i < nr; i++)
                {
                    c = (byte)rotors[i][c ^ pos[i]];
                }
            }

            output[index] = c;

            var pnew = 0;
            for (var i = 0; i < nr; i++)
            {
                pnew = ((pos[i] + (pnew >= Size ? 1 : 0)) & 0xFF) + (int)rotors[i][Size];
                pos[i] = pnew % Size;
            }
        }

        // Keep evolved positions for the same direction, matching the Python behaviour.
        for (var i = 0; i < nr; i++)
        {
            positions[i] = pos[i];
        }

        return output;
    }

    private (uint[][] Rotors, int[] Positions) GetRotors(bool decrypt)
    {
        if (_rotors is null)
        {
            var rand = RandomFunc(_key);
            var positions = new int[_nRotors];
            var e = new uint[_nRotors][];
            var d = new uint[_nRotors][];
            for (var i = 0; i < _nRotors; i++)
            {
                var n = Size;
                positions[i] = rand(n);
                var erotor = new uint[n + 1];
                var drotor = new uint[n + 1];
                for (var j = 0; j <= n; j++)
                {
                    erotor[j] = (uint)j;
                    drotor[j] = (uint)j;
                }
                var increment = (uint)(1 + 2 * rand(n / 2));
                drotor[n] = increment;
                erotor[n] = increment;

                while (n > 1)
                {
                    var r = rand(n);
                    n -= 1;
                    var er = erotor[r];
                    erotor[r] = erotor[n];
                    erotor[n] = er;
                    drotor[er] = (uint)n;
                }
                drotor[erotor[0]] = 0;
                e[i] = erotor;
                d[i] = drotor;
            }

            _rotors = (e, d);
            _basePositions = positions;
        }

        var stored = decrypt ? _decryptPositions : _encryptPositions;
        if (stored is null)
        {
            stored = (int[])_basePositions!.Clone();
            if (decrypt)
            {
                _decryptPositions = stored;
            }
            else
            {
                _encryptPositions = stored;
            }
        }

        return (decrypt ? _rotors.Value.D : _rotors.Value.E, stored);
    }

    private static Func<int, int> RandomFunc(string key)
    {
        const int mask = 0xFFFF;
        int x = 995, y = 576, z = 767;
        foreach (var c in key)
        {
            x = ((x << 3 | x >> 13) + c) & mask;
            y = ((y << 3 | y >> 13) ^ c) & mask;
            z = ((z << 3 | z >> 13) - c) & mask;
        }

        const int maxPos = mask >> 1;
        const int fullMask = mask + 1;
        if (x > maxPos)
        {
            x -= fullMask;
        }
        if (y > maxPos)
        {
            y -= fullMask;
        }
        if (z > maxPos)
        {
            z -= fullMask;
        }

        y |= 1;

        x = 171 * (x % 177) - 2 * (x / 177);
        y = 172 * (y % 176) - 35 * (y / 176);
        z = 170 * (z % 178) - 63 * (z / 178);
        if (x < 0)
        {
            x += 30269;
        }
        if (y < 0)
        {
            y += 30307;
        }
        if (z < 0)
        {
            z += 30323;
        }

        var seed = (x, y, z);
        return n =>
        {
            var (sx, sy, sz) = seed;
            seed = ((171 * sx) % 30269, (172 * sy) % 30307, (170 * sz) % 30323);
            return (int)((int)((sx / 30269.0 + sy / 30307.0 + sz / 30323.0) * n) % n);
        };
    }
}
