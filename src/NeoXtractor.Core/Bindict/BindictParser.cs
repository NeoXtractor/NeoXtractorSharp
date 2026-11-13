using System.Buffers.Binary;
using System.Collections;
using System.Globalization;
using System.Text;
using NeoXtractor.Core.Infrastructure;

namespace NeoXtractor.Core.Bindict;

/// <summary>
/// Parser for the binary dictionary ("Bindict") format found inside NeoX .pyc files.
/// Straight port of core/bindict/parser.py, including its best-effort error paths.
/// </summary>
public sealed class BindictParser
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

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private readonly List<string> _strings = [];
    private bool _hasStringPool;
    private int _jumpBase;

    // ------------------------------------------------------------------
    // Public API
    // ------------------------------------------------------------------

    /// <summary>
    /// Parses a bindict blob. A blob whose header is a plausible dictionary
    /// container (string count + padding + room for the length table) is parsed
    /// through the dictionary entry point; anything else is parsed as a single
    /// root value of the marker grammar (0x06, 0x27, 0x07, ...).
    /// </summary>
    public object? Parse(byte[] data)
    {
        if (data.Length >= 8)
        {
            var stringCount = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(0, 4));
            if ((long)stringCount * 4 + 8 <= data.Length)
            {
                return ParseDictionaryData(data);
            }
        }

        if (data.Length == 0)
        {
            return null;
        }

        var (value, _) = ParseAnyDataWithSize(data, 0);
        return value;
    }

    /// <summary>Checks whether the buffer is a .pyc that carries bindict payloads.</summary>
    public bool IsBindictPyc(byte[] data)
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
    public Dictionary<string, object?>? ExtractFromPyc(byte[] pycData)
    {
        string[] dictNames = ["data", "extra"];

        if (pycData.Length < 4)
        {
            return null;
        }

        // Not a known pyc: try to read the buffer itself as dictionary data.
        if (!HasValidMagic(pycData))
        {
            var raw = ParseDictionaryData(pycData);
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
                        var result = ParseDictionaryData(dictData);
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

    /// <summary>Deterministic, tagged JSON encoding of a parsed tree (compact).</summary>
    public static string ToCanonicalJson(object? value) => ToCanonicalJson(value, pretty: false);

    /// <summary>Deterministic, tagged JSON encoding of a parsed tree.</summary>
    public static string ToCanonicalJson(object? value, bool pretty)
    {
        var builder = new StringBuilder();
        WriteJson(builder, value, pretty, 0);
        return builder.ToString();
    }

    // ------------------------------------------------------------------
    // Primitive readers
    // ------------------------------------------------------------------

    /// <summary>VLQ reader. Returns a null value when the buffer ends mid-varint.</summary>
    private static (ulong? Value, int Offset) ReadVarint(byte[] data, int offset)
    {
        ulong result = 0;
        var shift = 0;
        while (true)
        {
            if (offset >= data.Length)
            {
                return (null, offset);
            }

            var current = data[offset];
            offset++;
            if (shift < 64)
            {
                result |= (ulong)(current & 0x7F) << shift;
            }
            shift += 7;
            if ((current & 0x80) == 0)
            {
                break;
            }
        }
        return (result, offset);
    }

    private static long DecodeZigzag(ulong value) =>
        (value & 1) != 0 ? -(long)(value >> 1) - 1 : (long)(value >> 1);

    private int AbsoluteOffset(ulong relative)
    {
        var absolute = (long)_jumpBase + (long)relative;
        return absolute > int.MaxValue ? int.MaxValue : (int)absolute;
    }

    private static byte[] Slice(byte[] data, int start, long length)
    {
        if (start < 0 || start >= data.Length || length <= 0)
        {
            return [];
        }
        var end = Math.Min(start + length, data.Length);
        return data[start..(int)end];
    }

    private static string DecodeText(byte[] bytes)
    {
        try
        {
            return StrictUtf8.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return Convert.ToHexString(bytes).ToLowerInvariant();
        }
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

    // ------------------------------------------------------------------
    // Generic value dispatch
    // ------------------------------------------------------------------

    private (object? Value, int Size) ParseAnyDataWithSize(byte[] data, int offset)
    {
        if (offset < 0 || offset >= data.Length)
        {
            return (null, 0);
        }

        var marker = data[offset];
        switch (marker)
        {
            case 0x06:
                return ParseMapnodeType1(data, offset);
            case 0x16:
                return ParseMapnodeType16(data, offset);
            case 0x26:
            case 0x66:
                return ParseMapnodeType2(data, offset);
            case 0x36:
                return ParseMapnodeType3(data, offset);
            case 0x56:
                return ParseInline56(data, offset);
            case 0x46:
                return ParseInline46(data, offset);
            case 0x86:
            case 0x96:
                return ParseMapnodeType4(data, offset);
            case 0xC6:
            case 0xD6:
                return ParseMapnodeType5(data, offset);
            case 0x27:
                return ParseTuple(data, offset);
            case 0x07:
                return ParseArray(data, offset);
            case 0x08:
                return ParseSet(data, offset);
            case 0x28:
                return ParseSetFixed(data, offset);
            case 0x0C:
                return ParseKeyValueContainer(data, offset);
            case 0x76:
                return ParseInlineDict(data, offset);
            default:
                return ($"<unknown_marker:0x{marker:X2}>", 1);
        }
    }

    private (object? Value, int Offset) ReadValueByType(byte[] data, int offset, byte valueType)
    {
        switch (valueType)
        {
            case 0x00:
                return (new BindictDict(), offset);
            case 0x04:
                return (null, offset);
            case 0x06:
                return Sub(ParseMapnodeType1, data, offset);
            case 0x16:
                return Sub(ParseMapnodeType16, data, offset);
            case 0x26:
            case 0x66:
                return Sub(ParseMapnodeType2, data, offset);
            case 0x36:
                return Sub(ParseMapnodeType3, data, offset);
            case 0x86:
            case 0x96:
                return Sub(ParseMapnodeType4, data, offset);
            case 0x46:
                return Sub(ParseInline46, data, offset);
            case 0x56:
                return Sub(ParseInline56, data, offset);
            case 0xC6:
            case 0xD6:
                return Sub(ParseMapnodeType5, data, offset);
            case 0x27:
                return Sub(ParseTuple, data, offset);
            case 0x07:
                return Sub(ParseArray, data, offset);
            case 0x08:
                return Sub(ParseSet, data, offset);
            case 0x28:
                return Sub(ParseSetFixed, data, offset);
            case 0x0C:
                return Sub(ParseKeyValueContainer, data, offset);
            case 0x76:
                return Sub(ParseInlineDict, data, offset);
            case 0x11:
            {
                var (value, next) = ReadVarint(data, offset);
                return value is null ? (null, offset) : (DecodeZigzag(value.Value), next);
            }
            case 0x12:
            {
                if (offset + 4 > data.Length)
                {
                    return (null, offset);
                }
                return ((double)BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(offset, 4)), offset + 4);
            }
            case 0x22:
            {
                if (offset + 8 > data.Length)
                {
                    return (null, offset);
                }
                return (BinaryPrimitives.ReadDoubleLittleEndian(data.AsSpan(offset, 8)), offset + 8);
            }
        }

        switch (valueType & 0x0F)
        {
            case 0x01:
            {
                var (value, next) = ReadVarint(data, offset);
                return value is null ? (null, offset) : ((long)value.Value, next);
            }
            case 0x02:
            {
                if (offset + 4 > data.Length)
                {
                    return (null, offset);
                }
                return ((double)BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(offset, 4)), offset + 4);
            }
            case 0x03:
            {
                if (offset >= data.Length)
                {
                    return (null, offset);
                }
                return (data[offset] != 0, offset + 1);
            }
            case 0x05:
            {
                var (length, next) = ReadVarint(data, offset);
                if (length is null)
                {
                    return (null, offset);
                }

                if (_hasStringPool)
                {
                    return length.Value < (ulong)_strings.Count
                        ? (_strings[(int)length.Value], next)
                        : ($"<string_ref:{length.Value}>", next);
                }

                var bytes = Slice(data, next, (long)length.Value);
                var end = (long)next + (long)length.Value;
                return (DecodeText(bytes), end > int.MaxValue ? int.MaxValue : (int)end);
            }
            case 0x0B:
            {
                var (jump, next) = ReadVarint(data, offset);
                if (jump is null)
                {
                    return (null, offset);
                }
                var (jumped, _) = ParseAnyDataWithSize(data, AbsoluteOffset(jump.Value));
                return (jumped, next);
            }
            default:
            {
                var (value, next) = ReadVarint(data, offset);
                return value is null
                    ? (null, offset)
                    : ($"<unknown_type_0x{valueType:X2}:{value.Value}>", next);
            }
        }
    }

    private static (object? Value, int Offset) Sub(
        Func<byte[], int, (object? Value, int Size)> parser, byte[] data, int offset)
    {
        // Python indexes out of range here; a graceful null keeps malformed input inert.
        if (offset < 0 || offset >= data.Length)
        {
            return (null, offset);
        }
        var (value, size) = parser(data, offset);
        return (value, offset + size);
    }

    // ------------------------------------------------------------------
    // Containers
    // ------------------------------------------------------------------

    private (object? Value, int Size) ParseSet(byte[] data, int offset)
    {
        var startOffset = offset;
        var current = offset + 1;

        var (elementCount, next) = ReadVarint(data, current);
        current = next;
        if (elementCount is null)
        {
            return ("<error: invalid element count>", 1);
        }
        if (elementCount.Value == 0)
        {
            return (new BindictSet(), 1);
        }

        var elements = new BindictSet();
        for (ulong i = 0; i < elementCount.Value && current < data.Length; i++)
        {
            var elementType = data[current++];
            if (elementType == 0x0B)
            {
                var (jumpOffset, afterJump) = ReadVarint(data, current);
                current = afterJump;
                if (jumpOffset is null)
                {
                    break;
                }
                var (jumped, _) = ParseAnyDataWithSize(data, AbsoluteOffset(jumpOffset.Value));
                elements.Add(jumped);
            }
            else
            {
                var (value, afterValue) = ReadValueByType(data, current, elementType);
                current = afterValue;
                elements.Add(value);
            }
        }

        return (elements, current - startOffset);
    }

    private (object? Value, int Size) ParseSetFixed(byte[] data, int offset)
    {
        var startOffset = offset;
        var current = offset + 1;

        if (current >= data.Length)
        {
            return ("<error: invalid element count>", 1);
        }
        var elementType = data[current++];

        var (elementCount, next) = ReadVarint(data, current);
        current = next;
        if (elementCount is null)
        {
            return ("<error: invalid element count>", 1);
        }
        if (elementCount.Value == 0)
        {
            return (new BindictSet(), 1);
        }

        var elements = new BindictSet();
        for (ulong i = 0; i < elementCount.Value && current < data.Length; i++)
        {
            if (elementType == 0x0B)
            {
                var (jumpOffset, afterJump) = ReadVarint(data, current);
                current = afterJump;
                if (jumpOffset is null)
                {
                    break;
                }
                var (jumped, _) = ParseAnyDataWithSize(data, AbsoluteOffset(jumpOffset.Value));
                elements.Add(jumped);
            }
            else
            {
                var (value, afterValue) = ReadValueByType(data, current, elementType);
                current = afterValue;
                elements.Add(value);
            }
        }

        return (elements, current - startOffset);
    }

    private (object? Value, int Size) ParseInline46(byte[] data, int offset)
    {
        var startOffset = offset;
        var current = offset + 1;

        var (totalCount, next) = ReadVarint(data, current);
        current = next;
        if (totalCount is null)
        {
            return ("<error: invalid total count>", 1);
        }

        var pairCount = totalCount.Value / 2;
        var result = new BindictDict();

        for (ulong i = 0; i < pairCount && current < data.Length; i++)
        {
            var keyType = data[current++];
            var (keyValue, afterKey) = ReadValueByType(data, current, keyType);
            current = afterKey;

            if (current >= data.Length)
            {
                break;
            }
            var valueType = data[current++];
            var (valueValue, afterValue) = ReadValueByType(data, current, valueType);
            current = afterValue;

            result.Set(keyValue is BindictDict ? "<dict_key>" : keyValue, valueValue);
        }

        return (result, current - startOffset);
    }

    private (object? Value, int Size) ParseInline56(byte[] data, int offset)
    {
        var startOffset = offset;
        var current = offset + 1;

        if (current >= data.Length)
        {
            return (new BindictDict(), 1);
        }
        var keyType = data[current++];

        var (pairCount, next) = ReadVarint(data, current);
        current = next;
        if (pairCount is null)
        {
            return (new BindictDict(), 1);
        }

        var result = new BindictDict();
        for (ulong i = 0; i < pairCount.Value && current < data.Length; i++)
        {
            var (keyValue, afterKey) = ReadValueByType(data, current, keyType);
            current = afterKey;

            if (current >= data.Length)
            {
                break;
            }
            var valueType = data[current++];
            var (valueValue, afterValue) = ReadValueByType(data, current, valueType);
            current = afterValue;

            result.Set(keyValue is BindictDict ? "<dict_key>" : keyValue, valueValue);
        }

        return (result, current - startOffset);
    }

    private (object? Value, int Size) ParseInlineDict(byte[] data, int offset)
    {
        var startOffset = offset;
        var current = offset + 1;

        if (current + 1 >= data.Length)
        {
            return ("<error: invalid pair count>", 1);
        }
        var keyType = data[current++];
        var valueType = data[current++];

        var (pairCount, next) = ReadVarint(data, current);
        current = next;
        if (pairCount is null)
        {
            return ("<error: invalid pair count>", 1);
        }

        var result = new BindictDict();
        for (ulong i = 0; i < pairCount.Value && current < data.Length; i++)
        {
            var (keyValue, afterKey) = ReadValueByType(data, current, keyType);
            current = afterKey;
            var (valueValue, afterValue) = ReadValueByType(data, current, valueType);
            current = afterValue;
            result.Set(keyValue, valueValue);
        }

        return (result, current - startOffset);
    }

    private (object? Value, int Size) ParseKeyValueContainer(byte[] data, int offset)
    {
        var startOffset = offset;
        var current = offset + 1;

        var (pairCount, next) = ReadVarint(data, current);
        current = next;
        if (pairCount is null)
        {
            return ("<error: invalid pair count>", 1);
        }

        var actualPairs = pairCount.Value / 2;
        if (actualPairs == 0)
        {
            return (new List<object?>(), 1);
        }

        var elements = new List<object?>();
        for (ulong i = 0; i < actualPairs && current < data.Length; i++)
        {
            var keyType = data[current++];
            var (keyValue, afterKey) = ReadValueByType(data, current, keyType);
            current = afterKey;

            if (current >= data.Length)
            {
                break;
            }
            var valueType = data[current++];
            var (valueValue, afterValue) = ReadValueByType(data, current, valueType);
            current = afterValue;

            elements.Add(new BindictTuple([keyValue, valueValue]));
        }

        if (elements.Count == 1)
        {
            var pair = (BindictTuple)elements[0]!;
            var result = new BindictDict();
            result.Set(pair[0], pair[1]);
            return (result, current - startOffset);
        }

        return (elements, current - startOffset);
    }

    private (object? Value, int Size) ParseTuple(byte[] data, int offset)
    {
        var startOffset = offset;
        var current = offset + 1;

        if (current >= data.Length)
        {
            return ("<error: invalid element count>", 1);
        }
        var elementType = data[current++];

        var (elementCount, next) = ReadVarint(data, current);
        current = next;
        if (elementCount is null)
        {
            return ("<error: invalid element count>", 1);
        }

        var elements = new List<object?>();
        for (ulong i = 0; i < elementCount.Value && current < data.Length; i++)
        {
            if (elementType == 0x0B)
            {
                var (jumpOffset, afterJump) = ReadVarint(data, current);
                current = afterJump;
                if (jumpOffset is null)
                {
                    break;
                }
                var (jumped, _) = ParseAnyDataWithSize(data, AbsoluteOffset(jumpOffset.Value));
                elements.Add(jumped);
            }
            else
            {
                var (value, afterValue) = ReadValueByType(data, current, elementType);
                current = afterValue;
                elements.Add(value);
            }
        }

        return (new BindictTuple(elements), current - startOffset);
    }

    private (object? Value, int Size) ParseArray(byte[] data, int offset)
    {
        var startOffset = offset;
        var current = offset + 1;

        var (elementCount, next) = ReadVarint(data, current);
        current = next;
        if (elementCount is null)
        {
            return ("<error: invalid element count>", 1);
        }

        var elements = new List<object?>();
        for (ulong i = 0; i < elementCount.Value && current < data.Length; i++)
        {
            var elementType = data[current++];
            if (elementType == 0x0B)
            {
                var (jumpOffset, afterJump) = ReadVarint(data, current);
                current = afterJump;
                if (jumpOffset is null)
                {
                    break;
                }
                var (jumped, _) = ParseAnyDataWithSize(data, AbsoluteOffset(jumpOffset.Value));
                elements.Add(jumped);
            }
            else
            {
                var (value, afterValue) = ReadValueByType(data, current, elementType);
                current = afterValue;
                elements.Add(value);
            }
        }

        return (elements, current - startOffset);
    }

    private (object? Value, int Size) ParseMapnodeType1(byte[] data, int offset)
    {
        var startOffset = offset;
        var current = offset + 1;

        var (pairCount, next) = ReadVarint(data, current);
        current = next;
        if (pairCount is null)
        {
            return (new BindictDict(), 1);
        }

        var result = new BindictDict();
        for (ulong i = 0; i < pairCount.Value && current < data.Length; i++)
        {
            var keyType = data[current++];
            var (keyValue, afterKey) = ReadValueByType(data, current, keyType);
            current = afterKey;

            if (current >= data.Length)
            {
                break;
            }
            var valueType = data[current++];
            var (valueValue, afterValue) = ReadValueByType(data, current, valueType);
            current = afterValue;

            result.Set(keyValue is BindictDict ? "<dict_key>" : keyValue, valueValue);
        }

        return (result, current - startOffset);
    }

    private (object? Value, int Size) ParseMapnodeType16(byte[] data, int offset)
    {
        var startOffset = offset;
        var current = offset + 1;

        if (current >= data.Length)
        {
            return (new BindictDict(), 1);
        }
        var keyType = data[current++];

        var (pairCount, next) = ReadVarint(data, current);
        current = next;
        if (pairCount is null)
        {
            return (new BindictDict(), 1);
        }

        var result = new BindictDict();
        for (ulong i = 0; i < pairCount.Value && current < data.Length; i++)
        {
            var (keyValue, afterKey) = ReadValueByType(data, current, keyType);
            current = afterKey;

            if (current >= data.Length)
            {
                break;
            }
            var valueType = data[current++];
            var (valueValue, afterValue) = ReadValueByType(data, current, valueType);
            current = afterValue;

            result.Set(keyValue is BindictDict ? "<dict_key>" : keyValue, valueValue);
        }

        return (result, current - startOffset);
    }

    private (object? Value, int Size) ParseMapnodeType2(byte[] data, int offset)
    {
        var startOffset = offset;
        var current = offset + 1;

        if (current >= data.Length)
        {
            return (new BindictDict(), 1);
        }
        var valueType = data[current++];

        var (pairCount, next) = ReadVarint(data, current);
        current = next;
        if (pairCount is null)
        {
            return (new BindictDict(), 1);
        }

        var result = new BindictDict();
        for (ulong i = 0; i < pairCount.Value && current < data.Length; i++)
        {
            var keyType = data[current++];
            var (keyValue, afterKey) = ReadValueByType(data, current, keyType);
            current = afterKey;
            var (valueValue, afterValue) = ReadValueByType(data, current, valueType);
            current = afterValue;

            result.Set(keyValue is BindictDict ? "<dict_key>" : keyValue, valueValue);
        }

        return (result, current - startOffset);
    }

    private (object? Value, int Size) ParseMapnodeType3(byte[] data, int offset)
    {
        var startOffset = offset;
        var current = offset + 1;

        if (current + 1 >= data.Length)
        {
            return (new BindictDict(), 1);
        }
        var keyType = data[current++];
        var valueType = data[current++];

        var (pairCount, next) = ReadVarint(data, current);
        current = next;
        if (pairCount is null)
        {
            return (new BindictDict(), 1);
        }

        var result = new BindictDict();
        for (ulong i = 0; i < pairCount.Value && current < data.Length; i++)
        {
            var (keyValue, afterKey) = ReadValueByType(data, current, keyType);
            current = afterKey;
            var (valueValue, afterValue) = ReadValueByType(data, current, valueType);
            current = afterValue;

            result.Set(keyValue is BindictDict ? "<dict_key>" : keyValue, valueValue);
        }

        return (result, current - startOffset);
    }

    // ------------------------------------------------------------------
    // Key-definition based mapnodes (0x86 / 0x96 / 0xC6 / 0xD6)
    // ------------------------------------------------------------------

    private sealed record KeyDef(object? Name, byte Type);

    private (List<KeyDef>? Defs, ulong KeyCount, ulong BitmapBitSize) ParseKeyDefs(byte[] data, int offset)
    {
        var current = offset;

        var (keyCount, afterKeyCount) = ReadVarint(data, current);
        current = afterKeyCount;
        if (keyCount is null)
        {
            return (null, 0, 0);
        }

        var (bitmapBitSize, afterBitmapSize) = ReadVarint(data, current);
        current = afterBitmapSize;
        if (bitmapBitSize is null)
        {
            return (null, 0, 0);
        }

        var defs = new List<KeyDef>();
        for (ulong i = 0; i < keyCount.Value && current < data.Length; i++)
        {
            object? keyName;
            byte keyType;

            if (_hasStringPool)
            {
                var (nameIndex, afterIndex) = ReadVarint(data, current);
                current = afterIndex;
                if (nameIndex is null)
                {
                    break;
                }
                keyName = nameIndex.Value < (ulong)_strings.Count
                    ? _strings[(int)nameIndex.Value]
                    : $"<string_ref:{nameIndex.Value}>";

                if (current >= data.Length)
                {
                    break;
                }
                keyType = data[current++];
            }
            else
            {
                keyType = data[current++];
                var (nameValue, afterName) = ReadValueByType(data, current, keyType);
                current = afterName;
                keyName = nameValue;
            }

            defs.Add(new KeyDef(keyName, keyType));
        }

        return (defs, keyCount.Value, bitmapBitSize.Value);
    }

    private (object? Value, int Size) ParseMapnodeType4(byte[] data, int offset)
    {
        var startOffset = offset;
        var current = offset + 1;

        var (keyIndexOffset, next) = ReadVarint(data, current);
        current = next;
        if (keyIndexOffset is null)
        {
            return (new BindictDict(), 1);
        }

        var (defs, keyCount, bitmapBitSize) = ParseKeyDefs(data, AbsoluteOffset(keyIndexOffset.Value));
        if (defs is null || defs.Count == 0)
        {
            return (new BindictDict(), current - startOffset);
        }

        int maxIndex = (int)Math.Min(keyCount, (ulong)defs.Count);
        var usedKeyIndices = new List<int>();

        if (bitmapBitSize == 0)
        {
            for (var i = 0; i < maxIndex; i++)
            {
                usedKeyIndices.Add(i);
            }
        }
        else
        {
            var bitmapByteSize = (long)((bitmapBitSize + 7) / 8);
            var bitmap = new List<byte>();
            for (long i = 0; i < bitmapByteSize && current < data.Length; i++)
            {
                bitmap.Add(data[current++]);
            }

            var limit = Math.Min(bitmapBitSize, (ulong)maxIndex);
            var byteIndex = 0;
            var bitIndex = 0;
            for (ulong i = 0; i < limit; i++)
            {
                if (byteIndex < bitmap.Count && (bitmap[byteIndex] & (1 << bitIndex)) != 0)
                {
                    usedKeyIndices.Add((int)i);
                }
                bitIndex++;
                if (bitIndex >= 8)
                {
                    byteIndex++;
                    bitIndex = 0;
                }
            }

            if (keyCount > bitmapBitSize)
            {
                for (long i = (long)Math.Min(bitmapBitSize, (ulong)maxIndex); i < maxIndex; i++)
                {
                    usedKeyIndices.Add((int)i);
                }
            }
        }

        var result = new BindictDict();
        foreach (var keyIndex in usedKeyIndices)
        {
            if (keyIndex >= defs.Count)
            {
                continue;
            }
            if (current >= data.Length)
            {
                break;
            }

            var definition = defs[keyIndex];
            var (value, afterValue) = ReadValueByType(data, current, definition.Type);
            current = afterValue;
            result.Set(definition.Name, value);
        }

        return (result, current - startOffset);
    }

    private (object? Value, int Size) ParseMapnodeType5(byte[] data, int offset)
    {
        var startOffset = offset;
        var current = offset + 1;

        var (keyIndexOffset, afterKeyIndex) = ReadVarint(data, current);
        current = afterKeyIndex;
        if (keyIndexOffset is null)
        {
            return (new BindictDict(), 1);
        }

        var (bitmapOffset, afterBitmap) = ReadVarint(data, current);
        current = afterBitmap;
        if (bitmapOffset is null)
        {
            return (new BindictDict(), 1);
        }

        var (defs, keyCount, bitmapBitSize) = ParseKeyDefs(data, AbsoluteOffset(keyIndexOffset.Value));
        if (defs is null || defs.Count == 0)
        {
            return (new BindictDict(), current - startOffset);
        }

        int maxIndex = (int)Math.Min(keyCount, (ulong)defs.Count);
        var usedKeyIndices = new List<int>();

        if (bitmapBitSize == 0)
        {
            for (var i = 0; i < maxIndex; i++)
            {
                usedKeyIndices.Add(i);
            }
        }
        else
        {
            var bitmapAbsolute = AbsoluteOffset(bitmapOffset.Value);
            var bitmapByteSize = (long)((bitmapBitSize + 7) / 8);
            var bitmap = new List<byte>();
            var tempOffset = bitmapAbsolute;
            for (long i = 0; i < bitmapByteSize && tempOffset < data.Length; i++)
            {
                bitmap.Add(data[tempOffset++]);
            }

            var limit = Math.Min(bitmapBitSize, (ulong)maxIndex);
            var byteIndex = 0;
            var bitIndex = 0;
            for (ulong i = 0; i < limit; i++)
            {
                if (byteIndex < bitmap.Count && (bitmap[byteIndex] & (1 << bitIndex)) != 0)
                {
                    usedKeyIndices.Add((int)i);
                }
                bitIndex++;
                if (bitIndex >= 8)
                {
                    byteIndex++;
                    bitIndex = 0;
                }
            }

            if (keyCount > bitmapBitSize)
            {
                for (long i = (long)Math.Min(bitmapBitSize, (ulong)maxIndex); i < maxIndex; i++)
                {
                    usedKeyIndices.Add((int)i);
                }
            }
        }

        var result = new BindictDict();
        foreach (var keyIndex in usedKeyIndices)
        {
            if (keyIndex >= defs.Count)
            {
                continue;
            }
            if (current >= data.Length)
            {
                break;
            }

            var definition = defs[keyIndex];
            var (value, afterValue) = ReadValueByType(data, current, definition.Type);
            current = afterValue;
            result.Set(definition.Name, value);
        }

        return (result, current - startOffset);
    }

    // ------------------------------------------------------------------
    // Dictionary data / hash region
    // ------------------------------------------------------------------

    private sealed class HashItem(uint hash, uint offset)
    {
        public uint Hash { get; } = hash;

        public uint Offset { get; } = offset;

        public BindictDict? Data { get; set; }
    }

    private sealed record HashRegion(byte Marker, List<HashItem> Items);

    private HashRegion? ParseHashRegion(byte[] data)
    {
        if (_jumpBase + 4 > data.Length)
        {
            return null;
        }

        var hashOffsetRelative = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(_jumpBase, 4));
        var hashAbsolute = (long)_jumpBase + hashOffsetRelative;
        if (hashAbsolute >= data.Length)
        {
            return null;
        }

        var current = (int)hashAbsolute;
        var marker = data[current++];
        byte keyType = 0;
        byte valueType = 0;

        switch (marker)
        {
            case 0x56:
                if (current >= data.Length)
                {
                    return null;
                }
                keyType = data[current++];
                break;
            case 0x66:
                if (current >= data.Length)
                {
                    return null;
                }
                valueType = data[current++];
                break;
            case 0x76:
                if (current + 1 >= data.Length)
                {
                    return null;
                }
                keyType = data[current++];
                valueType = data[current++];
                break;
            default:
                return null;
        }

        var (dictCount, afterCount) = ReadVarint(data, current);
        current = afterCount;
        if (dictCount is null)
        {
            return null;
        }

        var items = new List<HashItem>();
        for (ulong i = 0; i < dictCount.Value; i++)
        {
            // Python's struct.unpack raises here; the caller turns that into None.
            if (current + 8 > data.Length)
            {
                return null;
            }

            var hash = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(current, 4));
            var itemOffset = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(current + 4, 4));
            current += 8;
            items.Add(new HashItem(hash, itemOffset));
        }

        foreach (var item in items)
        {
            var dataAbsolute = AbsoluteOffset(item.Offset);
            var entry = new BindictDict();

            switch (marker)
            {
                case 0x56:
                {
                    var (keyValue, afterKey) = ReadValueByType(data, dataAbsolute, keyType);
                    var itemValueType = afterKey < data.Length ? data[afterKey] : (byte)0;
                    var (valueValue, _) = ReadValueByType(data, afterKey + 1, itemValueType);
                    entry.Set(keyValue, valueValue);
                    break;
                }
                case 0x66:
                {
                    var itemKeyType = dataAbsolute < data.Length ? data[dataAbsolute] : (byte)0;
                    var (keyValue, afterKey) = ReadValueByType(data, dataAbsolute + 1, itemKeyType);
                    var (valueValue, _) = ReadValueByType(data, afterKey, valueType);
                    entry.Set(keyValue, valueValue);
                    break;
                }
                default:
                {
                    var (keyValue, afterKey) = ReadValueByType(data, dataAbsolute, keyType);
                    var (valueValue, _) = ReadValueByType(data, afterKey, valueType);
                    entry.Set(keyValue, valueValue);
                    break;
                }
            }

            item.Data = entry;
        }

        return new HashRegion(marker, items);
    }

    private BindictDict? ParseDictionaryData(byte[] data)
    {
        try
        {
            if (data.Length < 8)
            {
                return null;
            }

            var stringCount = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(0, 4));
            var offset = 8; // string count + padding word

            _hasStringPool = stringCount > 0;
            _strings.Clear();

            if (_hasStringPool)
            {
                var rawLengths = new List<long>();
                for (uint i = 0; i < stringCount && offset + 4 <= data.Length; i++)
                {
                    rawLengths.Add(BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset, 4)));
                    offset += 4;
                }

                var lengths = new List<long>(rawLengths.Count);
                for (var i = 0; i < rawLengths.Count; i++)
                {
                    lengths.Add(i == 0 ? rawLengths[0] : rawLengths[i] - rawLengths[i - 1]);
                }

                foreach (var length in lengths)
                {
                    var end = (long)offset + length;
                    if (end > data.Length)
                    {
                        break;
                    }
                    _strings.Add(DecodeText(Slice(data, offset, length)));
                    offset = (int)Math.Clamp(end, 0, int.MaxValue);
                }
            }

            _jumpBase = offset;

            var result = new BindictDict();
            if (_jumpBase + 4 > data.Length)
            {
                return result;
            }

            var hashRegion = ParseHashRegion(data);
            if (hashRegion is null)
            {
                return result;
            }

            foreach (var item in hashRegion.Items)
            {
                if (item.Data is null)
                {
                    continue;
                }
                foreach (var (key, value) in item.Data.Entries)
                {
                    result.Set(key, value);
                }
            }

            return result.Count > 0 ? SortDictKeys(result) as BindictDict : result;
        }
        catch (Exception exc)
        {
            Log.Debug($"bindict: dictionary parse failed: {exc.Message}");
            return null;
        }
    }

    /// <summary>Recursively sorts dictionary keys exactly like the Python helper.</summary>
    private static object? SortDictKeys(object? data)
    {
        if (data is not BindictDict source)
        {
            return data;
        }

        var normalized = new BindictDict();
        foreach (var (key, value) in source.Entries)
        {
            normalized.Set(key is BindictDict ? "<dict_key>" : key, value);
        }

        var numericKeys = new List<object?>();
        var otherKeys = new List<object?>();
        foreach (var (key, _) in normalized.Entries)
        {
            if (BindictValue.IsNumber(key))
            {
                numericKeys.Add(key);
            }
            else
            {
                otherKeys.Add(key);
            }
        }

        numericKeys.Sort(CompareNumeric);
        otherKeys.Sort(CompareOtherKeys);

        var sorted = new BindictDict();
        foreach (var key in numericKeys)
        {
            sorted.Set(key, SortDictKeys(normalized.Get(key)));
        }
        foreach (var key in otherKeys)
        {
            sorted.Set(key, SortDictKeys(normalized.Get(key)));
        }
        return sorted;
    }

    private static int CompareNumeric(object? left, object? right)
    {
        if ((left is bool or long or int) && (right is bool or long or int))
        {
            return ToInteger(left).CompareTo(ToInteger(right));
        }
        return ToDouble(left).CompareTo(ToDouble(right));
    }

    private static long ToInteger(object? value) => value switch
    {
        bool b => b ? 1 : 0,
        long l => l,
        int i => i,
        double d => (long)d,
        float f => (long)f,
        _ => 0,
    };

    private static double ToDouble(object? value) => value switch
    {
        bool b => b ? 1.0 : 0.0,
        long l => l,
        int i => i,
        double d => d,
        float f => f,
        _ => 0.0,
    };

    private static int CompareOtherKeys(object? left, object? right)
    {
        var rank = Rank(left).CompareTo(Rank(right));
        if (rank != 0)
        {
            return rank;
        }

        return Rank(left) switch
        {
            0 => CompareTuples((BindictTuple)left!, (BindictTuple)right!),
            1 => string.CompareOrdinal((string)left!, (string)right!),
            _ => string.CompareOrdinal(BindictValue.PyStr(left), BindictValue.PyStr(right)),
        };
    }

    private static int Rank(object? value) => value switch
    {
        BindictTuple => 0,
        string => 1,
        _ => 2,
    };

    private static int CompareTuples(BindictTuple left, BindictTuple right)
    {
        var shared = Math.Min(left.Count, right.Count);
        for (var i = 0; i < shared; i++)
        {
            var result = CompareValues(left[i], right[i]);
            if (result != 0)
            {
                return result;
            }
        }
        return left.Count.CompareTo(right.Count);
    }

    private static int CompareValues(object? left, object? right)
    {
        if (BindictValue.IsNumber(left) && BindictValue.IsNumber(right))
        {
            return CompareNumeric(left, right);
        }
        if (left is string leftText && right is string rightText)
        {
            return string.CompareOrdinal(leftText, rightText);
        }
        if (left is BindictTuple leftTuple && right is BindictTuple rightTuple)
        {
            return CompareTuples(leftTuple, rightTuple);
        }
        return string.CompareOrdinal(BindictValue.PyStr(left), BindictValue.PyStr(right));
    }

    // ------------------------------------------------------------------
    // Canonical JSON
    // ------------------------------------------------------------------

    private static void WriteJson(StringBuilder builder, object? value, bool pretty, int depth)
    {
        switch (value)
        {
            case null:
                WriteObjectStart(builder, pretty, depth);
                WriteName(builder, "k", pretty);
                WriteQuoted(builder, "none");
                WriteObjectEnd(builder, pretty, depth);
                return;
            case bool flag:
                WriteTagged(builder, "bool", flag ? "true" : "false", pretty, depth);
                return;
            case string text:
                WriteTaggedQuoted(builder, "str", text, pretty, depth);
                return;
            case long integer:
                WriteTaggedQuoted(builder, "int", integer.ToString(CultureInfo.InvariantCulture), pretty, depth);
                return;
            case int smallInteger:
                WriteTaggedQuoted(builder, "int", smallInteger.ToString(CultureInfo.InvariantCulture), pretty, depth);
                return;
            case double doubleValue:
                WriteTaggedQuoted(builder, "float", BindictValue.FloatRepr(doubleValue), pretty, depth);
                return;
            case float singleValue:
                WriteTaggedQuoted(builder, "float", BindictValue.FloatRepr(singleValue), pretty, depth);
                return;
            case byte[] bytes:
                WriteTaggedQuoted(builder, "bytes", Convert.ToHexString(bytes).ToLowerInvariant(), pretty, depth);
                return;
            case BindictTuple tuple:
                WriteTaggedArray(builder, "tuple", tuple.Select(item => item), pretty, depth);
                return;
            case BindictSet set:
                WriteTaggedSet(builder, set, pretty, depth);
                return;
            case BindictDict dictionary:
                WriteTaggedDict(builder, dictionary.Entries, pretty, depth);
                return;
            case IDictionary map:
                WriteTaggedDict(builder, MapEntries(map), pretty, depth);
                return;
            case IList list:
                WriteTaggedArray(builder, "list", list.Cast<object?>(), pretty, depth);
                return;
            default:
                Log.Debug($"bindict: unsupported JSON value of type {value.GetType().FullName}");
                var fallback = Convert.ToHexString(Encoding.UTF8.GetBytes(value.ToString() ?? string.Empty))
                    .ToLowerInvariant();
                WriteTaggedQuoted(builder, "bytes", fallback, pretty, depth);
                return;
        }
    }

    private static IEnumerable<KeyValuePair<object?, object?>> MapEntries(IDictionary map)
    {
        foreach (DictionaryEntry entry in map)
        {
            yield return new KeyValuePair<object?, object?>(entry.Key, entry.Value);
        }
    }

    private static void WriteTagged(StringBuilder builder, string kind, string rawValue, bool pretty, int depth)
    {
        WriteObjectStart(builder, pretty, depth);
        WriteName(builder, "k", pretty);
        WriteQuoted(builder, kind);
        builder.Append(',');
        NewLine(builder, pretty, depth + 1);
        WriteName(builder, "v", pretty);
        builder.Append(rawValue);
        WriteObjectEnd(builder, pretty, depth);
    }

    private static void WriteTaggedQuoted(StringBuilder builder, string kind, string text, bool pretty, int depth)
    {
        WriteObjectStart(builder, pretty, depth);
        WriteName(builder, "k", pretty);
        WriteQuoted(builder, kind);
        builder.Append(',');
        NewLine(builder, pretty, depth + 1);
        WriteName(builder, "v", pretty);
        WriteQuoted(builder, text);
        WriteObjectEnd(builder, pretty, depth);
    }

    private static void WriteTaggedArray(StringBuilder builder, string kind, IEnumerable<object?> items, bool pretty, int depth)
    {
        WriteObjectStart(builder, pretty, depth);
        WriteName(builder, "k", pretty);
        WriteQuoted(builder, kind);
        builder.Append(',');
        NewLine(builder, pretty, depth + 1);
        WriteName(builder, "v", pretty);
        builder.Append('[');
        WriteArrayItems(builder, items, pretty, depth + 2);
        builder.Append(']');
        WriteObjectEnd(builder, pretty, depth);
    }

    private static void WriteTaggedSet(StringBuilder builder, BindictSet set, bool pretty, int depth)
    {
        var ordered = set
            .Select(item => (Item: item, Text: ToCanonicalJson(item)))
            .OrderBy(pair => pair.Text, StringComparer.Ordinal)
            .Select(pair => pair.Item);
        WriteTaggedArray(builder, "set", ordered, pretty, depth);
    }

    private static void WriteTaggedDict(StringBuilder builder, IEnumerable<KeyValuePair<object?, object?>> entries,
        bool pretty, int depth)
    {
        WriteObjectStart(builder, pretty, depth);
        WriteName(builder, "k", pretty);
        WriteQuoted(builder, "dict");
        builder.Append(',');
        NewLine(builder, pretty, depth + 1);
        WriteName(builder, "v", pretty);
        builder.Append('[');

        var first = true;
        foreach (var (key, value) in entries)
        {
            if (!first)
            {
                builder.Append(',');
            }
            first = false;
            NewLine(builder, pretty, depth + 2);
            builder.Append('[');
            NewLine(builder, pretty, depth + 3);
            WriteJson(builder, key, pretty, depth + 3);
            builder.Append(',');
            NewLine(builder, pretty, depth + 3);
            WriteJson(builder, value, pretty, depth + 3);
            NewLine(builder, pretty, depth + 2);
            builder.Append(']');
        }

        if (!first)
        {
            NewLine(builder, pretty, depth + 1);
        }
        builder.Append(']');
        WriteObjectEnd(builder, pretty, depth);
    }

    private static void WriteArrayItems(StringBuilder builder, IEnumerable<object?> items, bool pretty, int depth)
    {
        var first = true;
        foreach (var item in items)
        {
            if (!first)
            {
                builder.Append(',');
            }
            first = false;
            NewLine(builder, pretty, depth);
            WriteJson(builder, item, pretty, depth);
        }
        if (!first)
        {
            NewLine(builder, pretty, depth - 1);
        }
    }

    private static void WriteObjectStart(StringBuilder builder, bool pretty, int depth)
    {
        builder.Append('{');
        NewLine(builder, pretty, depth + 1);
    }

    private static void WriteObjectEnd(StringBuilder builder, bool pretty, int depth)
    {
        NewLine(builder, pretty, depth);
        builder.Append('}');
    }

    private static void NewLine(StringBuilder builder, bool pretty, int depth)
    {
        if (!pretty)
        {
            return;
        }
        builder.Append('\n');
        builder.Append(' ', depth * 2);
    }

    private static void WriteName(StringBuilder builder, string name, bool pretty)
    {
        WriteQuoted(builder, name);
        builder.Append(':');
        if (pretty)
        {
            builder.Append(' ');
        }
    }

    private static void WriteQuoted(StringBuilder builder, string text)
    {
        builder.Append('"');
        foreach (var character in text)
        {
            switch (character)
            {
                case '"':
                    builder.Append("\\\"");
                    break;
                case '\\':
                    builder.Append("\\\\");
                    break;
                case '\b':
                    builder.Append("\\b");
                    break;
                case '\f':
                    builder.Append("\\f");
                    break;
                case '\n':
                    builder.Append("\\n");
                    break;
                case '\r':
                    builder.Append("\\r");
                    break;
                case '\t':
                    builder.Append("\\t");
                    break;
                default:
                    if (character < 0x20)
                    {
                        builder.Append("\\u").Append(((int)character).ToString("x4", CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        builder.Append(character);
                    }
                    break;
            }
        }
        builder.Append('"');
    }
}
