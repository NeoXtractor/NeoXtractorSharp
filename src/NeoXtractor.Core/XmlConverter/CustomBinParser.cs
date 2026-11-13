using System.Text;

namespace NeoXtractor.Core.XmlConverter;

/// <summary>One element tag definition and its child count (parse_handler.py element_tags).</summary>
public sealed record CustomBinElementTag(string Tag, int ChildCount);

/// <summary>
/// Attribute bag that keeps insertion order and Python dict overwrite semantics.
/// </summary>
public sealed class CustomBinAttributeMap
{
    private readonly List<KeyValuePair<string, string>> _items = [];
    private readonly Dictionary<string, int> _index = new(StringComparer.Ordinal);

    public IReadOnlyList<KeyValuePair<string, string>> Items => _items;

    public void Set(string key, string value)
    {
        if (_index.TryGetValue(key, out var index))
        {
            _items[index] = new KeyValuePair<string, string>(key, value);
            return;
        }
        _index[key] = _items.Count;
        _items.Add(new KeyValuePair<string, string>(key, value));
    }
}

/// <summary>Parsed custom binary XML document.</summary>
public sealed class CustomBinDocument
{
    public List<CustomBinElementTag> ElementTags { get; } = [];
    public List<CustomBinAttributeMap> AttributeMap { get; } = [];
}

/// <summary>
/// Parser for the custom binary XML layout handled by core/xml_converter
/// (magic C1 59 41 0D, element/attribute definition pools, then node data).
/// </summary>
public static class CustomBinParser
{
    public static ReadOnlySpan<byte> Magic => new byte[] { 0xC1, 0x59, 0x41, 0x0D };

    /// <summary>Mirrors parse_handler.readUnknownLenInt.</summary>
    public static uint ReadUnknownLenInt(IReadOnlyList<byte> value)
    {
        var bytes = value.ToArray();
        return bytes.Length switch
        {
            1 => CustomBinByteHandler.ReadUInt8(bytes),
            2 => CustomBinByteHandler.ReadUInt16(bytes),
            4 => CustomBinByteHandler.ReadUInt32(bytes),
            8 => (uint)CustomBinByteHandler.ReadUInt64(bytes),
            _ => throw new ArgumentException("Unsupported parameter amount format"),
        };
    }

    public static CustomBinDocument ParseCustomBinFormat(byte[] data)
    {
        using var stream = new MemoryStream(data, writable: false);
        var magic = CustomBinByteHandler.ReadExactly(stream, 4);
        if (!magic.AsSpan().SequenceEqual(Magic))
        {
            throw new InvalidDataException("Invalid file format");
        }

        CustomBinByteHandler.ReadExactly(stream, 8); // uint64 - file_size

        var elementDefAmount = CustomBinByteHandler.ReadLeb128(stream);
        var elementList = ReadParameters(elementDefAmount, stream);

        var attributeDefAmount = CustomBinByteHandler.ReadLeb128(stream);
        var attributeList = ReadParameters(attributeDefAmount, stream);

        CustomBinByteHandler.ReadExactly(stream, 8); // uint64 - attribute offset

        var tagAmount = CustomBinByteHandler.ReadLeb128(stream);
        var document = new CustomBinDocument();

        for (var i = 0; i < tagAmount; i++)
        {
            var elementId = CustomBinByteHandler.ReadLeb128(stream);
            var childCount = CustomBinByteHandler.ReadLeb128(stream);
            if (elementId < 0 || elementId >= elementList.Count)
            {
                throw new InvalidDataException($"element id {elementId} out of range");
            }
            document.ElementTags.Add(new CustomBinElementTag(elementList[elementId], childCount));
        }

        for (var elementNumber = 0; elementNumber < tagAmount; elementNumber++)
        {
            var attributes = new CustomBinAttributeMap();
            var attributeAmount = CustomBinByteHandler.ReadExactly(stream, 1)[0];
            for (var attributeNumber = 0; attributeNumber < attributeAmount; attributeNumber++)
            {
                var attributeId = CustomBinByteHandler.ReadExactly(stream, 1)[0];
                var dataType = CustomBinByteHandler.ReadExactly(stream, 1)[0];
                var value = ReadAttribute(dataType, stream);
                if (attributeId >= attributeList.Count)
                {
                    throw new InvalidDataException($"attribute id {attributeId} out of range");
                }
                attributes.Set(attributeList[attributeId], value);
            }

            var ending = CustomBinByteHandler.ReadExactly(stream, 2);
            if (ending[0] != 0x01 || ending[1] != 0x00)
            {
                throw new InvalidDataException($"Unexpected tag ending flag on offset: {stream.Position}");
            }
            document.AttributeMap.Add(attributes);
        }

        return document;
    }

    private static List<string> ReadParameters(int parameterAmount, Stream stream)
    {
        var parameters = new List<string>(parameterAmount);
        for (var i = 0; i < parameterAmount; i++)
        {
            var nameBytes = new List<byte>();
            while (true)
            {
                var read = stream.ReadByte();
                if (read < 0)
                {
                    throw new EndOfStreamException("unterminated parameter name");
                }
                if (read == 0)
                {
                    break;
                }
                nameBytes.Add((byte)read);
            }
            parameters.Add(DecodeParameterName(nameBytes));
        }
        return parameters;
    }

    /// <summary>
    /// Python decodes each name byte separately as UTF-8, so names are ASCII-only;
    /// reproduce the resulting failure for non-ASCII bytes.
    /// </summary>
    private static string DecodeParameterName(List<byte> bytes)
    {
        var builder = new StringBuilder(bytes.Count);
        var strictAscii = Encoding.GetEncoding(
            "us-ascii",
            EncoderFallback.ExceptionFallback,
            DecoderFallback.ExceptionFallback);
        foreach (var value in bytes)
        {
            try
            {
                builder.Append(strictAscii.GetString([value]));
            }
            catch (DecoderFallbackException exception)
            {
                Infrastructure.Log.Error($"Could not decode parameter name byte 0x{value:X2}: {exception.Message}");
                throw new InvalidDataException($"Could not decode parameter name byte 0x{value:X2}", exception);
            }
        }
        return builder.ToString();
    }

    private static string ReadAttribute(byte dataType, Stream stream) => dataType switch
    {
        0x01 or 0x03 => CustomBinAttributeFunctions.StringAttribute(stream),
        0x02 => CustomBinAttributeFunctions.UnsignedInteger32Attribute(stream),
        0x05 => CustomBinAttributeFunctions.SignedInteger32Attribute(stream),
        0x06 => CustomBinAttributeFunctions.MatrixAttribute(stream),
        0x08 => CustomBinAttributeFunctions.UnsignedInteger64Attribute(stream),
        _ => throw UnknownDataType(dataType),
    };

    private static InvalidDataException UnknownDataType(byte dataType)
    {
        Infrastructure.Log.Error($"Unknown data type code: {dataType:X2} // Skipping..");
        return new InvalidDataException(string.Empty);
    }
}
