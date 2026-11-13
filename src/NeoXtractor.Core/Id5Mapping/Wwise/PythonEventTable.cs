using System.Globalization;
using System.Text;

namespace NeoXtractor.Core.Id5Mapping.Wwise;

/// <summary>
/// Extracts the keys of the decompiled `data = {...}` table used by the Wwise
/// event list files, without executing Python.
///
/// index_builder.load_event_names() exec()s such files and reads the global
/// `data` dict. Decompiled tables are plain literals, so this reader parses the
/// dict keys directly and skips over the values.
/// </summary>
public static class PythonEventTable
{
    public static List<string> ReadKeys(string path)
    {
        var text = File.ReadAllText(path, Encoding.UTF8);
        var dictStart = FindDataDictionary(text);
        if (dictStart < 0)
        {
            throw new InvalidDataException($"No event dict found in {path}");
        }

        var parser = new KeyParser(text, dictStart);
        return parser.ReadKeys();
    }

    /// <summary>Locates the opening brace of the top-level `data = {...}` assignment.</summary>
    private static int FindDataDictionary(string text)
    {
        var index = 0;
        while (index < text.Length)
        {
            var lineStart = index;
            while (index < text.Length && text[index] is ' ' or '\t')
            {
                index++;
            }
            if (index + 4 <= text.Length && text.AsSpan(index, 4).SequenceEqual("data"))
            {
                var after = index + 4;
                while (after < text.Length && text[after] is ' ' or '\t')
                {
                    after++;
                }
                if (after < text.Length && text[after] == '='
                    && (after + 1 >= text.Length || text[after + 1] != '='))
                {
                    var cursor = after + 1;
                    while (cursor < text.Length && text[cursor] is not '{')
                    {
                        if (text[cursor] == '#')
                        {
                            while (cursor < text.Length && text[cursor] != '\n')
                            {
                                cursor++;
                            }
                            continue;
                        }
                        if (!char.IsWhiteSpace(text[cursor]) && text[cursor] is not '\\')
                        {
                            // Some other expression (e.g. a function call) - not a literal table.
                            return -1;
                        }
                        cursor++;
                    }
                    return cursor < text.Length ? cursor : -1;
                }
            }

            index = lineStart;
            while (index < text.Length && text[index] != '\n')
            {
                index++;
            }
            index++;
        }
        return -1;
    }

    private sealed class KeyParser
    {
        private readonly string _text;
        private int _position;

        public KeyParser(string text, int dictStart)
        {
            _text = text;
            _position = dictStart;
        }

        public List<string> ReadKeys()
        {
            var keys = new List<string>();
            Expect('{');
            while (true)
            {
                SkipTrivia();
                if (_position >= _text.Length)
                {
                    throw new InvalidDataException("unterminated data dict");
                }
                if (_text[_position] == '}')
                {
                    _position++;
                    return keys;
                }

                string key;
                if (IsStringStart(_position))
                {
                    key = ParseString();
                }
                else
                {
                    var start = _position;
                    while (_position < _text.Length && _text[_position] is not ':' and not ',' and not '}')
                    {
                        _position++;
                    }
                    key = _text[start.._position].Trim();
                }

                keys.Add(key);

                SkipTrivia();
                Expect(':');
                SkipValue();
                SkipTrivia();
                if (_position < _text.Length && _text[_position] == ',')
                {
                    _position++;
                    continue;
                }
            }
        }

        private void SkipValue()
        {
            var depth = 0;
            while (_position < _text.Length)
            {
                var ch = _text[_position];
                if (ch == '#')
                {
                    while (_position < _text.Length && _text[_position] != '\n')
                    {
                        _position++;
                    }
                    continue;
                }
                if (IsStringStart(_position))
                {
                    ParseString();
                    continue;
                }
                switch (ch)
                {
                    case '(' or '[' or '{':
                        depth++;
                        _position++;
                        continue;
                    case ')' or ']' or '}':
                        if (depth == 0)
                        {
                            return;
                        }
                        depth--;
                        _position++;
                        continue;
                    case ',':
                        if (depth == 0)
                        {
                            _position++;
                            return;
                        }
                        _position++;
                        continue;
                }
                _position++;
            }
            throw new InvalidDataException("unterminated data dict value");
        }

        private bool IsStringStart(int index)
        {
            var cursor = index;
            while (cursor < _text.Length && "rbufRBUF".Contains(_text[cursor]) && cursor - index < 2)
            {
                cursor++;
            }
            return cursor < _text.Length && (_text[cursor] is '\'' or '"');
        }

        private string ParseString()
        {
            var raw = false;
            while (_position < _text.Length && "rbufRBUF".Contains(_text[_position]))
            {
                if (_text[_position] is 'r' or 'R')
                {
                    raw = true;
                }
                _position++;
            }
            if (_position >= _text.Length || _text[_position] is not ('\'' or '"'))
            {
                throw new InvalidDataException("expected a string literal");
            }

            var quote = _text[_position++];
            var triple = _position + 1 < _text.Length
                         && _text[_position] == quote
                         && _text[_position + 1] == quote;
            if (triple)
            {
                _position += 2;
            }

            var builder = new StringBuilder();
            while (_position < _text.Length)
            {
                var ch = _text[_position];
                if (triple)
                {
                    if (ch == quote && _position + 2 < _text.Length
                        && _text[_position + 1] == quote && _text[_position + 2] == quote)
                    {
                        _position += 3;
                        return builder.ToString();
                    }
                }
                else if (ch == quote)
                {
                    _position++;
                    return builder.ToString();
                }

                if (ch == '\\' && !raw)
                {
                    _position++;
                    if (_position >= _text.Length)
                    {
                        break;
                    }
                    builder.Append(ReadEscape());
                    continue;
                }
                if (!triple && ch == '\n')
                {
                    throw new InvalidDataException("unterminated string literal");
                }
                builder.Append(ch);
                _position++;
            }
            throw new InvalidDataException("unterminated string literal");
        }

        private string ReadEscape()
        {
            var ch = _text[_position++];
            return ch switch
            {
                'n' => "\n",
                'r' => "\r",
                't' => "\t",
                '0' => "\0",
                'a' => "\a",
                'b' => "\b",
                'f' => "\f",
                'v' => "\v",
                '\\' => "\\",
                '\'' => "'",
                '"' => "\"",
                'x' => ReadHex(2),
                'u' => ReadHex(4),
                'U' => ReadHex(8),
                '\n' => string.Empty,
                _ => ch.ToString(),
            };
        }

        private string ReadHex(int digits)
        {
            if (_position + digits > _text.Length)
            {
                throw new InvalidDataException("truncated escape sequence");
            }
            var hex = _text.Substring(_position, digits);
            _position += digits;
            if (!int.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var value))
            {
                throw new InvalidDataException("invalid escape sequence");
            }
            return char.ConvertFromUtf32(value);
        }

        private void SkipTrivia()
        {
            while (_position < _text.Length)
            {
                var ch = _text[_position];
                if (char.IsWhiteSpace(ch))
                {
                    _position++;
                    continue;
                }
                if (ch == '#')
                {
                    while (_position < _text.Length && _text[_position] != '\n')
                    {
                        _position++;
                    }
                    continue;
                }
                if (ch == '\\' && _position + 1 < _text.Length && _text[_position + 1] == '\n')
                {
                    _position += 2;
                    continue;
                }
                return;
            }
        }

        private void Expect(char expected)
        {
            if (_position >= _text.Length || _text[_position] != expected)
            {
                throw new InvalidDataException($"expected '{expected}' in data dict");
            }
            _position++;
        }
    }
}
