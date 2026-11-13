namespace NeoXtractor.Core.Infrastructure;

/// <summary>
/// Little-endian primitive readers over streams and buffers.
/// Replacement of core/binary_readers.py and bitstring usage.
/// </summary>
public static class BinaryReaderEx
{
    public static ushort ReadUInt16(Stream stream)
    {
        Span<byte> buffer = stackalloc byte[2];
        ReadExactly(stream, buffer);
        return BitConverter.ToUInt16(buffer);
    }

    public static uint ReadUInt32(Stream stream)
    {
        Span<byte> buffer = stackalloc byte[4];
        ReadExactly(stream, buffer);
        return BitConverter.ToUInt32(buffer);
    }

    public static ulong ReadUInt64(Stream stream)
    {
        Span<byte> buffer = stackalloc byte[8];
        ReadExactly(stream, buffer);
        return BitConverter.ToUInt64(buffer);
    }

    public static float ReadFloat(Stream stream)
    {
        Span<byte> buffer = stackalloc byte[4];
        ReadExactly(stream, buffer);
        return BitConverter.ToSingle(buffer);
    }

    public static float ReadHalfFloat(Stream stream)
    {
        Span<byte> buffer = stackalloc byte[2];
        ReadExactly(stream, buffer);
        return (float)BitConverter.ToHalf(buffer);
    }

    public static ushort ReadUInt16(ReadOnlySpan<byte> buffer) => BitConverter.ToUInt16(buffer);

    public static uint ReadUInt32(ReadOnlySpan<byte> buffer) => BitConverter.ToUInt32(buffer);

    public static ulong ReadUInt64(ReadOnlySpan<byte> buffer) => BitConverter.ToUInt64(buffer);

    public static int ReadInt32(ReadOnlySpan<byte> buffer) => BitConverter.ToInt32(buffer);

    public static float ReadFloat32(ReadOnlySpan<byte> buffer) => BitConverter.ToSingle(buffer);

    public static float ReadHalf(ReadOnlySpan<byte> buffer) => (float)BitConverter.ToHalf(buffer);

    private static void ReadExactly(Stream stream, Span<byte> buffer)
    {
        var total = 0;
        while (total < buffer.Length)
        {
            var read = stream.Read(buffer[total..]);
            if (read <= 0)
            {
                throw new EndOfStreamException(
                    $"Unexpected end of stream; needed {buffer.Length - total} more bytes.");
            }
            total += read;
        }
    }
}
