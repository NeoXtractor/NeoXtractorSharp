using System.Buffers.Binary;

namespace NeoXtractor.Plugin.EggyParty.Mesh;

/// <summary>
/// Pure helpers for the NeoX v4 geometry stream
/// (port of core/mesh_loader/parsers/eggyparty_layout.py).
/// </summary>
public static class EggyPartyLayout
{
    public const uint MeshMagic = 0xBBC88034;

    internal const byte FloatPositions = 1 << 0;
    internal const byte OmitFaces = 1 << 1;
    internal const byte OmitTangents = 1 << 2;

    internal static int PositionStride(byte flags) => (flags & FloatPositions) != 0 ? 12 : 8;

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

    /// <summary>Decode positions from a geometry block starting with its flags byte.</summary>
    public static double[,] DecodePositions(ReadOnlySpan<byte> blob, int vertexCount)
    {
        if (blob.IsEmpty || vertexCount < 0)
        {
            throw new InvalidDataException("invalid position block");
        }

        var stride = PositionStride(blob[0]);
        if ((long)vertexCount * stride > blob.Length - 1)
        {
            throw new InvalidDataException("position block truncated");
        }

        var body = blob[1..];
        var result = new double[vertexCount, 3];
        if (stride == 12)
        {
            for (var vertex = 0; vertex < vertexCount; vertex++)
            {
                for (var axis = 0; axis < 3; axis++)
                {
                    var value = BinaryPrimitives.ReadSingleLittleEndian(body[(vertex * stride + axis * 4)..]);
                    if (!float.IsFinite(value))
                    {
                        throw new InvalidDataException("mesh position is not finite");
                    }
                    result[vertex, axis] = value;
                }
            }
            return result;
        }

        // Three consecutive 20-bit signed-magnitude values in a little-endian word.
        for (var vertex = 0; vertex < vertexCount; vertex++)
        {
            var packed = BinaryPrimitives.ReadUInt64LittleEndian(body[(vertex * stride)..]);
            for (var axis = 0; axis < 3; axis++)
            {
                var field = (packed >> (axis * 20)) & 0xFFFFF;
                var magnitude = (field & 0x7FFFF) / 2048.0;
                result[vertex, axis] = (field & 0x80000) != 0 ? -magnitude : magnitude;
            }
        }
        return result;
    }

    internal static double[,] DecodeNormals(ReadOnlySpan<byte> blob, int vertexCount)
    {
        var result = new double[vertexCount, 3];
        for (var vertex = 0; vertex < vertexCount; vertex++)
        {
            var start = vertex * 3;
            var x = unchecked((sbyte)blob[start]) / 127.0;
            var y = unchecked((sbyte)blob[start + 1]) / 127.0;
            var z = unchecked((sbyte)blob[start + 2]) / 127.0;
            var length = Math.Sqrt(x * x + y * y + z * z);
            if (length > 0)
            {
                result[vertex, 0] = x / length;
                result[vertex, 1] = y / length;
                result[vertex, 2] = z / length;
            }
        }
        return result;
    }

    internal static long TangentSize(int vertexCount)
    {
        var components = 3L * vertexCount;
        // Every component has one bitmap bit. A byte-aligned bitmap has a trailing byte.
        return components + components / 8 + 1;
    }

    /// <summary>Face indices are three signed 16-bit deltas, prefix-summed globally.</summary>
    public static int[,] DecodeFaces(ReadOnlySpan<byte> blob, int faceCount)
    {
        if (faceCount < 0 || (long)faceCount * 6 > blob.Length)
        {
            throw new InvalidDataException("face block truncated");
        }

        var result = new int[faceCount, 3];
        long running = 0;
        for (var i = 0; i < faceCount * 3; i++)
        {
            var delta = BinaryPrimitives.ReadInt16LittleEndian(blob[(i * 2)..]);
            running += delta;
            if (running is < int.MinValue or > int.MaxValue)
            {
                throw new InvalidDataException("mesh face index overflow");
            }
            result[i / 3, i % 3] = (int)running;
        }

        return result;
    }

    /// <summary>UVs are pairs of float16. Returns null when the block is not sane.</summary>
    public static double[,]? DecodeUv(ReadOnlySpan<byte> blob, int count)
    {
        if (count <= 0 || (long)count * 4 > blob.Length)
        {
            return null;
        }

        var uv = new double[count, 2];
        for (var i = 0; i < count * 2; i++)
        {
            var bits = BinaryPrimitives.ReadUInt16LittleEndian(blob[(i * 2)..]);
            var value = (double)BitConverter.UInt16BitsToHalf(bits);
            uv[i / 2, i % 2] = value;
        }

        for (var i = 0; i < count; i++)
        {
            for (var k = 0; k < 2; k++)
            {
                if (!double.IsFinite(uv[i, k]))
                {
                    return null;
                }
            }
        }

        return uv;
    }
}
