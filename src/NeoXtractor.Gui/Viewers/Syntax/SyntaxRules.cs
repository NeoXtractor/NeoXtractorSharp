using System.Text.Json;
using System.Text.RegularExpressions;
using Avalonia.Media;
using AvaloniaEdit.Highlighting;
using NeoXtractor.Core.Infrastructure;

namespace NeoXtractor.Gui.Viewers.Syntax;

/// <summary>One language entry discovered from data/hlsyntax.</summary>
public sealed class SyntaxLanguage
{
    public SyntaxLanguage(string id, string name)
    {
        Id = id;
        Name = name;
    }

    public string Id { get; }

    public string Name { get; }

    public override string ToString() => Name;
}

/// <summary>
/// Converts the Python viewer's JSON highlighting rules (data/hlsyntax/*.json)
/// into AvaloniaEdit definitions, so both implementations share one rule set.
///
/// Format fields use "#rrggbb" or "#rrggbb@keyword"; the part after '@' is a
/// theme key resolved through ThemeManager first, then falls back to the literal
/// colour — the same precedence as code_editor.py's _parse_color.
/// </summary>
public static class SyntaxRules
{
    private const long HighlightLimit = 4 * 1024 * 1024;

    public static string RulesDirectory => Path.Combine(AppContext.BaseDirectory, "data", "hlsyntax");

    public static IReadOnlyList<SyntaxLanguage> Discover()
    {
        var directory = RulesDirectory;
        if (!Directory.Exists(directory))
        {
            Log.Warning($"Syntax rules directory not found: {directory}");
            return [];
        }

        var languages = new List<SyntaxLanguage>();
        foreach (var file in Directory.GetFiles(directory, "*.json").OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            var id = Path.GetFileNameWithoutExtension(file);
            var name = id;
            try
            {
                using var document = JsonDocument.Parse(File.ReadAllText(file));
                if (document.RootElement.TryGetProperty("name", out var nameElement))
                {
                    name = nameElement.GetString() ?? id;
                }
            }
            catch (Exception exception)
            {
                Log.Warning($"Failed to read syntax definition {file}: {exception.Message}");
            }
            languages.Add(new SyntaxLanguage(id, name));
        }
        return languages;
    }

    public static bool IsOversized(string text) => text.Length > HighlightLimit;

    public static IHighlightingDefinition? Load(string id)
    {
        var path = Path.Combine(RulesDirectory, id + ".json");
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(path));
            var root = document.RootElement;
            var name = root.TryGetProperty("name", out var nameElement)
                ? nameElement.GetString() ?? id
                : id;

            var formats = new Dictionary<string, HighlightingColor>(StringComparer.Ordinal);
            if (root.TryGetProperty("formats", out var formatsElement))
            {
                foreach (var property in formatsElement.EnumerateObject())
                {
                    formats[property.Name] = BuildColor(property.Name, property.Value);
                }
            }

            var ruleSet = new HighlightingRuleSet();
            AddPatterns(root, ruleSet, formats, "string_patterns", "string");
            AddPatterns(root, ruleSet, formats, "comment_patterns", "comment");

            if (root.TryGetProperty("rules", out var rulesElement))
            {
                foreach (var rule in rulesElement.EnumerateArray())
                {
                    if (!rule.TryGetProperty("pattern", out var patternElement) ||
                        !rule.TryGetProperty("format", out var formatElement))
                    {
                        continue;
                    }

                    var pattern = patternElement.GetString();
                    var format = formatElement.GetString();
                    if (string.IsNullOrEmpty(pattern) || format is null ||
                        !formats.TryGetValue(format, out var color))
                    {
                        continue;
                    }

                    var group = rule.TryGetProperty("capture_group", out var groupElement)
                        ? groupElement.GetInt32()
                        : 0;
                    var effective = group > 0 ? ConvertCaptureGroup(pattern, group) : pattern;
                    AddRule(ruleSet, effective, color);
                }
            }

