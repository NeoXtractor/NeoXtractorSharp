using System.Buffers.Binary;

namespace NeoXtractor.Core.Images;

/// <summary>
/// PVRTC 4bpp/2bpp decoder, ported line-by-line from texture2ddecoder's
/// pvrtc.cpp (MIT) so that colour endpoints and interpolation match the
/// Python implementation exactly. Output is BGRA8888.
/// </summary>
public static class PvrtcDecoder
{
    private static readonly int[] StandardWeight = [0, 3, 5, 8];
    private static readonly int[] PunchThroughWeight = [0, 4, 4, 8];
    private static readonly int[][] InterpWeight4 =
    [
        [2, 2, 0], [1, 3, 0], [0, 4, 0], [0, 3, 1],
    ];
    private static readonly int[][] InterpWeightX2 =
    [
        [4, 4, 0], [3, 5, 0], [2, 6, 0], [1, 7, 0],
        [0, 8, 0], [0, 7, 1], [0, 6, 2], [0, 5, 3],
    ];
    private static readonly int[][] InterpWeightY2 =
    [
        [2, 2, 0], [1, 3, 0], [0, 4, 0], [0, 3, 1],
    ];

    private readonly record struct ColorInt(int R, int G, int B, int A);

    private readonly record struct TexelColor(byte R, byte G, byte B, byte A);

    private sealed class TexelInfo
    {
        public TexelColor A;
        public TexelColor B;
        public readonly int[] Weight = new int[32];
        public uint PunchThroughFlag;
    }

    private static long MortonIndex(long x, long y, long minDim)
    {
        long offset = 0, shift = 0;
        for (long mask = 1; mask < minDim; mask <<= 1, shift++)
        {
            offset |= ((y & mask) | ((x & mask) << 1)) << (int)shift;
        }
        offset |= ((x | y) >> (int)shift) << (int)(shift * 2);
        return offset;
    }

