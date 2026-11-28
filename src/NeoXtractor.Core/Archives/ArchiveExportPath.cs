namespace NeoXtractor.Core.Archives;

/// <summary>Converts an archive entry name to portable, relative output components.</summary>
public static class ArchiveExportPath
{
    private const string ReservedCharacters = "<>:\"|?*";

    public static string FromEntryName(string name, string fallback = "_")
    {
        var parts = name.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries)
            .Where(part => part != ".")
            .Select(SanitizeComponent)
            .ToArray();
        return parts.Length == 0 ? SanitizeComponent(fallback) : Path.Combine(parts);
    }

    private static string SanitizeComponent(string component)
    {
        var name = string.Concat(component.Select(character =>
            char.IsControl(character) || character is '/' or '\\' || ReservedCharacters.Contains(character) ? '_' : character))
            .TrimEnd(' ', '.');
        if (name.Length == 0)
        {
            return "_";
        }

        var stem = name.Split('.', 2)[0].TrimEnd(' ').ToUpperInvariant();
        return IsDeviceName(stem) ? "_" + name : name;
    }

    private static bool IsDeviceName(string stem) =>
        stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" ||
        (stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) ||
                             stem.StartsWith("LPT", StringComparison.Ordinal)) &&
         stem[3] is (>= '1' and <= '9') or '¹' or '²' or '³');
}
