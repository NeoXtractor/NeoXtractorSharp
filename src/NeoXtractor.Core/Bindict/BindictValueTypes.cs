using System.Collections;
using System.Globalization;
using System.Text;

namespace NeoXtractor.Core.Bindict;

/// <summary>
/// Python-style tuple. A dedicated type keeps tuples distinguishable from lists,
/// which matters because the bindict grammar encodes them differently.
/// </summary>
public sealed class BindictTuple : IEnumerable<object?>
{
    private readonly List<object?> _items;

    public BindictTuple(IEnumerable<object?> items) => _items = [.. items];

    public int Count => _items.Count;

    public object? this[int index] => _items[index];

    public IEnumerator<object?> GetEnumerator() => _items.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

/// <summary>
/// Python-style set: insertion ordered with Python equality/hash semantics, so
/// that 1, 1.0 and True collapse into a single element like they do in Python.
/// </summary>
public sealed class BindictSet : IEnumerable<object?>
{
    private readonly List<object?> _items = [];
    private readonly HashSet<object> _seen = new(BindictEqualityComparer.Instance);

    public int Count => _items.Count;

    public void Add(object? item)
    {
        BindictValue.RequireHashable(item);
        if (_seen.Add(BindictValue.FromKey(item)))
        {
            _items.Add(item);
        }
    }

    public IEnumerator<object?> GetEnumerator() => _items.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

/// <summary>
/// Python-style mapping: preserves insertion order and compares keys with Python
/// semantics (numbers of different kinds compare by value, strings by ordinal).
/// </summary>
public sealed class BindictDict : IEnumerable<KeyValuePair<object?, object?>>
{
    private readonly List<object?> _keys = [];
    private readonly List<object?> _values = [];
    private readonly Dictionary<object, int> _indices = new(BindictEqualityComparer.Instance);

    public int Count => _keys.Count;

    public IReadOnlyList<object?> Keys => _keys;

    public IReadOnlyList<object?> Values => _values;

    public IEnumerable<KeyValuePair<object?, object?>> Entries
    {
        get
        {
            for (var i = 0; i < _keys.Count; i++)
            {
                yield return new KeyValuePair<object?, object?>(_keys[i], _values[i]);
            }
        }
    }

    public void Set(object? key, object? value)
    {
        BindictValue.RequireHashable(key);

        var lookup = BindictValue.FromKey(key);
        if (_indices.TryGetValue(lookup, out var index))
        {
            // Python keeps the original insertion position when a key is reassigned.
            _values[index] = value;
            return;
        }

        _indices[lookup] = _keys.Count;
        _keys.Add(key);
        _values.Add(value);
    }

    public object? Get(object? key)
    {
        var lookup = BindictValue.FromKey(key);
        return _indices.TryGetValue(lookup, out var index) ? _values[index] : null;
    }

    public bool ContainsKey(object? key) => _indices.ContainsKey(BindictValue.FromKey(key));

    public object? this[object? key]
    {
        get => Get(key);
        set => Set(key, value);
    }

    public IEnumerator<KeyValuePair<object?, object?>> GetEnumerator() => Entries.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

/// <summary>Python value semantics shared by the dictionary, set and sort helpers.</summary>
public static class BindictValue
{
    /// <summary>Sentinel used to keep a Python <c>None</c> key inside hash based lookups.</summary>
    public static readonly object NoneKey = new();

    public static object FromKey(object? key) => key ?? NoneKey;

    public static bool IsNumber(object? value) =>
        value is bool or long or int or double or float;

    private static bool IsIntegral(object value) => value is bool or long or int;

    private static long AsInteger(object value) => value switch
    {
        bool b => b ? 1 : 0,
        long l => l,
        int i => i,
        _ => 0,
    };

    private static double AsDouble(object value) => value switch
    {
        bool b => b ? 1.0 : 0.0,
        long l => l,
        int i => i,
        double d => d,
        float f => f,
        _ => 0.0,
    };

    public new static bool Equals(object? left, object? right)
    {
        if (ReferenceEquals(left, right))
        {
            return true;
        }
        if (left is null || right is null)
        {
            return false;
        }

        if (IsIntegral(left) && IsIntegral(right))
        {
            return AsInteger(left) == AsInteger(right);
        }
        if (IsNumber(left) && IsNumber(right))
        {
            return AsDouble(left) == AsDouble(right);
        }
        if (left is string leftText)
        {
            return right is string rightText && string.Equals(leftText, rightText, StringComparison.Ordinal);
        }
        if (left is BindictTuple leftTuple)
        {
            return right is BindictTuple rightTuple && TuplesEqual(leftTuple, rightTuple);
        }
        return false;
    }