            return new JsonHighlightingDefinition(name, ruleSet, formats.Values);
        }
        catch (Exception exception)
        {
            Log.Error($"Failed to build syntax definition {id}: {exception.Message}");
            return null;
        }
    }

    private static void AddPatterns(
        JsonElement root,
        HighlightingRuleSet ruleSet,
        Dictionary<string, HighlightingColor> formats,
        string property,
        string formatName)
    {
        if (!root.TryGetProperty(property, out var patterns) || !formats.TryGetValue(formatName, out var color))
        {
            return;
        }

        foreach (var item in patterns.EnumerateArray())
        {
            if (!item.TryGetProperty("pattern", out var patternElement))
            {
                continue;
            }
            var pattern = patternElement.GetString();
            if (string.IsNullOrEmpty(pattern))
            {
                continue;
            }

            var multiline = item.TryGetProperty("multiline", out var multilineElement) &&
                            multilineElement.ValueKind == JsonValueKind.True;

            // Multi-line constructs cannot be expressed as per-line rules; when
            // the delimiters can be recovered they become a span, otherwise the
            // pattern still applies to single-line occurrences.
            if (multiline && TrySplitDelimiters(pattern, out var start, out var end))
            {
                ruleSet.Spans.Add(new HighlightingSpan
                {
                    StartExpression = new Regex(Regex.Escape(start), RegexOptions.Compiled),
                    EndExpression = new Regex(Regex.Escape(end), RegexOptions.Compiled),
                    SpanColor = color,
                    StartColor = color,
                    EndColor = color,
                    RuleSet = new HighlightingRuleSet(),
                });
                continue;
            }

            AddRule(ruleSet, pattern, color);
        }
    }

    private static readonly string[] ZeroLengthProbes =
    [
        string.Empty, " ", "\t", "= \"\"", "=\"\"", "= ''", "=''", "\"\"", "''",
        "a = b", "()", "[]", "{}", "<>",
    ];

    private static void AddRule(HighlightingRuleSet ruleSet, string pattern, HighlightingColor color)
    {
        try
        {
            var regex = new Regex(pattern, RegexOptions.Compiled);

            // AvaloniaEdit rejects rules that can match an empty string (".*"
            // on a blank line) because they would not advance the scanner.
            // Requiring one character keeps the original semantics.
            if (regex.IsMatch(string.Empty))
            {
                regex = new Regex("(?=.)" + pattern, RegexOptions.Compiled);
            }

            // (?=.) is not enough when a rule is all lookarounds plus an
            // optional body, e.g. (?<==\s*")[^"]*(?=") on attr="": the match
            // still has zero length and AvaloniaEdit throws during layout.
            // Drop such a rule rather than taking the editor down.
            if (CanProduceZeroLengthMatch(regex))
            {
                Log.Warning($"Skipping highlighting rule that can match zero characters: {pattern}");
                return;
            }

            ruleSet.Rules.Add(new HighlightingRule
            {
                Regex = regex,
                Color = color,
            });
        }
        catch (ArgumentException exception)
        {
            Log.Warning($"Invalid highlighting pattern '{pattern}': {exception.Message}");
        }
    }

    private static bool CanProduceZeroLengthMatch(Regex regex)
    {
        foreach (var probe in ZeroLengthProbes)
        {
            for (var start = 0; start <= probe.Length; start++)
            {
                var match = regex.Match(probe, start);
                if (match.Success && match.Length == 0)
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>True when a capture group body can match an empty string.</summary>
    private static bool CaptureCanBeEmpty(string inner)
    {
        try
        {
            return new Regex("^(?:" + inner + ")$").IsMatch(string.Empty);
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static HighlightingColor BuildColor(string name, JsonElement definition)
    {
        var color = new HighlightingColor { Name = name };

        if (definition.TryGetProperty("foreground", out var foreground) &&
            foreground.GetString() is { Length: > 0 } foregroundText)
        {
            color.Foreground = new SimpleHighlightingBrush(ParseColor(foregroundText));
        }

        if (definition.TryGetProperty("background", out var background) &&
            background.GetString() is { Length: > 0 } backgroundText)
        {
            color.Background = new SimpleHighlightingBrush(ParseColor(backgroundText));
        }

        if (definition.TryGetProperty("bold", out var bold) && bold.ValueKind == JsonValueKind.True)
        {
            color.FontWeight = FontWeight.Bold;
        }

        if (definition.TryGetProperty("italic", out var italic) && italic.ValueKind == JsonValueKind.True)
        {
            color.FontStyle = FontStyle.Italic;
        }

        if (definition.TryGetProperty("underline", out var underline) && underline.ValueKind == JsonValueKind.True)
        {
            color.Underline = true;
        }

        return color;
    }

    private static Color ParseColor(string spec)
    {
        var hex = spec;
        string? themeKey = null;
        var at = spec.IndexOf('@');
        if (at >= 0)
        {
            hex = spec[..at];
            themeKey = spec[(at + 1)..];
        }

        if (!string.IsNullOrEmpty(themeKey))
        {
            var path = themeKey.StartsWith('.') ? "palette" + themeKey : "code_viewer.syntax." + themeKey;
            var themed = Theme.ThemeManager.Instance?.GetColor(path);
            if (!string.IsNullOrEmpty(themed) && Color.TryParse(themed, out var themedColor))
            {
                return themedColor;
            }
        }

        return Color.TryParse(hex, out var literal) ? literal : Colors.Black;
    }

    /// <summary>
    /// Rewrites "prefix(group)suffix" so only the captured text is coloured.
    /// AvaloniaEdit rules colour the whole match, so the prefix becomes a
    /// lookbehind and the suffix a lookahead. .NET supports variable-length
    /// lookbehind, which the Python rules rely on ("\bdef\s+" etc.).
    /// </summary>
    internal static string ConvertCaptureGroup(string pattern, int group)
    {
        var index = FindCaptureGroup(pattern, group);
        if (index < 0)
        {
            return pattern;
        }

        var close = FindGroupEnd(pattern, index);
        if (close < 0 || close + 1 > pattern.Length)
        {
            return pattern;
        }

        var prefix = pattern[..index];
        var inner = pattern[(index + 1)..close];
        var suffix = pattern[(close + 1)..];

        // Once prefix/suffix become lookarounds, a capture that can be empty
        // would leave a zero-width rule. Keep the original pattern instead so
        // the whole (non-empty) match is coloured.
        if (CaptureCanBeEmpty(inner))
        {
            return pattern;
        }

        var tail = suffix.Length == 0
            ? string.Empty
            : suffix.StartsWith("(?=", StringComparison.Ordinal)
                ? suffix
                : $"(?={suffix})";

        if (prefix.Length == 0)
        {
            return inner + tail;
        }

        return $"(?<={prefix}){inner}{tail}";
    }

    private static int FindCaptureGroup(string pattern, int group)
    {
        var seen = 0;
        for (var i = 0; i < pattern.Length; i++)
        {
            if (pattern[i] == '\\')
            {
                i++;
                continue;
            }
            if (pattern[i] != '(')
            {
                continue;
            }

            // Non-capturing and lookaround groups do not count.
            if (i + 1 < pattern.Length && pattern[i + 1] == '?')
            {
                var kind = i + 2 < pattern.Length ? pattern[i + 2] : '\0';
                if (kind is ':' or '=' or '!' or '<' or '\'' or 'P')
                {
                    continue;
                }
            }

            seen++;
            if (seen == group)
            {
                return i;
            }
        }
        return -1;
    }

    private static int FindGroupEnd(string pattern, int open)
    {
        var depth = 0;
        for (var i = open; i < pattern.Length; i++)
        {
            if (pattern[i] == '\\')
            {
                i++;
                continue;
            }
            if (pattern[i] == '(')
            {
                depth++;
            }
            else if (pattern[i] == ')')
            {
                depth--;
                if (depth == 0)
                {
                    return i;
                }
            }
        }
        return -1;
    }

    /// <summary>
    /// Recovers literal start/end delimiters from a multi-line pattern such as
    /// \"\"\"(?:...)*?\"\"\" or &lt;!--[\s\S]*?--&gt;. Returns false when the pattern
    /// is not shaped that way, in which case the caller keeps it as a line rule.
    /// </summary>
    internal static bool TrySplitDelimiters(string pattern, out string start, out string end)
    {
        start = string.Empty;
        end = string.Empty;

        var index = 0;
        while (index < pattern.Length)
        {
            var character = pattern[index];
            if (character == '\\' && index + 1 < pattern.Length)
            {
                var escaped = pattern[index + 1];
                if (char.IsLetterOrDigit(escaped))
                {
                    break;
                }
                start += escaped;
                index += 2;
                continue;
            }
            if (IsRegexMeta(character))
            {
                break;
            }
            start += character;
            index++;
        }

        if (start.Length == 0)
        {
            return false;
        }

        var tail = new List<char>();
        var cursor = pattern.Length - 1;
        while (cursor >= 0)
        {
            var character = pattern[cursor];
            if (character == '\\' && cursor - 1 >= 0)
            {
                var escaped = pattern[cursor - 1];
                if (char.IsLetterOrDigit(escaped))
                {
                    break;
                }
                tail.Insert(0, escaped);
                cursor -= 2;
                continue;
            }
            if (IsRegexMeta(character))
            {
                break;
            }
            tail.Insert(0, character);
            cursor--;
        }

        end = new string(tail.ToArray());
        return end.Length > 0 && start != end;
    }

    private static bool IsRegexMeta(char character) =>
        character is '[' or ']' or '(' or ')' or '{' or '}' or '.' or '*' or '+' or '?' or '^' or '$' or '|' or '\\';

    private sealed class JsonHighlightingDefinition : IHighlightingDefinition
    {
        private readonly List<HighlightingColor> _colors;

        public JsonHighlightingDefinition(string name, HighlightingRuleSet mainRuleSet, IEnumerable<HighlightingColor> colors)
        {
            Name = name;
            MainRuleSet = mainRuleSet;
            _colors = colors.ToList();
        }

        public string Name { get; }

        public HighlightingRuleSet MainRuleSet { get; }

        public IEnumerable<HighlightingColor> NamedHighlightingColors => _colors;

        public IDictionary<string, string> Properties { get; } = new Dictionary<string, string>();

        public HighlightingRuleSet? GetNamedRuleSet(string name) => null;

        public HighlightingColor? GetNamedColor(string name) =>
            _colors.FirstOrDefault(color => string.Equals(color.Name, name, StringComparison.Ordinal));
    }
}
