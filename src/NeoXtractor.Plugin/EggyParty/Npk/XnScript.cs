using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace NeoXtractor.Plugin.EggyParty.Npk;

/// <summary>Decodes the path-salted NeoX Python wrapper used by Windows EggyParty.</summary>
internal static class XnScript
{
    private const int HeaderSize = 10;
    private const int BlockSize = 16;

    private static readonly byte[] KeyMaterial = Convert.FromHexString(
        "E1AC77DE1ABCCC930269932985BBF16AB19472F93060E16B30F0A98052C947FF");

    public static bool TryReadHeader(ReadOnlySpan<byte> data, out int compressedSize, out int decodedSize)
    {
        compressedSize = 0;
        decodedSize = 0;
        if (data.Length < HeaderSize + BlockSize)
        {
            return false;
        }

        var stored = BinaryPrimitives.ReadUInt32LittleEndian(data[2..]);
        var length = BinaryPrimitives.ReadUInt32LittleEndian(data[6..]);
        if (stored < 6 || length == 0 || length > Array.MaxLength
            || ((stored + (long)BlockSize - 1) & -BlockSize) != data.Length - HeaderSize)
        {
            return false;
        }

        compressedSize = (int)stored;
        decodedSize = (int)length;
        return true;
    }

    public static byte[]? TryDecode(byte[] data, int compressedSize, int decodedSize, string scriptStem)
    {
        var module = scriptStem.Replace('/', '.').Replace('\\', '.');
        Span<byte> key = stackalloc byte[32];
        HKDF.DeriveKey(HashAlgorithmName.SHA256, KeyMaterial, key,
            Encoding.UTF8.GetBytes(module), "neox-py-encrypt-v2"u8);

        Span<uint> schedule = stackalloc uint[61];
        EggyPartyCipher.ExpandDecryptionKey(key, schedule);
        Span<byte> first = stackalloc byte[BlockSize];
        EggyPartyCipher.DecryptBlock(data.AsSpan(HeaderSize, BlockSize), first, schedule);
        if ((first[0] & 0x0F) != 8 || (first[0] >> 4) > 7 || BinaryPrimitives.ReadUInt16BigEndian(first) % 31 != 0)
        {
            return null;
        }

        var compressed = new byte[data.Length - HeaderSize];
        first.CopyTo(compressed);
        for (var offset = BlockSize; offset < compressed.Length; offset += BlockSize)
        {
            EggyPartyCipher.DecryptBlock(data.AsSpan(HeaderSize + offset, BlockSize),
                compressed.AsSpan(offset, BlockSize), schedule);
        }

        try
        {
            using var input = new MemoryStream(compressed, 0, compressedSize, writable: false);
            using var zlib = new ZLibStream(input, CompressionMode.Decompress);
            using var output = new MemoryStream();
            Span<byte> buffer = stackalloc byte[4096];
            var remaining = decodedSize;
            while (remaining > 0)
            {
                var chunk = buffer[..Math.Min(buffer.Length, remaining)];
                zlib.ReadExactly(chunk);
                output.Write(chunk);
                remaining -= chunk.Length;
            }
            return zlib.ReadByte() == -1 ? output.ToArray() : null;
        }
        catch (Exception exception) when (exception is InvalidDataException or EndOfStreamException)
        {
            return null;
        }
    }

    public static string GetScriptStem(string path)
    {
        if (path.EndsWith(".nxs", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith(".pyc", StringComparison.OrdinalIgnoreCase))
        {
            path = path[..^4];
        }
        else if (path.EndsWith(".py", StringComparison.OrdinalIgnoreCase))
        {
            path = path[..^3];
        }
        return path;
    }
}
