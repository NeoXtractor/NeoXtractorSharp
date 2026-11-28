using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using NeoXtractor.Core.Infrastructure;
using NeoXtractor.Core.Python;

namespace NeoXtractor.Plugin.LifeAfter.Archives;

internal static class LifeAfterScript
{
    private const int HeaderLength = 16;
    private const int MaxMarshalLength = 64 * 1024 * 1024;

    public static string? Read(ref byte[] payload, ulong id)
    {
        if (payload.Length <= HeaderLength || payload.Length % 16 != 0)
        {
            return null;
        }

        using var aes = LifeAfterFormat.CreateCipher();
        Span<byte> header = stackalloc byte[HeaderLength];
        aes.DecryptEcb(payload.AsSpan(0, HeaderLength), header, PaddingMode.None);
        var length = LifeAfterFormat.UInt32(header, 8);
        if (length == 0 || length > payload.Length - HeaderLength)
        {
            return null;
        }

        if (length < 6)
        {
            Log.Debug($"LifeAfter script candidate {id:X16} was preserved: truncated zlib stream.");
            return null;
        }

        var paddedLength = (int)(((long)length + 15) & ~15L);
        var decrypted = aes.DecryptEcb(payload.AsSpan(HeaderLength, paddedLength), PaddingMode.None);
        var zlibHeader = BinaryPrimitives.ReadUInt16BigEndian(decrypted);
        if ((decrypted[0] & 0x0F) != 8 || zlibHeader % 31 != 0)
        {
            Log.Debug($"LifeAfter entry {id:X16} has a candidate script header but no valid zlib stream.");
            return null;
        }

        try
        {
            using var input = new MemoryStream(decrypted, 0, (int)length, writable: false);
            using var zlib = new ZLibStream(input, CompressionMode.Decompress);
            using var output = new MemoryStream();
            Span<byte> buffer = stackalloc byte[8192];
            int read;
            while ((read = zlib.Read(buffer)) > 0)
            {
                if (output.Length + read > MaxMarshalLength)
                {
                    throw new InvalidDataException("script marshal exceeds the supported length");
                }
                output.Write(buffer[..read]);
            }

            var marshal = output.ToArray();
            var expected = BinaryPrimitives.ReadUInt32BigEndian(decrypted.AsSpan((int)length - 4));
            var filename = Adler32(marshal) == expected
                ? MarshalCodeReader.ReadExactModernFilename(marshal, MapTag) : null;
            if (filename is null)
            {
                throw new InvalidDataException("invalid script checksum or marshal code object");
            }

            payload = marshal;
            return filename;
        }
        catch (InvalidDataException exception)
        {
            Log.Debug($"LifeAfter script candidate {id:X16} was preserved: {exception.Message}.");
            return null;
        }
    }

    // Translate only tags observed at object boundaries in the verified marshal.
    // The exported bytes, including the game's bytecode, are never rewritten.
    private static char MapTag(char tag) => tag switch
    {
        's' => 'c', // Code object
        '{' => 's', // Bytes
        'u' => '(', // Tuple
        '.' => ')', // Small tuple
        'S' => 'Z', // Short interned string
        'y' => 'z', // Short string
        'Z' => 'r', // Object reference
        '>' => 'i', // 32-bit integer
        '?' => 'l', // Long integer
        '0' => 'g', // Binary float
        'A' => ':', // Slice
        'x' => 'N', // None
        '<' or 'z' => '.', // Payload-free objects; their value is irrelevant to co_filename.
        _ => '\0',
    };

    private static uint Adler32(ReadOnlySpan<byte> data)
    {
        const uint modulus = 65521;
        uint a = 1;
        uint b = 0;
        while (!data.IsEmpty)
        {
            var count = Math.Min(data.Length, 5552); // Keep both sums within 32 bits.
            foreach (var value in data[..count])
            {
                a += value;
                b += a;
            }
            a %= modulus;
            b %= modulus;
            data = data[count..];
        }
        return (b << 16) | a;
    }
}
