using System.Buffers.Binary;

namespace NeoXtractor.Core.Mesh;

/// <summary>
/// Pure helpers for the NeoX v4 115-bits-per-vertex layout
/// (port of core/mesh_loader/parsers/eggparty_layout.py).
/// </summary>
public static class EggPartyLayout
{
    public const uint MeshMagic = 0xBBC88034;

    public const int BitsPerVertex = 115;

    /// <summary>Two bit fields per coordinate; the third wraps around the record.</summary>
    public static readonly ((int LowStart, int LowEnd), (int HighStart, int HighEnd))[] PositionFields =
    [
        ((8, 19), (20, 27)),
        ((27, 39), (40, 47)),
        ((48, 59), (60, 64)),
    ];

    /// <summary>Little-endian bit columns to an unsigned integer per row.</summary>
    public static ulong[] BitsToInt(byte[,] bits, int count)
    {
        var rows = bits.GetLength(0);
        var result = new ulong[rows];
        for (var row = 0; row < rows; row++)
        {
            ulong value = 0;
            for (var column = 0; column < count; column++)
            {
                value |= (ulong)bits[row, column] << column;
            }

            result[row] = value;
        }

        return result;
    }

    /// <summary>Return the <paramref name="vertexCount"/> x 64 little-endian bit matrix of the block.</summary>
    public static byte[,] UnpackRecords(byte[] blob, int vertexCount)
    {
        var needed = vertexCount * 8;
        if (blob.Length < needed)
        {
            throw new InvalidDataException("position block truncated");
        }

        var bits = new byte[vertexCount, 64];
        for (var vertex = 0; vertex < vertexCount; vertex++)
        {
            for (var bit = 0; bit < 64; bit++)
            {
                bits[vertex, bit] = (byte)((blob[vertex * 8 + (bit >> 3)] >> (bit & 7)) & 1);
            }
        }

        return bits;
    }

    /// <summary>Decode the bit-packed position block into integer-valued doubles.</summary>
    public static double[,] DecodePositions(byte[] blob, int vertexCount)
    {
        var bits = UnpackRecords(blob, vertexCount);
        var result = new double[vertexCount, 3];

        for (var coordinate = 0; coordinate < 3; coordinate++)
        {
            var ((lowStart, lowEnd), (highStart, highEnd)) = PositionFields[coordinate];
            var lowWidth = lowEnd - lowStart;
            var low = BitsToInt(Slice(bits, lowStart, lowEnd), lowWidth);
            var high = BitsToInt(Slice(bits, highStart, highEnd), highEnd - highStart);
            for (var vertex = 0; vertex < vertexCount; vertex++)
            {
                result[vertex, coordinate] = low[vertex] + ((ulong)high[vertex] << lowWidth);
            }
        }

        // Bits 0..2 were once read as extra high bits of z. They are a per-vertex
        // flag: a single stray value of 4 in a 16k-vertex mesh shifted one vertex
        // 131072 units away and inflated the bounding box, so they are ignored.
        return result;
    }

    /// <summary>Face indices are three signed 16-bit deltas, prefix-summed globally.</summary>
    public static int[,] DecodeFaces(byte[] blob, int faceCount)
    {
        var needed = faceCount * 6;
        if (blob.Length < needed)
        {
            throw new InvalidDataException("face block truncated");
        }

        var result = new int[faceCount, 3];
        long running = 0;
        for (var i = 0; i < faceCount * 3; i++)
        {
            var delta = BinaryPrimitives.ReadInt16LittleEndian(blob.AsSpan(i * 2, 2));
            running += delta;
            result[i / 3, i % 3] = (int)running;
        }

        return result;
    }

    /// <summary>UVs are pairs of float16. Returns null when the block is not sane.</summary>
    public static double[,]? DecodeUv(byte[] blob, int count)
    {
        var needed = count * 4;
        if (count <= 0 || blob.Length < needed)
        {
            return null;
        }

        var uv = new double[count, 2];
        for (var i = 0; i < count * 2; i++)
        {
            var bits = BinaryPrimitives.ReadUInt16LittleEndian(blob.AsSpan(i * 2, 2));
            var value = (double)BitConverter.UInt16BitsToHalf(bits);
            uv[i / 2, i % 2] = value;
        }

        for (var i = 0; i < count; i++)
        {
            for (var k = 0; k < 2; k++)
            {
                if (!double.IsFinite(uv[i, k]) || uv[i, k] < -0.01 || uv[i, k] > 1.01)
                {
                    return null;
                }
            }
        }

        return uv;
    }

    private static byte[,] Slice(byte[,] bits, int start, int end)
    {
        var rows = bits.GetLength(0);
        var result = new byte[rows, end - start];
        for (var row = 0; row < rows; row++)
        {
            for (var column = start; column < end; column++)
            {
                result[row, column - start] = bits[row, column];
            }
        }

        return result;
    }
}
