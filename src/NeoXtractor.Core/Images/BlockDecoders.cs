using System.Buffers.Binary;

namespace NeoXtractor.Core.Images;

/// <summary>
/// BC1/BC3/BC4 decoders matching texture2ddecoder (Perfare's Texture2DDecoder)
/// bit-for-bit. AssetRipper.TextureDecoder uses bcdec's rounded colour
/// conversion, which differs by 1/255 on some channels; these formats are
/// therefore decoded here with the original bit-replication + floor formulas.
/// Output is BGRA8888 for parity with the Python package.
/// </summary>
public static class BlockDecoders
{
    private static (byte R, byte G, byte B) Unpack565(ushort c)
    {
        var r = (c >> 11) & 31;
        var g = (c >> 5) & 63;
        var b = c & 31;
        return ((byte)((r << 3) | (r >> 2)),
                (byte)((g << 2) | (g >> 4)),
                (byte)((b << 3) | (b >> 2)));
    }

    private static (byte R, byte G, byte B) Mix(
        (byte R, byte G, byte B) a, (byte R, byte G, byte B) b, int numA, int den)
    {
        var numB = den - numA;
        return ((byte)((numA * a.R + numB * b.R) / den),
                (byte)((numA * a.G + numB * b.G) / den),
                (byte)((numA * a.B + numB * b.B) / den));
    }

    private static byte[] AlphaPalette(byte a0, byte a1)
    {
        var palette = new byte[8];
        palette[0] = a0;
        palette[1] = a1;
        if (a0 > a1)
        {
            for (var i = 1; i < 7; i++)
            {
                palette[i + 1] = (byte)(((7 - i) * a0 + i * a1) / 7);
            }
        }
        else
        {
            for (var i = 1; i < 5; i++)
            {
                palette[i + 1] = (byte)(((5 - i) * a0 + i * a1) / 5);
            }
            palette[6] = 0;
            palette[7] = 255;
        }
        return palette;
    }

    private static ulong Read48(ReadOnlySpan<byte> data) =>
        data[0] | ((ulong)data[1] << 8) | ((ulong)data[2] << 16) |
        ((ulong)data[3] << 24) | ((ulong)data[4] << 32) | ((ulong)data[5] << 40);

    private static void WritePixel(byte[] output, int width, int height, int x, int y,
        byte r, byte g, byte b, byte a)
    {
        if (x < 0 || x >= width || y < 0 || y >= height)
        {
            return;
        }
        var dst = (y * width + x) * 4;
        output[dst] = b;
        output[dst + 1] = g;
        output[dst + 2] = r;
        output[dst + 3] = a;
    }

    /// <summary>BC1 (DXT1). All pixels are opaque, including the c0&lt;=c1 black index.</summary>
    public static byte[] DecodeBc1(byte[] data, int width, int height)
    {
        var output = new byte[width * height * 4];
        var blocksX = (width + 3) / 4;
        var blocksY = (height + 3) / 4;
        var offset = 0;

        for (var by = 0; by < blocksY; by++)
        {
            for (var bx = 0; bx < blocksX; bx++)
            {
                if (offset + 8 > data.Length)
                {
                    return output;
                }
                var c0 = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(offset, 2));
                var c1 = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(offset + 2, 2));
                var bits = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset + 4, 4));
                offset += 8;

                var p0 = Unpack565(c0);
                var p1 = Unpack565(c1);
                (byte R, byte G, byte B)[] palette;
                if (c0 > c1)
                {
                    palette = [p0, p1, Mix(p0, p1, 2, 3), Mix(p0, p1, 1, 3)];
                }
                else
                {
                    palette = [p0, p1, Mix(p0, p1, 1, 2), (0, 0, 0)];
                }

                for (var i = 0; i < 16; i++)
                {
                    var idx = (int)((bits >> (2 * i)) & 3);
                    var x = bx * 4 + i % 4;
                    var y = by * 4 + i / 4;
                    WritePixel(output, width, height, x, y,
                        palette[idx].R, palette[idx].G, palette[idx].B, 255);
                }
            }
        }
        return output;
    }

    private static ((byte R, byte G, byte B)[] Palette, uint ColorBits) ReadColorBlock(byte[] data, int offset)
    {
        var c0 = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(offset + 8, 2));
        var c1 = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(offset + 10, 2));
        var bits = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset + 12, 4));
        var p0 = Unpack565(c0);
        var p1 = Unpack565(c1);
        (byte R, byte G, byte B)[] palette = c0 > c1
            ? [p0, p1, Mix(p0, p1, 2, 3), Mix(p0, p1, 1, 3)]
            : [p0, p1, Mix(p0, p1, 1, 2), (0, 0, 0)];
        return (palette, bits);
    }

    /// <summary>BC3 (DXT5): 8-byte alpha block + 8-byte colour block.</summary>
    public static byte[] DecodeBc3(byte[] data, int width, int height)
    {
        var output = new byte[width * height * 4];
        var blocksX = (width + 3) / 4;
        var blocksY = (height + 3) / 4;
        var offset = 0;

        for (var by = 0; by < blocksY; by++)
        {
            for (var bx = 0; bx < blocksX; bx++)
            {
                if (offset + 16 > data.Length)
                {
                    return output;
                }
                var alpha = AlphaPalette(data[offset], data[offset + 1]);
                var alphaBits = Read48(data.AsSpan(offset + 2, 6));
                var (palette, colorBits) = ReadColorBlock(data, offset);
                offset += 16;

                for (var i = 0; i < 16; i++)
                {
                    var color = palette[(int)((colorBits >> (2 * i)) & 3)];
                    var alphaValue = alpha[(int)((alphaBits >> (3 * i)) & 7)];
                    var x = bx * 4 + i % 4;
                    var y = by * 4 + i / 4;
                    WritePixel(output, width, height, x, y,
                        color.R, color.G, color.B, alphaValue);
                }
            }
        }
        return output;
    }

    /// <summary>
    /// BC4: single-channel block. texture2ddecoder writes the value into the
    /// red slot of a BGRA pixel (G and B stay zero).
    /// </summary>
    public static byte[] DecodeBc4(byte[] data, int width, int height)
    {
        var output = new byte[width * height * 4];
        var blocksX = (width + 3) / 4;
        var blocksY = (height + 3) / 4;
        var offset = 0;

        for (var by = 0; by < blocksY; by++)
        {
            for (var bx = 0; bx < blocksX; bx++)
            {
                if (offset + 8 > data.Length)
                {
                    return output;
                }
                var alpha = AlphaPalette(data[offset], data[offset + 1]);
                var bits = Read48(data.AsSpan(offset + 2, 6));
                offset += 8;

                for (var i = 0; i < 16; i++)
                {
                    var value = alpha[(int)((bits >> (3 * i)) & 7)];
                    var x = bx * 4 + i % 4;
                    var y = by * 4 + i / 4;
                    if (x < width && y < height)
                    {
                        var dst = (y * width + x) * 4;
                        output[dst] = 0;
                        output[dst + 1] = 0;
                        output[dst + 2] = value;
                        output[dst + 3] = 255;
                    }
                }
            }
        }
        return output;
    }
}
