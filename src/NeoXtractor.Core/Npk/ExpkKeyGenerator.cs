namespace NeoXtractor.Core.Npk;

/// <summary>
/// Key generator for EXPK decryption, ported from core/npk/expkkeys.py.
/// </summary>
public sealed class ExpkKeyGenerator
{
    private readonly Lock _keyGate = new();
    private uint[] _keys = [];

    private static uint[] GenerateKeys(int length)
    {
        var keyData = new uint[256];
        for (var i = 0; i < 256; i++)
        {
            keyData[i] = ExpkTables.MobaXorKey[i];
        }
        var result = new uint[length];
        var keyIndex = 0;
        var keyTmpIndex = 0;

        for (var i = 0; i < length; i++)
        {
            keyIndex += 1;
            var tmpData = keyData[keyIndex % 256];
            keyTmpIndex = (int)((keyTmpIndex + tmpData) % 256);
            (keyData[keyIndex % 256], keyData[keyTmpIndex]) = (keyData[keyTmpIndex], keyData[keyIndex % 256]);
            var keyI = keyData[(int)((keyData[keyIndex % 256] + tmpData) % 256 & 0xFF)];
            result[i] = keyI;
        }

        return result;
    }

    private void EnsureKeys(int length)
    {
        // Entries are decoded from several threads; the generated table only grows,
        // but concurrent growth would rebuild it once per worker.
        lock (_keyGate)
        {
            if (length > _keys.Length)
            {
                _keys = GenerateKeys(Math.Max(length, 2000000));
            }
        }
    }

    public byte[] Decrypt(ReadOnlySpan<byte> data)
    {
        EnsureKeys(data.Length);
        var keys = _keys;
        var result = new byte[data.Length];
        for (var i = 0; i < data.Length; i++)
        {
            result[i] = (byte)(data[i] ^ keys[i]);
        }
        return result;
    }
}
