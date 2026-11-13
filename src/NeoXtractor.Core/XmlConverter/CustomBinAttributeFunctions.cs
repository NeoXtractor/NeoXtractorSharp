using System.Globalization;
using System.Text;

namespace NeoXtractor.Core.XmlConverter;

/// <summary>Attribute value readers (xml_converter/sub_parse_handler/attributeFunctions.py).</summary>
public static class CustomBinAttributeFunctions
{
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    // \x01 / \x03
    public static string StringAttribute(Stream stream)
    {
        var collected = new List<byte>();
        while (true)
        {
            var read = stream.ReadByte();
            if (read < 0)
            {
                // Python loops forever on truncated input; fail fast instead.
                throw new EndOfStreamException("unterminated string attribute");
            }
            if (read == 0)
            {
                break;
            }
            collected.Add((byte)read);
        }

        try
        {
            return StrictUtf8.GetString(collected.ToArray());
        }
        catch (Exception exception)
        {
            Infrastructure.Log.Error($"Could not decode: {Convert.ToHexString(collected.ToArray())} : {exception.Message}");
            throw new InvalidDataException(
                $"Could not decode: {Convert.ToHexString(collected.ToArray())} : {exception.Message}", exception);
        }
    }

    // \x02
    public static string UnsignedInteger32Attribute(Stream stream) =>
        CustomBinByteHandler.ReadUInt32(CustomBinByteHandler.ReadExactly(stream, 4))
            .ToString(CultureInfo.InvariantCulture);

    // \x05
    public static string SignedInteger32Attribute(Stream stream) =>
        CustomBinByteHandler.ReadInt32Compat(CustomBinByteHandler.ReadExactly(stream, 4))
            .ToString(CultureInfo.InvariantCulture);

    // \x06
    public static string MatrixAttribute(Stream stream)
    {
        var matrixSize = CustomBinByteHandler.ReadUInt32(CustomBinByteHandler.ReadExactly(stream, 4));
        var matrix = new string[checked((int)matrixSize)];
        for (var i = 0; i < matrix.Length; i++)
        {
            var value = CustomBinByteHandler.ReadFloat32(CustomBinByteHandler.ReadExactly(stream, 4));
            matrix[i] = value.ToString("F4", CultureInfo.InvariantCulture);
        }
        return string.Join(",", matrix);
    }

    // \x08
    public static string UnsignedInteger64Attribute(Stream stream) =>
        CustomBinByteHandler.ReadUInt64(CustomBinByteHandler.ReadExactly(stream, 8))
            .ToString(CultureInfo.InvariantCulture);
}