    private static void GetTexelColors(ReadOnlySpan<byte> data, TexelInfo info)
    {
        var ca = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(4, 2));
        var cb = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(6, 2));
        if ((ca & 0x8000) != 0)
        {
            info.A = new TexelColor(
                (byte)(ca >> 10 & 0x1F),
                (byte)(ca >> 5 & 0x1F),
                (byte)((ca & 0x1E) | (ca >> 4 & 1)),
                0x0F);
        }
        else
        {
            info.A = new TexelColor(
                (byte)((ca >> 7 & 0x1E) | (ca >> 11 & 1)),
                (byte)((ca >> 3 & 0x1E) | (ca >> 7 & 1)),
                (byte)((ca << 1 & 0x1C) | (ca >> 2 & 3)),
                (byte)(ca >> 11 & 0x0E));
        }

        if ((cb & 0x8000) != 0)
        {
            info.B = new TexelColor(
                (byte)(cb >> 10 & 0x1F),
                (byte)(cb >> 5 & 0x1F),
                (byte)(cb & 0x1F),
                0x0F);
        }
        else
        {
            info.B = new TexelColor(
                (byte)((cb >> 7 & 0x1E) | (cb >> 11 & 1)),
                (byte)((cb >> 3 & 0x1E) | (cb >> 7 & 1)),
                (byte)((cb << 1 & 0x1E) | (cb >> 3 & 1)),
                (byte)(cb >> 11 & 0x0E));
        }
    }

    private static void GetWeights4Bpp(ReadOnlySpan<byte> data, TexelInfo info)
    {
        info.PunchThroughFlag = 0;
        var modMode = data[4] & 1;
        var modBits = BinaryPrimitives.ReadUInt32LittleEndian(data[..4]);
        if (modMode != 0)
        {
            for (var i = 0; i < 16; i++, modBits >>= 2)
            {
                var value = (int)(modBits & 3);
                info.Weight[i] = PunchThroughWeight[value];
                if (value == 2)
                {
                    info.PunchThroughFlag |= 1u << i;
                }
            }
        }
        else
        {
            for (var i = 0; i < 16; i++, modBits >>= 2)
            {
                info.Weight[i] = StandardWeight[(int)(modBits & 3)];
            }
        }
    }

    private static void GetWeights2Bpp(ReadOnlySpan<byte> data, TexelInfo info)
    {
        info.PunchThroughFlag = 0;
        var modMode = data[4] & 1;
        var modBits = BinaryPrimitives.ReadUInt32LittleEndian(data[..4]);
        if (modMode != 0)
        {
            var fillFlag = (data[0] & 1) != 0 ? ((data[2] & 0x10) != 0 ? -1 : -2) : -3;
            int y = 0, i = 1;
            while (y < 4)
            {
                for (var x = 0; x < 4; x++, i += 2)
                {
                    info.Weight[i] = fillFlag;
                }
                y++;
                i += (y & 1) != 0 ? -1 : 1;
            }
            y = 0;
            i = 0;
            while (y < 4)
            {
                for (var x = 0; x < 4; x++, i += 2, modBits >>= 2)
                {
                    info.Weight[i] = StandardWeight[(int)(modBits & 3)];
                }
                y++;
                i += (y & 1) != 0 ? 1 : -1;
            }
            info.Weight[0] = (info.Weight[0] + 3) & 8;
            if ((data[0] & 1) != 0)
            {
                info.Weight[20] = (info.Weight[20] + 3) & 8;
            }
        }
        else
        {
            for (var i = 0; i < 32; i++, modBits >>= 1)
            {
                info.Weight[i] = (modBits & 1) != 0 ? 8 : 0;
            }
        }
    }

    private static uint Color(byte r, byte g, byte b, byte a) =>
        b | ((uint)g << 8) | ((uint)r << 16) | ((uint)a << 24);

    private static void ApplicateColor4Bpp(TexelInfo[] info, uint[] buffer)
    {
        var clrA = new ColorInt[16];
        var clrB = new ColorInt[16];

        for (int y = 0, i = 0; y < 4; y++)
        {
            for (var x = 0; x < 4; x++, i++)
            {
                var ar = 0; var ag = 0; var ab = 0; var aa = 0;
                var br = 0; var bg = 0; var bb = 0; var ba = 0;
                for (int acy = 0, ac = 0; acy < 3; acy++)
                {
                    for (var acx = 0; acx < 3; acx++, ac++)
                    {
                        var weight = InterpWeight4[x][acx] * InterpWeight4[y][acy];
                        ar += info[ac].A.R * weight;
                        ag += info[ac].A.G * weight;
                        ab += info[ac].A.B * weight;
                        aa += info[ac].A.A * weight;
                        br += info[ac].B.R * weight;
                        bg += info[ac].B.G * weight;
                        bb += info[ac].B.B * weight;
                        ba += info[ac].B.A * weight;
                    }
                }
                clrA[i] = new ColorInt((ar >> 1) + (ar >> 6), (ag >> 1) + (ag >> 6),
                    (ab >> 1) + (ab >> 6), aa + (aa >> 4));
                clrB[i] = new ColorInt((br >> 1) + (br >> 6), (bg >> 1) + (bg >> 6),
                    (bb >> 1) + (bb >> 6), ba + (ba >> 4));
            }
        }

        var self = info[4];
        var punch = self.PunchThroughFlag;
        for (var i = 0; i < 16; i++, punch >>= 1)
        {
            var weight = self.Weight[i];
            var inv = 8 - weight;
            buffer[i] = Color(
                (byte)((clrA[i].R * inv + clrB[i].R * weight) / 8),
                (byte)((clrA[i].G * inv + clrB[i].G * weight) / 8),
                (byte)((clrA[i].B * inv + clrB[i].B * weight) / 8),
                (punch & 1) != 0
                    ? (byte)0
                    : (byte)((clrA[i].A * inv + clrB[i].A * weight) / 8));
        }
    }

    private static void ApplicateColor2Bpp(TexelInfo[] info, uint[] buffer)
    {
        var clrA = new ColorInt[32];
        var clrB = new ColorInt[32];
        for (int y = 0, i = 0; y < 4; y++)
        {
            for (var x = 0; x < 8; x++, i++)
            {
                var ar = 0; var ag = 0; var ab = 0; var aa = 0;
                var br = 0; var bg = 0; var bb = 0; var ba = 0;
                for (int acy = 0, ac = 0; acy < 3; acy++)
                {
                    for (var acx = 0; acx < 3; acx++, ac++)
                    {
                        var weight = InterpWeightX2[x][acx] * InterpWeightY2[y][acy];
                        ar += info[ac].A.R * weight;
                        ag += info[ac].A.G * weight;
                        ab += info[ac].A.B * weight;
                        aa += info[ac].A.A * weight;
                        br += info[ac].B.R * weight;
                        bg += info[ac].B.G * weight;
                        bb += info[ac].B.B * weight;
                        ba += info[ac].B.A * weight;
                    }
                }
                clrA[i] = new ColorInt((ar >> 2) + (ar >> 7), (ag >> 2) + (ag >> 7),
                    (ab >> 2) + (ab >> 7), (aa >> 1) + (aa >> 5));
                clrB[i] = new ColorInt((br >> 2) + (br >> 7), (bg >> 2) + (bg >> 7),
                    (bb >> 2) + (bb >> 7), (ba >> 1) + (ba >> 5));
            }
        }

        int[][] posYA = [[1, 24], [4, -8], [4, -8], [4, -8]];
        int[][] posYB = [[4, 8], [4, 8], [4, 8], [7, -24]];
        int[][] posXL =
        [
            [3, 7], [4, -1], [4, -1], [4, -1], [4, -1], [4, -1], [4, -1], [4, -1],
        ];
        int[][] posXR =
        [
            [4, 1], [4, 1], [4, 1], [4, 1], [4, 1], [4, 1], [4, 1], [5, -7],
        ];

        var self = info[4];
        var punch = self.PunchThroughFlag;
        for (int y = 0, i = 0; y < 4; y++)
        {
            for (var x = 0; x < 8; x++, i++, punch >>= 1)
            {
                switch (self.Weight[i])
                {
                    case -1:
                        self.Weight[i] =
                            (info[posYA[y][0]].Weight[i + posYA[y][1]] +
                             info[posYB[y][0]].Weight[i + posYB[y][1]] + 1) / 2;
                        break;
                    case -2:
                        self.Weight[i] =
                            (info[posXL[x][0]].Weight[i + posXL[x][1]] +
                             info[posXR[x][0]].Weight[i + posXR[x][1]] + 1) / 2;
                        break;
                    case -3:
                        self.Weight[i] =
                            (info[posYA[y][0]].Weight[i + posYA[y][1]] +
                             info[posYB[y][0]].Weight[i + posYB[y][1]] +
                             info[posXL[x][0]].Weight[i + posXL[x][1]] +
                             info[posXR[x][0]].Weight[i + posXR[x][1]] + 2) / 4;
                        break;
                }
                var weight = self.Weight[i];
                var inv = 8 - weight;
                buffer[i] = Color(
                    (byte)((clrA[i].R * inv + clrB[i].R * weight) / 8),
                    (byte)((clrA[i].G * inv + clrB[i].G * weight) / 8),
                    (byte)((clrA[i].B * inv + clrB[i].B * weight) / 8),
                    (punch & 1) != 0
                        ? (byte)0
                        : (byte)((clrA[i].A * inv + clrB[i].A * weight) / 8));
            }
        }
    }

    private static void CopyBlockBuffer(int bx, int by, int width, int height, int bw,
        uint[] buffer, uint[] image)
    {
        var x = bw * bx;
        var xl = bw * (bx + 1) > width ? width - bw * bx : bw;
        for (int y = by * 4, index = 0; index < bw * 4 && y < height; y++, index += bw)
        {
            for (var column = 0; column < xl; column++)
            {
                image[y * width + x + column] = buffer[index + column];
            }
        }
    }

    /// <summary>Decode a PVRTC payload. Returns BGRA8888 bytes.</summary>
    public static byte[] Decode(byte[] data, int width, int height, bool is2Bpp = false)
    {
        var bw = is2Bpp ? 8 : 4;
        var numBlocksX = is2Bpp ? (width + 7) / 8 : (width + 3) / 4;
        var numBlocksY = (height + 3) / 4;
        var numBlocks = numBlocksX * numBlocksY;
        var minBlocks = Math.Min(numBlocksX, numBlocksY);
        if ((numBlocksX & (numBlocksX - 1)) != 0 || (numBlocksY & (numBlocksY - 1)) != 0)
        {
            throw new InvalidDataException("PVRTC block counts must be powers of two");
        }
        if (data.Length < numBlocks * 8)
        {
            throw new InvalidDataException("PVRTC payload truncated");
        }

        var texelInfo = new TexelInfo[numBlocks];
        for (var i = 0; i < numBlocks; i++)
        {
            var block = data.AsSpan(i * 8, 8);
            texelInfo[i] = new TexelInfo();
            GetTexelColors(block, texelInfo[i]);
            if (is2Bpp)
            {
                GetWeights2Bpp(block, texelInfo[i]);
            }
            else
            {
                GetWeights4Bpp(block, texelInfo[i]);
            }
        }

        var image = new uint[width * height];
        var buffer = new uint[32];
        var local = new TexelInfo[9];
        var posX = new long[3];
        var posY = new long[3];

        for (var by = 0; by < numBlocksY; by++)
        {
            posY[0] = by == 0 ? numBlocksY - 1 : by - 1;
            posY[1] = by;
            posY[2] = by == numBlocksY - 1 ? 0 : by + 1;
            for (var bx = 0; bx < numBlocksX; bx++)
            {
                posX[0] = bx == 0 ? numBlocksX - 1 : bx - 1;
                posX[1] = bx;
                posX[2] = bx == numBlocksX - 1 ? 0 : bx + 1;
                for (int cy = 0, c = 0; cy < 3; cy++)
                {
                    for (var cx = 0; cx < 3; cx++, c++)
                    {
                        local[c] = texelInfo[MortonIndex(posX[cx], posY[cy], minBlocks)];
                    }
                }

                Array.Clear(buffer);
                if (is2Bpp)
                {
                    ApplicateColor2Bpp(local, buffer);
                }
                else
                {
                    ApplicateColor4Bpp(local, buffer);
                }
                CopyBlockBuffer(bx, by, width, height, bw, buffer, image);
            }
        }

        var output = new byte[image.Length * 4];
        for (var i = 0; i < image.Length; i++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(i * 4, 4), image[i]);
        }
        return output;
    }
}
