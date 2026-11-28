using System.Buffers.Binary;

namespace NeoXtractor.Core.Bindict;

internal static class BindictPyc
{
    private static readonly byte[][] ValidPycMagics =
    [
        [0xA7, 0x0D, 0x0D, 0x0A],
        [0xCB, 0x0D, 0x0D, 0x0A],
        [0x03, 0xF3, 0x0D, 0x0A],
        [0xA8, 0x0D, 0x0D, 0x0A],
    ];

    private static readonly byte[][] PycPatterns =
    [
        [0xE9, 0x00, 0x00, 0x00, 0x00, 0x4E],
        "LangConvertDirectTN"u8.ToArray(),
        "taggeddictTN"u8.ToArray(),
        "data_define"u8.ToArray(),
    ];

    /// <summary>Checks whether the buffer is a .pyc that carries bindict payloads.</summary>
    public static bool ContainsDictionary(byte[] data)
    {
        if (data.Length < 4 || !HasValidMagic(data))
        {
            return false;
        }

        foreach (var pattern in PycPatterns)
        {
            var offset = Find(data, pattern, 0);
            if (offset < 0)
            {
                continue;
            }
            var checkOffset = offset + pattern.Length;
            if (checkOffset < data.Length && data[checkOffset] == 0x73)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Extracts every dictionary payload of a .pyc (or of a raw dictionary blob).</summary>
    public static Dictionary<string, object?>? Extract(byte[] pycData, Func<byte[], BindictDict?> parseDictionary)
    {
        string[] dictNames = ["data", "extra"];

        if (pycData.Length < 4)
        {
            return null;
        }

        // Not a known pyc: try to read the buffer itself as dictionary data.
        if (!HasValidMagic(pycData))
        {
            var raw = parseDictionary(pycData);
            if (raw is { Count: > 0 })
            {
                return new Dictionary<string, object?> { ["data"] = raw };
            }
            return null;
        }

        var dictIndex = 0;
        var resultDict = new Dictionary<string, object?>();

        foreach (var pattern in PycPatterns)
        {
            var offset = 0;
            while (true)
            {
                offset = Find(pycData, pattern, offset);
                if (offset < 0)
                {
                    break;
                }

                var checkOffset = offset + pattern.Length;
                if (checkOffset + 1 <= pycData.Length && pycData[checkOffset] == 0x73)
                {
                    var strOffset = checkOffset;
                    if (strOffset + 5 > pycData.Length)
                    {
                        offset++;
                        continue;
                    }

                    var dictLength = BinaryPrimitives.ReadUInt32LittleEndian(pycData.AsSpan(strOffset + 1, 4));
                    var dictStart = (long)strOffset + 5;

                    if (dictStart + dictLength <= pycData.Length)
                    {
                        var dictData = pycData[(int)dictStart..(int)(dictStart + dictLength)];
                        var result = parseDictionary(dictData);
                        if (result is { Count: > 0 })
                        {
                            var name = dictIndex < dictNames.Length ? dictNames[dictIndex] : $"dict_{dictIndex}";
                            resultDict[name] = result;
                            dictIndex++;
                        }
                    }

                    offset = (int)Math.Min(dictStart + dictLength, pycData.Length);
                }
                else
                {
                    offset++;
                }
            }
        }

        return resultDict.Count > 0 ? resultDict : null;
    }

    private static int Find(byte[] haystack, byte[] needle, int start)
    {
        if (start < 0 || start >= haystack.Length)
        {
            return -1;
        }
        var index = haystack.AsSpan(start).IndexOf(needle);
        return index < 0 ? -1 : start + index;
    }

    private static bool HasValidMagic(byte[] data)
    {
        if (data.Length < 4)
        {
            return false;
        }
        var magic = data.AsSpan(0, 4);
        foreach (var candidate in ValidPycMagics)
        {
            if (magic.SequenceEqual(candidate))
            {
                return true;
            }
        }
        return false;
    }
}
