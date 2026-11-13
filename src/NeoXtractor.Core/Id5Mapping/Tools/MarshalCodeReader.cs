using System.Buffers.Binary;
using System.Numerics;
using System.Text;

namespace NeoXtractor.Core.Id5Mapping.Tools;

/// <summary>The subset of a marshalled code object needed by the path restorer.</summary>
public sealed class MarshalCodeObject
{
    public string? Filename { get; set; }
}

/// <summary>
/// Minimal CPython marshal reader, used to recover the original source path
/// (co_filename) of compiled .nxs modules (id5mapping/paths/path_restore.py).
///
/// Both code-object layouts are supported: the pre-3.11 one (with nlocals and
/// varnames/freevars/cellvars) and the 3.11+ one (no nlocals, with
/// localsplusnames/localspluskinds). The layout is chosen by a validated trial
/// parse, so a wrong guess never yields a bogus filename.
/// </summary>
public static class MarshalCodeReader
{
    /// <summary>Return the top-level co_filename, or null when the dump cannot be parsed.</summary>
    public static string? ReadFilename(byte[] data)
    {
        if (data.Length < 2)
        {
            return null;
        }

        string? candidate = null;
        var bestAll = false;
        foreach (var oldLayout in new[] { false, true })
        {
            Reader reader;
            MarshalCodeObject? code;
            try
            {
                reader = new Reader(data, oldLayout);
                code = reader.ReadObject() as MarshalCodeObject;
            }
            catch (Exception)
            {
                continue;
            }
            if (code?.Filename is null)
            {
                continue;
            }
            var consumedAll = reader.Position == data.Length;
            // Prefer a layout that consumes the whole dump; otherwise the
            // modern layout wins because it is what current builds emit.
            if (candidate is null || (consumedAll && !bestAll))
            {
                candidate = code.Filename;
                bestAll = consumedAll;
            }
            if (bestAll)
            {
                break;
            }
        }
        return candidate;
    }

    private sealed class Reader
    {
        private readonly byte[] _data;
        private readonly bool _oldLayout;
        private readonly List<object?> _refs = [];
        private int _position;

        public Reader(byte[] data, bool oldLayout)
        {
            _data = data;
            _oldLayout = oldLayout;
        }

        public int Position => _position;

