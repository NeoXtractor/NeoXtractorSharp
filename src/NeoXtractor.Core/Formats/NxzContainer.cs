using System.Buffers.Binary;
using ZstdSharp;

namespace NeoXtractor.Core.Formats;

/// <summary>
/// Container shared by the bundled Identity V indexes (id5mapping.index_container):
/// magic, build time, uncompressed size, then a Zstandard frame.
/// </summary>
public static class NxzContainer
{
    public const int HeaderLength = 24;

    private static ReadOnlySpan<byte> Magic => "NXZ1\0\0\0\0"u8;

    public static bool IsContainer(ReadOnlySpan<byte> data) =>
        data.Length >= 8 && data[..8].SequenceEqual(Magic);

    /// <summary>Wrap a payload in the container; <paramref name="buildTime"/> is unix seconds.</summary>
    public static byte[] Compress(byte[] payload, ulong buildTime, int level = 19)
    {
        var header = new byte[HeaderLength];
        Magic.CopyTo(header);
        BinaryPrimitives.WriteUInt64LittleEndian(header.AsSpan(8, 8), buildTime);
        BinaryPrimitives.WriteUInt64LittleEndian(header.AsSpan(16, 8), (ulong)payload.Length);

        var compressor = new Compressor(level);
        var frame = compressor.Wrap(payload).ToArray();
        var result = new byte[HeaderLength + frame.Length];
        header.CopyTo(result, 0);
        frame.CopyTo(result, HeaderLength);
        return result;
    }

    public static byte[] Decompress(byte[] data) => Decompress(data, out _);

    /// <summary>Unwrap a container payload and report its recorded build time.</summary>
    public static byte[] Decompress(byte[] data, out ulong buildTime)
    {
        if (data.Length < HeaderLength || !IsContainer(data))
        {
            throw new InvalidDataException("Not an NXZ1 index container");
        }

        buildTime = BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(8, 8));
        var rawSize = BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(16, 8));
        var decompressor = new Decompressor();
        var payload = decompressor.Unwrap(data.AsSpan(HeaderLength)).ToArray();
        if ((ulong)payload.Length != rawSize)
        {
            throw new InvalidDataException("Truncated NXZ1 index container");
        }
        return payload;
    }
}
