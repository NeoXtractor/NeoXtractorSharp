using NeoXtractor.Core.Infrastructure;

namespace NeoXtractor.Core.Npk;

/// <summary>
/// Entry decryption routines, ported from core/npk/decryption.py.
/// </summary>
public static class Decryption
{
    /// <summary>Decrypts entry data based on its encryption type (decrypt_entry).</summary>
    public static byte[] DecryptEntry(NpkEntry entry, uint? key = null)
    {
        var data = (byte[])entry.Data.Clone();

        switch (entry.EncryptFlag.Value)
        {
            case DecryptionType.BasicXor:
            {
                if (key is null)
                {
                    Log.Error(
                        "Decryption key is not set for file using 'BASIC XOR' decryption, " +
                        "did you use the correct config?");
                    entry.DataFlags |= NpkEntryDataFlags.Encrypted;
                    return entry.Data;
                }

                var size = (int)Math.Min(entry.FileLength, 0x80);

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
                var b = entry.Crc ^ entry.FileOriginalLength;

                long start = 0;
                long size = entry.FileLength;

                if (size > 0x80)
                {
                    start = (entry.Crc >> 1) % (size - 0x80);
                    size = 2 * entry.FileOriginalLength % 0x60 + 0x20;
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
                var v3 = entry.FileOriginalLength;
                var v4 = entry.Crc;

                var crcKey = (byte)((v3 ^ v4) & 0xFF);
                long offset = 0;
                long length;

                if (entry.FileLength <= 0x80)
                {
                    length = entry.FileLength;
                }
                else
                {
                    offset = (v3 >> 1) % (entry.FileLength - 0x80);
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