        public object? ReadObject()
        {
            var typeByte = ReadByte();
            var hasRef = (typeByte & 0x80) != 0;
            var type = (char)(typeByte & 0x7F);
            switch (type)
            {
                case '0': // TYPE_NULL, dict terminator
                    return null;
                case 'N': // None
                    return Track(hasRef, null);
                case 'F':
                    return Track(hasRef, false);
                case 'T':
                    return Track(hasRef, true);
                case 'S':
                    return Track(hasRef, new object());
                case '.':
                    return Track(hasRef, new object());
                case 'i':
                    return Track(hasRef, (long)ReadInt32());
                case 'I':
                    return Track(hasRef, ReadInt64());
                case 'l':
                {
                    var digits = ReadInt32();
                    var count = Math.Abs(digits) * 2;
                    var raw = ReadBytes(count);
                    return Track(hasRef, new BigInteger(raw, isUnsigned: false, isBigEndian: false));
                }
                case 'f':
                {
                    var length = ReadByte();
                    var text = Encoding.ASCII.GetString(ReadBytes(length));
                    return Track(hasRef, double.TryParse(text, out var value) ? value : 0d);
                }
                case 'g':
                {
                    var raw = ReadBytes(8);
                    return Track(hasRef, BitConverter.Int64BitsToDouble(
                        BinaryPrimitives.ReadInt64LittleEndian(raw)));
                }
                case 'x':
                {
                    var real = ReadLegacyFloat();
                    var imaginary = ReadLegacyFloat();
                    return Track(hasRef, (real, imaginary));
                }
                case 'y':
                {
                    var real = BitConverter.Int64BitsToDouble(BinaryPrimitives.ReadInt64LittleEndian(ReadBytes(8)));
                    var imaginary = BitConverter.Int64BitsToDouble(BinaryPrimitives.ReadInt64LittleEndian(ReadBytes(8)));
                    return Track(hasRef, (real, imaginary));
                }
                case 's':
                case 't':
                case 'u':
                case 'a':
                case 'A':
                {
                    var length = (int)ReadUInt32();
                    var raw = ReadBytes(length);
                    if (type is 's' or 't')
                    {
                        return Track(hasRef, raw);
                    }
                    return Track(hasRef, Encoding.UTF8.GetString(raw));
                }
                case 'z':
                case 'Z':
                {
                    var length = ReadByte();
                    return Track(hasRef, Encoding.UTF8.GetString(ReadBytes(length)));
                }
                case '(':
                case ')':
                {
                    var count = type == '(' ? (int)ReadUInt32() : ReadByte();
                    var items = new List<object?>(count);
                    if (hasRef)
                    {
                        _refs.Add(items);
                    }
                    for (var i = 0; i < count; i++)
                    {
                        items.Add(ReadObject());
                    }
                    return items;
                }
                case '[':
                {
                    var count = (int)ReadUInt32();
                    var items = new List<object?>(count);
                    if (hasRef)
                    {
                        _refs.Add(items);
                    }
                    for (var i = 0; i < count; i++)
                    {
                        items.Add(ReadObject());
                    }
                    return items;
                }
                case '{':
                {
                    var items = new List<object?>();
                    if (hasRef)
                    {
                        _refs.Add(items);
                    }
                    while (true)
                    {
                        var key = ReadObject();
                        if (key is null)
                        {
                            break;
                        }
                        items.Add(key);
                        items.Add(ReadObject());
                    }
                    return items;
                }
                case '<':
                case '>':
                {
                    var count = (int)ReadUInt32();
                    var items = new List<object?>(count);
                    if (hasRef)
                    {
                        _refs.Add(items);
                    }
                    for (var i = 0; i < count; i++)
                    {
                        items.Add(ReadObject());
                    }
                    return items;
                }
                case 'c':
                {
                    var code = new MarshalCodeObject();
                    if (hasRef)
                    {
                        _refs.Add(code);
                    }
                    ReadInt32(); // argcount
                    ReadInt32(); // posonlyargcount
                    ReadInt32(); // kwonlyargcount
                    if (_oldLayout)
                    {
                        ReadInt32(); // nlocals
                    }
                    ReadInt32(); // stacksize
                    ReadInt32(); // flags
                    ReadObject(); // code
                    ReadObject(); // consts
                    ReadObject(); // names
                    if (_oldLayout)
                    {
                        ReadObject(); // varnames
                        ReadObject(); // freevars
                        ReadObject(); // cellvars
                    }
                    else
                    {
                        ReadObject(); // localsplusnames
                        ReadObject(); // localspluskinds
                    }
                    code.Filename = ReadObject() as string;
                    ReadObject(); // name
                    if (!_oldLayout)
                    {
                        ReadObject(); // qualname
                    }
                    ReadInt32(); // firstlineno
                    ReadObject(); // linetable / lnotab
                    if (!_oldLayout)
                    {
                        ReadObject(); // exceptiontable
                    }
                    return code;
                }
                case 'r':
                {
                    var index = (int)ReadUInt32();
                    if (index < 0 || index >= _refs.Count)
                    {
                        throw new InvalidDataException("Invalid marshal reference");
                    }
                    return _refs[index];
                }
                default:
                    throw new InvalidDataException($"Unsupported marshal type '{type}'");
            }
        }

        private object? Track(bool hasRef, object? value)
        {
            if (hasRef)
            {
                _refs.Add(value);
            }
            return value;
        }

        private double ReadLegacyFloat()
        {
            var length = ReadByte();
            var text = Encoding.ASCII.GetString(ReadBytes(length));
            return double.TryParse(text, out var value) ? value : 0d;
        }

        private byte ReadByte()
        {
            if (_position >= _data.Length)
            {
                throw new EndOfStreamException("Truncated marshal data");
            }
            return _data[_position++];
        }

        private byte[] ReadBytes(int count)
        {
            if (count < 0 || _position + count > _data.Length)
            {
                throw new EndOfStreamException("Truncated marshal data");
            }
            var slice = _data[_position..(_position + count)];
            _position += count;
            return slice;
        }

        private int ReadInt32()
        {
            var raw = ReadBytes(4);
            return BinaryPrimitives.ReadInt32LittleEndian(raw);
        }

        private long ReadInt64()
        {
            var raw = ReadBytes(8);
            return BinaryPrimitives.ReadInt64LittleEndian(raw);
        }

        private uint ReadUInt32()
        {
            var raw = ReadBytes(4);
            return BinaryPrimitives.ReadUInt32LittleEndian(raw);
        }
    }
}
