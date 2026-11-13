using System.Buffers.Binary;

namespace NeoXtractor.Core.Images;

/// <summary>
/// ETC2A1 (punch-through alpha) decoder, ported line-by-line from
/// texture2ddecoder's etc.cpp (MIT). Unlike bcdec, the reference decoder
/// keeps the RGB values of punch-through (alpha=0) texels, so using the
/// generic ETC2A1 decoder would lose that data. Output is BGRA8888.
/// </summary>
public static class Etc2A1Decoder
{
    private static readonly byte[] WriteOrderTable = [0, 4, 8, 12, 1, 5, 9, 13, 2, 6, 10, 14, 3, 7, 11, 15];
    private static readonly byte[] Etc2DistanceTable = [3, 6, 11, 16, 23, 32, 41, 64];
    private static readonly byte[][] Etc1SubblockTable =
    [
        [0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 1, 1, 1, 1],
        [0, 0, 1, 1, 0, 0, 1, 1, 0, 0, 1, 1, 0, 0, 1, 1],
    ];
    private static readonly byte[][][] Etc2AModifierTable =
    [
        [[0, 8], [0, 17], [0, 29], [0, 42], [0, 60], [0, 80], [0, 106], [0, 183]],
        [[2, 8], [5, 17], [9, 29], [13, 42], [18, 60], [24, 80], [33, 106], [47, 183]],
    ];

    private static byte Clamp(int n) => n < 0 ? (byte)0 : n > 255 ? (byte)255 : (byte)n;

    private static uint Color(byte r, byte g, byte b, byte a) =>
        b | ((uint)g << 8) | ((uint)r << 16) | ((uint)a << 24);

    private static uint ApplyColor(byte[] c, int m) =>
        Color(Clamp(c[0] + m), Clamp(c[1] + m), Clamp(c[2] + m), 255);

    private static uint ApplyColorAlpha(byte[] c, int m, bool transparent) =>
        Color(Clamp(c[0] + m), Clamp(c[1] + m), Clamp(c[2] + m), transparent ? (byte)0 : (byte)255);

    private static uint ApplyColorRaw(byte[] c) => Color(c[0], c[1], c[2], 255);

