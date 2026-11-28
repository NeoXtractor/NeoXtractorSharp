using System.Buffers.Binary;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;
using NeoXtractor.Core.Hashing;

namespace NeoXtractor.Plugin.LifeAfter.Archives;

internal static class LifeAfterFormat
{
    // Verified overseas Android ARM64 build. This profile is local to this plugin.
    private static readonly byte[] AndroidOverseasKey = Convert.FromHexString("606308d8a32c782013d26c2f226f686d");

    public static Aes CreateCipher()
    {
        var aes = Aes.Create();
        aes.Key = AndroidOverseasKey;
        return aes;
    }

    public static uint UInt32(ReadOnlySpan<byte> bytes, int offset) =>
        BinaryPrimitives.ReadUInt32LittleEndian(bytes[offset..]);

    public static ulong UInt64(ReadOnlySpan<byte> bytes, int offset) =>
        BinaryPrimitives.ReadUInt64LittleEndian(bytes[offset..]);

    public static void ValidateRange(long offset, long length, long start, long end, string section)
    {
        if (offset < start || offset > end || length > end - offset)
        {
            throw new InvalidDataException($"LifeAfter {section} exceeds its container bounds.");
        }
    }

    public static void ReadExactly(SafeFileHandle file, Span<byte> buffer, long offset)
    {
        while (!buffer.IsEmpty)
        {
            var count = RandomAccess.Read(file, buffer, offset);
            if (count == 0)
            {
                throw new EndOfStreamException($"Truncated LifeAfter archive at 0x{offset:X}.");
            }

            offset += count;
            buffer = buffer[count..];
        }
    }

    public static void CheckHash(ReadOnlySpan<byte> data, uint expected, string section, ulong id)
    {
        var actual = MurmurHash3.Hash32(data, 0x66666666);
        if (actual != expected)
        {
            throw new InvalidDataException($"LifeAfter entry {id:X16} {section} hash mismatch (expected {expected:X8}, got {actual:X8}).");
        }
    }
}
