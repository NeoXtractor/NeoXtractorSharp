using System.Collections;
using System.Globalization;
using System.Text;
using NeoXtractor.Core.Infrastructure;

namespace NeoXtractor.Core.Bindict;

internal static class BindictCanonicalJson
{
    public static string Serialize(object? value, bool pretty)
    {
        var builder = new StringBuilder();
        WriteJson(builder, value, pretty, 0);
        return builder.ToString();
    }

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
            .Select(item => (Item: item, Text: Serialize(item, pretty: false)))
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