    private static void DecodeBlock(ReadOnlySpan<byte> data, uint[] outbuf)
    {
        var j = (uint)(data[6] << 8 | data[7]);
        var k = (uint)(data[4] << 8 | data[5]);
        var obaq = data[3] >> 1 & 1;
        var c = new byte[3][];
        for (var i = 0; i < 3; i++)
        {
            c[i] = new byte[3];
        }

        // diff bit == 1
        var r = (byte)(data[0] & 0xF8);
        var dr = (data[0] << 3 & 0x18) - (data[0] << 3 & 0x20);
        var g = (byte)(data[1] & 0xF8);
        var dg = (data[1] << 3 & 0x18) - (data[1] << 3 & 0x20);
        var b = (byte)(data[2] & 0xF8);
        var db = (data[2] << 3 & 0x18) - (data[2] << 3 & 0x20);

        if (r + dr < 0 || r + dr > 255)
        {
            // T mode
            c[0][0] = (byte)((data[0] << 3 & 0xC0) | (data[0] << 4 & 0x30) | (data[0] >> 1 & 0x0C) | (data[0] & 3));
            c[0][1] = (byte)((data[1] & 0xF0) | (data[1] >> 4));
            c[0][2] = (byte)((data[1] & 0x0F) | (data[1] << 4));
            c[1][0] = (byte)((data[2] & 0xF0) | (data[2] >> 4));
            c[1][1] = (byte)((data[2] & 0x0F) | (data[2] << 4));
            c[1][2] = (byte)((data[3] & 0xF0) | (data[3] >> 4));
            var d = Etc2DistanceTable[(data[3] >> 1 & 6) | (data[3] & 1)];
            var colorSet = new uint[]
            {
                ApplyColorRaw(c[0]), ApplyColor(c[1], d), ApplyColorRaw(c[1]), ApplyColor(c[1], -d),
            };
            k <<= 1;
            for (var i = 0; i < 16; i++, j >>= 1, k >>= 1)
            {
                var index = (int)((k & 2) | (j & 1));
                var pixel = colorSet[index];
                if (obaq == 0 && index == 2)
                {
                    pixel &= 0x00FFFFFF; // TRANSPARENT_MASK: clear alpha byte
                }
                outbuf[WriteOrderTable[i]] = pixel;
            }
        }
        else if (g + dg < 0 || g + dg > 255)
        {
            // H mode
            c[0][0] = (byte)((data[0] << 1 & 0xF0) | (data[0] >> 3 & 0x0F));
            c[0][1] = (byte)((data[0] << 5 & 0xE0) | (data[1] & 0x10));
            c[0][1] |= (byte)(c[0][1] >> 4);
            c[0][2] = (byte)((data[1] & 8) | (data[1] << 1 & 6) | (data[2] >> 7));
            c[0][2] |= (byte)(c[0][2] << 4);
            c[1][0] = (byte)((data[2] << 1 & 0xF0) | (data[2] >> 3 & 0x0F));
            c[1][1] = (byte)((data[2] << 5 & 0xE0) | (data[3] >> 3 & 0x10));
            c[1][1] |= (byte)(c[1][1] >> 4);
            c[1][2] = (byte)((data[3] << 1 & 0xF0) | (data[3] >> 3 & 0x0F));
            var d = (byte)((data[3] & 4) | (data[3] << 1 & 2));
            if (c[0][0] > c[1][0] ||
                (c[0][0] == c[1][0] && (c[0][1] > c[1][1] ||
                                        (c[0][1] == c[1][1] && c[0][2] >= c[1][2]))))
            {
                d++;
            }
            d = Etc2DistanceTable[d];
            var colorSet = new uint[]
            {
                ApplyColor(c[0], d), ApplyColor(c[0], -d), ApplyColor(c[1], d), ApplyColor(c[1], -d),
            };
            k <<= 1;
            for (var i = 0; i < 16; i++, j >>= 1, k >>= 1)
            {
                var index = (int)((k & 2) | (j & 1));
                var pixel = colorSet[index];
                if (obaq == 0 && index == 2)
                {
                    pixel &= 0x00FFFFFF;
                }
                outbuf[WriteOrderTable[i]] = pixel;
            }
        }
        else if (b + db < 0 || b + db > 255)
        {
            // planar
            c[0][0] = (byte)((data[0] << 1 & 0xFC) | (data[0] >> 5 & 3));
            c[0][1] = (byte)((data[0] << 7 & 0x80) | (data[1] & 0x7E) | (data[0] & 1));
            c[0][2] = (byte)((data[1] << 7 & 0x80) | (data[2] << 2 & 0x60) | (data[2] << 3 & 0x18) | (data[3] >> 5 & 4));
            c[0][2] |= (byte)(c[0][2] >> 6);
            c[1][0] = (byte)((data[3] << 1 & 0xF8) | (data[3] << 2 & 4) | (data[3] >> 5 & 3));
            c[1][1] = (byte)((data[4] & 0xFE) | (data[4] >> 7));
            c[1][2] = (byte)((data[4] << 7 & 0x80) | (data[5] >> 1 & 0x7C));
            c[1][2] |= (byte)(c[1][2] >> 6);
            c[2][0] = (byte)((data[5] << 5 & 0xE0) | (data[6] >> 3 & 0x1C) | (data[5] >> 1 & 3));
            c[2][1] = (byte)((data[6] << 3 & 0xF8) | (data[7] >> 5 & 6) | (data[6] >> 4 & 1));
            c[2][2] = (byte)(data[7] << 2 | (data[7] >> 4 & 3));
            for (int y = 0, i = 0; y < 4; y++)
            {
                for (var x = 0; x < 4; x++, i++)
                {
                    var pr = Clamp((x * (c[1][0] - c[0][0]) + y * (c[2][0] - c[0][0]) + 4 * c[0][0] + 2) >> 2);
                    var pg = Clamp((x * (c[1][1] - c[0][1]) + y * (c[2][1] - c[0][1]) + 4 * c[0][1] + 2) >> 2);
                    var pb = Clamp((x * (c[1][2] - c[0][2]) + y * (c[2][2] - c[0][2]) + 4 * c[0][2] + 2) >> 2);
                    outbuf[i] = Color(pr, pg, pb, 255);
                }
            }
        }
        else
        {
            // differential
            var code = new[] { (byte)(data[3] >> 5), (byte)(data[3] >> 2 & 7) };
            var table = Etc1SubblockTable[data[3] & 1];
            c[0][0] = (byte)(r | (r >> 5));
            c[0][1] = (byte)(g | (g >> 5));
            c[0][2] = (byte)(b | (b >> 5));
            c[1][0] = (byte)(r + dr);
            c[1][1] = (byte)(g + dg);
            c[1][2] = (byte)(b + db);
            c[1][0] |= (byte)(c[1][0] >> 5);
            c[1][1] |= (byte)(c[1][1] >> 5);
            c[1][2] |= (byte)(c[1][2] >> 5);
            for (var i = 0; i < 16; i++, j >>= 1, k >>= 1)
            {
                var s = table[i];
                var m = Etc2AModifierTable[obaq][code[s]][j & 1];
                outbuf[WriteOrderTable[i]] = ApplyColorAlpha(c[s], (k & 1) != 0 ? -m : m,
                    obaq == 0 && (k & 1) != 0 && (j & 1) == 0);
            }
        }
    }

    /// <summary>Decode an ETC2A1 payload. Returns BGRA8888 bytes.</summary>
    public static byte[] Decode(byte[] data, int width, int height)
    {
        var numBlocksX = (width + 3) / 4;
        var numBlocksY = (height + 3) / 4;
        var image = new uint[width * height];
        var buffer = new uint[16];
        var offset = 0;
        for (var by = 0; by < numBlocksY; by++)
        {
            for (var bx = 0; bx < numBlocksX; bx++, offset += 8)
            {
                if (offset + 8 > data.Length)
                {
                    return ToBytes(image);
                }
                DecodeBlock(data.AsSpan(offset, 8), buffer);
                var x0 = bx * 4;
                for (var row = 0; row < 4; row++)
                {
                    var y = by * 4 + row;
                    if (y >= height)
                    {
                        break;
                    }
                    for (var column = 0; column < 4; column++)
                    {
                        if (x0 + column >= width)
                        {
                            break;
                        }
                        image[y * width + x0 + column] = buffer[row * 4 + column];
                    }
                }
            }
        }
        return ToBytes(image);
    }

    private static byte[] ToBytes(uint[] image)
    {
        var output = new byte[image.Length * 4];
        for (var i = 0; i < image.Length; i++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(i * 4, 4), image[i]);
        }
        return output;
    }
}
