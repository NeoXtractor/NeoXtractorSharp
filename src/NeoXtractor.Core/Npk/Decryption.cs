using NeoXtractor.Core.Infrastructure;

namespace NeoXtractor.Core.Npk;

/// <summary>
/// Entry decryption routines, ported from core/npk/decryption.py.
/// </summary>
public static class Decryption
{
    /// <summary>Decrypts entry data based on its encryption type (decrypt_entry).</summary>
    public static byte[] DecryptEntry(byte[] payload, DecryptionType encryption,
        uint storedLength, uint originalLength, uint crc, uint? key = null)
    {
        var data = (byte[])payload.Clone();

        switch (encryption.Value)
        {
            case DecryptionType.BasicXor:
            {
                if (key is null)
                {
                    Log.Error(
                        "Decryption key is not set for file using 'BASIC XOR' decryption, " +
                        "did you use the correct config?");
                    return payload;
                }

                var size = (int)Math.Min(storedLength, 0x80);

                Span<byte> keyArray = stackalloc byte[0x100];
                for (var x = 0; x < 0x100; x++)
                {
                    keyArray[x] = (byte)((key.Value + x) & 0xFF);
                }

                for (var j = 0; j < size; j++)
                {
                    data[j] ^= keyArray[j % 0xFF];
                }
                break;
            }

            case DecryptionType.AdvancedXor:
            {
                var b = crc ^ originalLength;

                long start = 0;
                long size = storedLength;

                if (size > 0x80)
                {
                    start = (crc >> 1) % (size - 0x80);
                    size = 2 * originalLength % 0x60 + 0x20;
                }

                Span<byte> keyArray = stackalloc byte[0x81];
                for (var x = 0; x < 0x81; x++)
                {
                    keyArray[x] = (byte)((x + b) & 0xFF);
                }

                for (var j = 0; j < size; j++)
                {
                    data[start + j] ^= keyArray[j % 0x80];
                }
                break;
            }

            case DecryptionType.IncrementalXor:
            {
                var v3 = originalLength;
                var v4 = crc;

                var crcKey = (byte)((v3 ^ v4) & 0xFF);
                long offset = 0;
                long length;

                if (storedLength <= 0x80)
                {
                    length = storedLength;
                }
                else
                {
                    offset = (v3 >> 1) % (storedLength - 0x80);
                    length = ((v4 << 1) & 0xFFFFFFFF) % 0x60 + 0x20;
                }

                for (var xx = offset; xx < offset + length; xx++)
                {
                    data[xx] ^= crcKey;
                    crcKey = (byte)((crcKey + 1) & 0xFF);
                }
                break;
            }
        }

        return data;
    }
}
