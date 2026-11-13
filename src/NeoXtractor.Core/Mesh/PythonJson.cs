using System.Globalization;
using System.Text;

namespace NeoXtractor.Core.Mesh;

/// <summary>Minimal JSON encoding that matches Python's json.dumps defaults.</summary>
public static class PythonJson
{
    /// <summary>Escapes a string the way json.dumps(ensure_ascii=True) does.</summary>
    public static string Escape(string value)
    {
        var builder = new StringBuilder(value.Length + 2);
        foreach (var ch in value)
        {
            switch (ch)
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
                    if (ch is < (char)0x20 or > (char)0x7E)
                    {
                        // json.dumps(ensure_ascii=True) escapes every non-printable
                        // code unit, including surrogate halves of astral characters.
                        builder.Append("\\u").Append(((int)ch).ToString("x4", CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        builder.Append(ch);
                    }

                    break;
            }
        }

        return builder.ToString();
    }

    public static void AppendString(StringBuilder builder, string value) =>
        builder.Append('"').Append(Escape(value)).Append('"');

    public static void AppendFloatArray(StringBuilder builder, IReadOnlyList<double> values)
    {
        builder.Append('[');
        for (var i = 0; i < values.Count; i++)
        {
            if (i > 0)
            {
                builder.Append(',');
            }

            builder.Append(PyFloat.ReprJson(values[i]));
        }

        builder.Append(']');
    }

    public static void AppendIntArray(StringBuilder builder, IReadOnlyList<int> values)
    {
        builder.Append('[');
        for (var i = 0; i < values.Count; i++)
        {
            if (i > 0)
            {
                builder.Append(',');
            }

            builder.Append(values[i].ToString(CultureInfo.InvariantCulture));
        }

        builder.Append(']');
    }
}