    private static bool TuplesEqual(BindictTuple left, BindictTuple right)
    {
        if (left.Count != right.Count)
        {
            return false;
        }
        for (var i = 0; i < left.Count; i++)
        {
            if (!Equals(left[i], right[i]))
            {
                return false;
            }
        }
        return true;
    }

    public static int Hash(object? value)
    {
        if (value is null || ReferenceEquals(value, NoneKey))
        {
            return 0;
        }
        if (IsNumber(value))
        {
            return AsDouble(value).GetHashCode();
        }
        if (value is string text)
        {
            return StringComparer.Ordinal.GetHashCode(text);
        }
        if (value is BindictTuple tuple)
        {
            var hash = 17;
            foreach (var item in tuple)
            {
                hash = unchecked(hash * 31 + Hash(item));
            }
            return hash;
        }
        return value.GetHashCode();
    }

    /// <summary>Rejects values Python cannot use as dict/set keys.</summary>
    public static void RequireHashable(object? value)
    {
        switch (value)
        {
            case null:
            case bool:
            case long:
            case int:
            case double:
            case float:
            case string:
                return;
            case BindictTuple tuple:
                foreach (var item in tuple)
                {
                    RequireHashable(item);
                }
                return;
            case BindictDict:
                throw new InvalidOperationException("unhashable type: 'dict'");
            case BindictSet:
                throw new InvalidOperationException("unhashable type: 'set'");
            case IList:
                throw new InvalidOperationException("unhashable type: 'list'");
            case IDictionary:
                throw new InvalidOperationException("unhashable type: 'dict'");
            default:
                return;
        }
    }

    /// <summary>Python <c>str()</c>, used by the key sort order for exotic keys.</summary>
    public static string PyStr(object? value) => value switch
    {
        null => "None",
        bool b => b ? "True" : "False",
        string s => s,
        long l => l.ToString(CultureInfo.InvariantCulture),
        int i => i.ToString(CultureInfo.InvariantCulture),
        double d => FloatRepr(d),
        float f => FloatRepr(f),
        BindictTuple t => "(" + string.Join(", ", t.Select(PyStr)) + (t.Count == 1 ? ",)" : ")"),
        BindictSet => "set()",
        BindictDict d => "{" + string.Join(", ", d.Entries.Select(e => PyStr(e.Key) + ": " + PyStr(e.Value))) + "}",
        IEnumerable enumerable => "[" + string.Join(", ", enumerable.Cast<object?>().Select(PyStr)) + "]",
        _ => value.ToString() ?? "None",
    };

    /// <summary>
    /// Python's shortest round-trip <c>repr(float)</c>: same digits as .NET's "R"
    /// format, but Python switches to exponent notation outside -4..16.
    /// </summary>
    public static string FloatRepr(double value)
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

        var text = value.ToString("R", CultureInfo.InvariantCulture);
        var negative = text.StartsWith('-');
        var body = negative ? text[1..] : text;

        var exponentIndex = body.IndexOfAny('e', 'E');
        var mantissa = exponentIndex >= 0 ? body[..exponentIndex] : body;
        var exponent = exponentIndex >= 0
            ? int.Parse(body[(exponentIndex + 1)..], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture)
            : 0;

        var dotIndex = mantissa.IndexOf('.');
        var integerPart = dotIndex >= 0 ? mantissa[..dotIndex] : mantissa;
        var fractionPart = dotIndex >= 0 ? mantissa[(dotIndex + 1)..] : string.Empty;

        var digits = integerPart + fractionPart;
        var decimalPoint = integerPart.Length + exponent;

        var leading = 0;
        while (leading < digits.Length && digits[leading] == '0')
        {
            leading++;
        }
        digits = digits[leading..];
        decimalPoint -= leading;
        if (digits.Length == 0)
        {
            return negative ? "-0.0" : "0.0";
        }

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

        if (decimalPoint <= -4 || decimalPoint > 16)
        {
            builder.Append(digits[0]);
            if (digits.Length > 1)
            {
                builder.Append('.').Append(digits, 1, digits.Length - 1);
            }
            var power = decimalPoint - 1;
            builder.Append('e').Append(power < 0 ? '-' : '+');
            builder.Append(Math.Abs(power).ToString("D2", CultureInfo.InvariantCulture));
        }
        else if (decimalPoint <= 0)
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
}

/// <summary>Equality comparer implementing Python key semantics for hash lookups.</summary>
internal sealed class BindictEqualityComparer : IEqualityComparer<object>
{
    public static readonly BindictEqualityComparer Instance = new();

    public new bool Equals(object? x, object? y) => BindictValue.Equals(x, y);

    public int GetHashCode(object obj) => BindictValue.Hash(obj);
}
