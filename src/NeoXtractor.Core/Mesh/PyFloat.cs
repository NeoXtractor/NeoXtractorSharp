using System.Globalization;
using System.Text;

namespace NeoXtractor.Core.Mesh;

/// <summary>
/// Formats doubles the way CPython does. Python's text writers mix <c>repr()</c>
/// (bare f-string interpolation) and <c>f"{value:.6f}"</c>, so both are provided.
/// </summary>
public static class PyFloat
{
    /// <summary>Equivalent of Python's <c>repr(float)</c> / <c>str(float)</c>.</summary>
    public static string Repr(double value)
    {
        if (double.IsNaN(value))
        {
            return "nan";
        }

        if (double.IsPositiveInfinity(value))
        {
            return "inf";
        }

        if (double.IsNegativeInfinity(value))
        {
            return "-inf";
        }

        if (value == 0.0)
        {
            return double.IsNegative(value) ? "-0.0" : "0.0";
        }

        var negative = value < 0;
        var raw = Math.Abs(value).ToString("R", CultureInfo.InvariantCulture);

        var exponent = 0;
        var mantissa = raw;
        var eIndex = raw.IndexOfAny(['E', 'e']);
        if (eIndex >= 0)
        {
            exponent = int.Parse(raw[(eIndex + 1)..], CultureInfo.InvariantCulture);
            mantissa = raw[..eIndex];
        }

        var dot = mantissa.IndexOf('.');
        string digits;
        int decimalPoint;
        if (dot >= 0)
        {
            digits = mantissa.Remove(dot, 1);
            decimalPoint = dot + exponent;
        }
        else
        {
            digits = mantissa;
            decimalPoint = mantissa.Length + exponent;
        }

        var start = 0;
        while (start < digits.Length - 1 && digits[start] == '0')
        {
            start++;
            decimalPoint--;
        }

        digits = digits[start..];

        var end = digits.Length;
        while (end > 1 && digits[end - 1] == '0')
        {
            end--;
        }

        digits = digits[..end];

        var builder = new StringBuilder();
        if (negative)
        {
            builder.Append('-');
        }

        // CPython's format_float_short() switches to exponential notation when
        // the decimal point is at or before -4, or past the 16th digit.
        if (decimalPoint <= -4 || decimalPoint > 16)
        {
            builder.Append(digits[0]);
            if (digits.Length > 1)
            {
                builder.Append('.').Append(digits.AsSpan(1));
            }

            var exp = decimalPoint - 1;
            builder.Append('e');
            builder.Append(exp < 0 ? '-' : '+');
            builder.Append(Math.Abs(exp).ToString("00", CultureInfo.InvariantCulture));
            return builder.ToString();
        }

        if (decimalPoint <= 0)
        {
            builder.Append("0.").Append('0', -decimalPoint).Append(digits);
        }
        else if (decimalPoint >= digits.Length)
        {
            builder.Append(digits).Append('0', decimalPoint - digits.Length).Append(".0");
        }
        else
        {
            builder.Append(digits, 0, decimalPoint).Append('.').Append(digits, decimalPoint, digits.Length - decimalPoint);
        }

        return builder.ToString();
    }

    /// <summary>Equivalent of <c>json.dumps(float)</c>, which special-cases non-finite values.</summary>
    public static string ReprJson(double value)
    {
        if (double.IsNaN(value))
        {
            return "NaN";
        }

        if (double.IsPositiveInfinity(value))
        {
            return "Infinity";
        }

        if (double.IsNegativeInfinity(value))
        {
            return "-Infinity";
        }

        return Repr(value);
    }

    /// <summary>Equivalent of Python's <c>f"{value:.6f}"</c>.</summary>
    public static string Fixed6(double value)
    {
        if (double.IsNaN(value))
        {
            return "nan";
        }

        if (double.IsPositiveInfinity(value))
        {
            return "inf";
        }

        if (double.IsNegativeInfinity(value))
        {
            return "-inf";
        }

        return value.ToString("F6", CultureInfo.InvariantCulture);
    }
}
