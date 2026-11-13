using System.Buffers.Binary;

namespace NeoXtractor.Core.Mesh;

/// <summary>Binary packing helpers (port of mesh_converter/formats/datapackers.py).</summary>
public static class DataPackers
{
    public static byte[] WriteUInt64(ulong value)
    {
        var buffer = new byte[8];
        BinaryPrimitives.WriteUInt64LittleEndian(buffer, value);
        return buffer;
    }

    public static byte[] WriteUInt32(uint value)
    {
        var buffer = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(buffer, value);
        return buffer;
    }

    public static byte[] WriteUInt16(ushort value)
    {
        var buffer = new byte[2];
        BinaryPrimitives.WriteUInt16LittleEndian(buffer, value);
        return buffer;
    }

    public static byte[] WriteInt16(short value)
    {
        var buffer = new byte[2];
        BinaryPrimitives.WriteInt16LittleEndian(buffer, value);
        return buffer;
    }

    public static byte[] WriteUInt8(byte value) => [value];

    public static byte[] WriteFloat(double value)
    {
        var buffer = new byte[4];
        BinaryPrimitives.WriteSingleLittleEndian(buffer, (float)value);
        return buffer;
    }

    public static byte[] WriteHalfFloat(double value)
    {
        var buffer = new byte[2];
        BinaryPrimitives.WriteUInt16LittleEndian(buffer, BitConverter.HalfToUInt16Bits((Half)value));
        return buffer;
    }

    /// <summary>Port of gltf.pack_float_array (struct.pack with 'f' per value).</summary>
    public static byte[] PackFloatArray(IReadOnlyList<double> data)
    {
        var buffer = new byte[data.Count * 4];
        for (var i = 0; i < data.Count; i++)
        {
            BinaryPrimitives.WriteSingleLittleEndian(buffer.AsSpan(i * 4, 4), (float)data[i]);
        }

        return buffer;
    }

    /// <summary>Port of gltf.pack_int_array (struct.pack with 'I' per value).</summary>
    public static byte[] PackUInt32Array(IReadOnlyList<int> data)
    {
        var buffer = new byte[data.Count * 4];
        for (var i = 0; i < data.Count; i++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(i * 4, 4), unchecked((uint)data[i]));
        }

        return buffer;
    }

    /// <summary>Port of gltf.pack_ushort_array (struct.pack with 'H' per value).</summary>
    public static byte[] PackUInt16Array(IReadOnlyList<int> data)
    {
        var buffer = new byte[data.Count * 2];
        for (var i = 0; i < data.Count; i++)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(i * 2, 2), unchecked((ushort)data[i]));
        }

        return buffer;
    }
}
