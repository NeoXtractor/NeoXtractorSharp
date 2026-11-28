using System.Buffers.Binary;

namespace NeoXtractor.Core.Mesh;

/// <summary>Little-endian reader over a byte array, mirroring io.BytesIO + struct.unpack.</summary>
public sealed class MeshBinaryReader(byte[] data)
{
    public int Position { get; set; }

    public int Length => data.Length;

    public byte ReadUInt8()
    {
        Ensure(1);
        return data[Position++];
    }

    public ushort ReadUInt16()
    {
        Ensure(2);
        var value = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(Position, 2));
        Position += 2;
        return value;
    }

    public short ReadInt16()
    {
        Ensure(2);
        var value = BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(Position, 2));
        Position += 2;
        return value;
    }

    public uint ReadUInt32()
    {
        Ensure(4);
        var value = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(Position, 4));
        Position += 4;
        return value;
    }

    public float ReadFloat()
    {
        Ensure(4);
        var value = BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(Position, 4));
        Position += 4;
        return value;
    }

    public double ReadHalfFloat()
    {
        Ensure(2);
        var bits = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(Position, 2));
        Position += 2;
        return (double)BitConverter.UInt16BitsToHalf(bits);
    }

    public byte[] ReadBytes(int count)
    {
        Ensure(count);
        var result = data.AsSpan(Position, count).ToArray();
        Position += count;
        return result;
    }

    /// <summary>Byte at the cursor, or 0 at/past EOF (avoids Python's endless loop).</summary>
    public byte PeekOrZero()
    {
        if (Position < 0 || Position >= data.Length)
        {
            return 0;
        }

        return data[Position++];
    }

    public void Seek(int offset, SeekOrigin origin)
    {
        var target = origin switch
        {
            SeekOrigin.Begin => offset,
            SeekOrigin.Current => Position + offset,
            _ => data.Length + offset,
        };
        if (target < 0)
        {
            throw new IOException("Negative seek position");
        }

        Position = target;
    }

    private void Ensure(int count)
    {
        if (Position < 0 || Position + count > data.Length)
        {
            throw new InvalidDataException(
                $"unpack requires a buffer of {count} bytes at offset {Position}");
        }
    }
}
