using System.Buffers.Binary;

namespace NeoXtractor.Core.XmlConverter;

/// <summary>Low-level readers used by the custom binary XML converter (xml_converter/byte_handler.py).</summary>
public static class CustomBinByteHandler
{
    public static byte ReadUInt8(byte[] data) =>
        data.Length == 1
            ? data[0]
            : throw new ArgumentException($"1 byte needed, {data.Length} given.");

    public static ushort ReadUInt16(byte[] data) =>
        data.Length == 2
            ? BinaryPrimitives.ReadUInt16LittleEndian(data)
            : throw new ArgumentException($"2 byte needed, {data.Length} given.");

    public static uint ReadUInt32(byte[] data) =>
        data.Length == 4
            ? BinaryPrimitives.ReadUInt32LittleEndian(data)
            : throw new ArgumentException($"4 byte needed, {data.Length} given.");

    /// <summary>
    /// Mirrors byte_handler.readint32, which unpacks "I" (unsigned) despite its name.
    /// </summary>
    public static uint ReadInt32Compat(byte[] data) =>
        data.Length == 4
            ? BinaryPrimitives.ReadUInt32LittleEndian(data)
            : throw new ArgumentException($"4 byte needed, {data.Length} given.");

    public static ulong ReadUInt64(byte[] data) =>
        data.Length == 8
            ? BinaryPrimitives.ReadUInt64LittleEndian(data)
            : throw new ArgumentException($"8 byte needed, {data.Length} given.");

    public static float ReadFloat32(byte[] data) =>
        data.Length == 4
            ? BinaryPrimitives.ReadSingleLittleEndian(data)
            : throw new ArgumentException($"4 byte needed, {data.Length} given.");

    public static int ReadLeb128(Stream stream)
    {
        var value = 0;
        var shift = 0;
        while (true)
        {
            var read = stream.ReadByte();
            if (read < 0)
            {
                throw new EndOfStreamException("unexpected end of stream while reading LEB128");
            }
            value |= (read & 0x7F) << shift;
            if ((read & 0x80) == 0)
            {
                return value;
            }
            shift += 7;
        }
    }

    public static byte[] ReadExactly(Stream stream, int count)
    {
        var buffer = new byte[count];
        var offset = 0;
        while (offset < count)
        {
            var read = stream.Read(buffer, offset, count - offset);
            if (read <= 0)
            {
                throw new EndOfStreamException($"expected {count} bytes, got {offset}");
            }
            offset += read;
        }
        return buffer;
    }
}
