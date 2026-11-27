using System.Globalization;
using System.IO.Compression;
using System.Text;
using NeoXtractor.Core.Infrastructure;

namespace NeoXtractor.Core.Npk;

/// <summary>Reads the positional name table in an NXPK companion file.</summary>
internal static class NpkNameSidecar
{
    public static string?[] Read(string archivePath, ReadOnlySpan<byte> storedIndex, int count)
    {
        var path = archivePath + ".info_ext";
        if (!File.Exists(path))
        {
            return [];
        }

        try
        {
            using var file = SharedFile.OpenRead(path);
            using var compressed = new ZLibStream(file, CompressionMode.Decompress, leaveOpen: true);
            using var input = new BufferedStream(compressed, bufferSize: 8192);
            return new NameTableReader(input).Read(storedIndex, count);
        }
        catch (Exception exception) when (exception is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            Log.Warning($"Ignoring NPK name sidecar '{path}': {exception.Message}");
            return [];
        }
    }

    // The sidecar uses Python 2 pickle protocol 0. Read only its fixed data
    // layout and the scalar memo references Python uses for repeated strings.
    private sealed class NameTableReader(Stream input)
    {
        private const int MaxPathBytes = 4096;
        private static readonly UTF8Encoding Utf8 = new(false, true);
        private readonly Dictionary<long, byte[]> _strings = [];
        private int _next = input.ReadByte();

        public string?[] Read(ReadOnlySpan<byte> index, int count)
        {
            var topList = OpenSequence();
            ReadIndexBackup(index);
            EndItem(topList);

            var rowsList = OpenSequence();
            var names = new string?[count];
            for (var i = 0; i < count; i++)
            {
                var rowList = OpenSequence();
                names[i] = ReadName();
                EndItem(rowList);
                if (ReadString(16).Length != 16)
                {
                    throw InvalidTable();
                }
                EndItem(rowList);
                if (Take() is not ('I' or 'L'))
                {
                    throw InvalidTable();
                }
                ReadNumber(signed: true);
                SkipMemo();
                EndItem(rowList);
                CloseSequence(rowList);
                EndItem(rowsList);
            }

            CloseSequence(rowsList);
            EndItem(topList);
            CloseSequence(topList);
            Expect('.');
            Expect(-1);
            return names;
        }

        private void ReadIndexBackup(ReadOnlySpan<byte> index)
        {
            var quote = OpenString();
            foreach (var expected in index)
            {
                if (_next == quote || ReadStringByte() != expected)
                {
                    throw new InvalidDataException("Index backup differs from the archive index.");
                }
            }
            if (_next != quote)
            {
                throw new InvalidDataException("Index backup size differs from the archive index.");
            }
            CloseString(quote);
            SkipMemo();
        }

        private string? ReadName()
        {
            var bytes = ReadString(MaxPathBytes);
            try
            {
                var name = Utf8.GetString(bytes).Replace('\\', '/');
                return name.Contains(':') || name.Any(char.IsControl) ||
                    name.Split('/').Any(part => part is "" or "." or "..") ? null : name;
            }
            catch (DecoderFallbackException)
            {
                return null;
            }
        }

        private byte[] ReadString(int maxLength)
        {
            if (_next == 'g')
            {
                Take();
                if (_strings.TryGetValue(ReadNumber(), out var value) && value.Length <= maxLength)
                {
                    return value;
                }
                throw InvalidTable();
            }

            var quote = OpenString();
            var bytes = new List<byte>();
            while (_next != quote)
            {
                if (bytes.Count == maxLength)
                {
                    throw InvalidTable();
                }
                bytes.Add(ReadStringByte());
            }
            CloseString(quote);
            var result = bytes.ToArray();
            if (_next == 'p')
            {
                Take();
                _strings[ReadNumber()] = result;
            }
            return result;
        }

        private int OpenString()
        {
            Expect('S');
            var quote = Take();
            return quote is '\'' or '"' ? quote : throw InvalidTable();
        }

        private void CloseString(int quote)
        {
            Expect(quote);
            Expect('\n');
        }

        private byte ReadStringByte()
        {
            var value = Take();
            if (value is < 32 or > 126)
            {
                throw InvalidTable();
            }
            if (value != '\\')
            {
                return (byte)value;
            }

            return Take() switch
            {
                'x' => (byte)((ReadHexDigit() << 4) | ReadHexDigit()),
                '\\' => (byte)'\\',
                '\'' => (byte)'\'',
                '"' => (byte)'"',
                'a' => 7,
                'b' => 8,
                't' => 9,
                'n' => 10,
                'v' => 11,
                'f' => 12,
                'r' => 13,
                >= '0' and <= '7' and var digit => ReadOctalByte(digit - '0'),
                _ => throw InvalidTable(),
            };
        }

        private int ReadHexDigit() => Take() switch
        {
            >= '0' and <= '9' and var digit => digit - '0',
            >= 'a' and <= 'f' and var digit => digit - 'a' + 10,
            >= 'A' and <= 'F' and var digit => digit - 'A' + 10,
            _ => throw InvalidTable(),
        };

        private byte ReadOctalByte(int value)
        {
            for (var i = 0; i < 2 && _next is >= '0' and <= '7'; i++)
            {
                value = (value << 3) | (Take() - '0');
            }
            return value <= byte.MaxValue ? (byte)value : throw InvalidTable();
        }

        private bool OpenSequence()
        {
            Expect('(');
            if (_next != 'l')
            {
                return false;
            }
            Take();
            SkipMemo();
            return true;
        }

        private void CloseSequence(bool list)
        {
            if (!list)
            {
                Expect('t');
                SkipMemo();
            }
        }

        private void EndItem(bool list)
        {
            if (list)
            {
                Expect('a');
            }
        }

        private void SkipMemo()
        {
            if (_next == 'p')
            {
                Take();
                ReadNumber();
            }
        }

        private long ReadNumber(bool signed = false)
        {
            Span<char> token = stackalloc char[21];
            var length = 0;
            if (signed && _next == '-')
            {
                token[length++] = (char)Take();
            }
            while (_next is >= '0' and <= '9' && length < token.Length)
            {
                token[length++] = (char)Take();
            }
            if (signed && _next == 'L')
            {
                Take();
            }
            Expect('\n');
            if (long.TryParse(token[..length], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value))
            {
                return value;
            }
            throw InvalidTable();
        }

        private int Take()
        {
            var value = _next;
            _next = input.ReadByte();
            return value;
        }

        private void Expect(int value)
        {
            if (Take() != value)
            {
                throw InvalidTable();
            }
        }

        private static InvalidDataException InvalidTable() => new("Invalid protocol 0 NPK name table.");
    }
}
