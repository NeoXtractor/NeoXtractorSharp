using System.Buffers.Binary;
using System.Text;

namespace NeoXtractor.Core.Cocos;

/// <summary>A position inside a FlatBuffer payload (flatbuffers.table.Table).</summary>
internal sealed class FlatBufferTable
{
    public FlatBufferTable(byte[] buffer, int position)
    {
        Buffer = buffer;
        Position = position;
    }

    public byte[] Buffer { get; }

    public int Position { get; }
}

/// <summary>
/// Minimal read-only FlatBuffers accessor mirroring flatbuffers.table.Table and the
/// FlatBufferReader from gui/widgets/viewers/cocos_viewer/cocos_parser.py.
/// Every read is bounds checked; malformed data yields null/default instead of throwing.
/// </summary>
internal sealed class FlatBufferReader
{
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: false);

    private readonly byte[] _payload;

    public FlatBufferReader(byte[] payload) => _payload = payload ?? [];

    public FlatBufferTable? Root()
    {
        if (_payload.Length < 4)
        {
            return null;
        }

        uint position = BinaryPrimitives.ReadUInt32LittleEndian(_payload);
        if (position > (uint)(_payload.Length - 4))
        {
            return null;
        }

        return new FlatBufferTable(_payload, (int)position);
    }

    public string? String(FlatBufferTable? table, int slot)
    {
        int offset = SlotOffset(table, slot);
        if (table is null || offset == 0)
        {
            return null;
        }

        int fieldPosition = table.Position + offset;
        if (!TryReadUInt32(fieldPosition, out uint relative))
        {
            return null;
        }

        long stringPosition = (long)fieldPosition + relative;
        if (stringPosition < 0 || stringPosition > _payload.Length - 4)
        {
            return null;
        }

        if (!TryReadUInt32((int)stringPosition, out uint length) ||
            length > int.MaxValue ||
            stringPosition + 4 + length > _payload.Length)
        {
            return null;
        }

        return Utf8.GetString(_payload, (int)stringPosition + 4, (int)length);
    }

    public FlatBufferTable? Table(FlatBufferTable? table, int slot)
    {
        int offset = SlotOffset(table, slot);
        if (table is null || offset == 0)
        {
            return null;
        }

        int fieldPosition = table.Position + offset;
        if (!TryReadUInt32(fieldPosition, out uint relative))
        {
            return null;
        }

        long target = (long)fieldPosition + relative;
        if (target < 0 || target > _payload.Length - 4)
        {
            return null;
        }

        return new FlatBufferTable(_payload, (int)target);
    }

    public List<FlatBufferTable> VectorTables(FlatBufferTable? table, int slot)
    {
        var result = new List<FlatBufferTable>();
        if (!TryGetVector(table, slot, 4, out int start, out int length))
        {
            return result;
        }

        for (int index = 0; index < length; index++)
        {
            int elementPosition = start + index * 4;
            if (!TryReadUInt32(elementPosition, out uint relative))
            {
                continue;
            }

            long target = (long)elementPosition + relative;
            if (target < 0 || target > _payload.Length - 4)
            {
                continue;
            }

            result.Add(new FlatBufferTable(_payload, (int)target));
        }

        return result;
    }

    public List<string> VectorStrings(FlatBufferTable? table, int slot)
    {
        var result = new List<string>();
        if (!TryGetVector(table, slot, 4, out int start, out int length))
        {
            return result;
        }

        for (int index = 0; index < length; index++)
        {
            int elementPosition = start + index * 4;
            if (!TryReadUInt32(elementPosition, out uint relative))
            {
                result.Add(string.Empty);
                continue;
            }

            long stringPosition = (long)elementPosition + relative;
            if (stringPosition < 0 || stringPosition > _payload.Length - 4 ||
                !TryReadUInt32((int)stringPosition, out uint stringLength) ||
                stringLength > int.MaxValue ||
                stringPosition + 4 + stringLength > _payload.Length)
            {
                result.Add(string.Empty);
                continue;
            }

            result.Add(Utf8.GetString(_payload, (int)stringPosition + 4, (int)stringLength));
        }

        return result;
    }

    public int Int32(FlatBufferTable? table, int slot, int defaultValue = 0)
    {
        int offset = SlotOffset(table, slot);
        if (table is null || offset == 0)
        {
            return defaultValue;
        }

        return TryReadInt32(table.Position + offset, out int value) ? value : defaultValue;
    }

    public int UInt8(FlatBufferTable? table, int slot, int defaultValue = 0)
    {
        int offset = SlotOffset(table, slot);
        if (table is null || offset == 0)
        {
            return defaultValue;
        }

        int position = table.Position + offset;
        return position >= 0 && position < _payload.Length ? _payload[position] : defaultValue;
    }

    public bool Bool(FlatBufferTable? table, int slot, bool defaultValue = false) =>
        UInt8(table, slot, defaultValue ? 1 : 0) != 0;

    public double Float32(FlatBufferTable? table, int slot, double defaultValue = 0.0)
    {
        int offset = SlotOffset(table, slot);
        if (table is null || offset == 0)
        {
            return defaultValue;
        }

        int position = table.Position + offset;
        if (position < 0 || position > _payload.Length - 4)
        {
            return defaultValue;
        }

        float value = BinaryPrimitives.ReadSingleLittleEndian(_payload.AsSpan(position, 4));
        return Round4(value);
    }

    public System.Text.Json.Nodes.JsonObject? StructFloats(FlatBufferTable? table, int slot, int size, string[] names)
    {
        int offset = SlotOffset(table, slot);
        if (table is null || offset == 0)
        {
            return null;
        }

        int position = table.Position + offset;
        if (position < 0 || position > _payload.Length - (long)size * 4)
        {
            return null;
        }

        var values = new System.Text.Json.Nodes.JsonObject();
        for (int index = 0; index < size && index < names.Length; index++)
        {
            float value = BinaryPrimitives.ReadSingleLittleEndian(_payload.AsSpan(position + index * 4, 4));
            values[names[index]] = Round4(value);
        }

        return values;
    }

    public System.Text.Json.Nodes.JsonObject? Color(FlatBufferTable? table, int slot)
    {
        int offset = SlotOffset(table, slot);
        if (table is null || offset == 0)
        {
            return null;
        }

        int position = table.Position + offset;
        if (position < 0 || position > _payload.Length - 4)
        {
            return null;
        }

        return new System.Text.Json.Nodes.JsonObject
        {
            ["a"] = _payload[position],
            ["r"] = _payload[position + 1],
            ["g"] = _payload[position + 2],
            ["b"] = _payload[position + 3],
        };
    }

    private int SlotOffset(FlatBufferTable? table, int slot)
    {
        if (table is null || slot < 0)
        {
            return 0;
        }

        int position = table.Position;
        if (!TryReadInt32(position, out int soffset))
        {
            return 0;
        }

        long vtable = (long)position - soffset;
        if (vtable < 0 || vtable > _payload.Length - 2)
        {
            return 0;
        }

        if (!TryReadUInt16((int)vtable, out ushort vtableEnd))
        {
            return 0;
        }

        if (slot >= vtableEnd)
        {
            return 0;
        }

        return TryReadUInt16((int)vtable + slot, out ushort offset) ? offset : 0;
    }

    private bool TryGetVector(FlatBufferTable? table, int slot, int elementWidth, out int dataStart, out int length)
    {
        dataStart = 0;
        length = 0;

        int offset = SlotOffset(table, slot);
        if (table is null || offset == 0)
        {
            return false;
        }

        int fieldPosition = table.Position + offset;
        if (!TryReadUInt32(fieldPosition, out uint relative))
        {
            return false;
        }

        long lengthPosition = (long)fieldPosition + relative;
        if (lengthPosition < 0 || lengthPosition > _payload.Length - 4)
        {
            return false;
        }

        if (!TryReadUInt32((int)lengthPosition, out uint count) || count > int.MaxValue)
        {
            return false;
        }

        long start = lengthPosition + 4;
        if (start + (long)count * elementWidth > _payload.Length)
        {
            return false;
        }

        dataStart = (int)start;
        length = (int)count;
        return true;
    }

    private bool TryReadUInt16(int offset, out ushort value)
    {
        if (offset < 0 || offset > _payload.Length - 2)
        {
            value = 0;
            return false;
        }

        value = BinaryPrimitives.ReadUInt16LittleEndian(_payload.AsSpan(offset, 2));
        return true;
    }

    private bool TryReadUInt32(int offset, out uint value)
    {
        if (offset < 0 || offset > _payload.Length - 4)
        {
            value = 0;
            return false;
        }

        value = BinaryPrimitives.ReadUInt32LittleEndian(_payload.AsSpan(offset, 4));
        return true;
    }

    private bool TryReadInt32(int offset, out int value)
    {
        if (offset < 0 || offset > _payload.Length - 4)
        {
            value = 0;
            return false;
        }

        value = BinaryPrimitives.ReadInt32LittleEndian(_payload.AsSpan(offset, 4));
        return true;
    }

    private static double Round4(float value) => Math.Round((double)value, 4, MidpointRounding.ToEven);
}
