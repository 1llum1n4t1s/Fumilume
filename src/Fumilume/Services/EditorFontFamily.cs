using System.Text;

namespace Fumilume.Services;

public static class EditorFontFamily
{
    private static readonly string[] FallbackFamilies = ["Cascadia Mono", "Consolas", "monospace"];

    public static string ToAvalonia(string? value)
    {
        var families = Parse(value);
        for (var index = 0; index < families.Count; index++)
        {
            families[index] = AppFontFamilies.ResolveEditorFont(families[index]);
        }

        if (families.Contains("monospace", StringComparer.OrdinalIgnoreCase))
        {
            return string.Join(", ", families);
        }

        foreach (var fallback in FallbackFamilies)
        {
            if (!families.Contains(fallback, StringComparer.OrdinalIgnoreCase))
            {
                families.Add(fallback);
            }
        }

        return string.Join(", ", families);
    }

    internal static List<string> Parse(string? value)
    {
        var result = new List<string>();
        if (string.IsNullOrWhiteSpace(value))
        {
            return result;
        }

        var current = new StringBuilder();
        char? quote = null;
        foreach (var character in value)
        {
            if (quote is { } activeQuote)
            {
                if (character == activeQuote)
                {
                    quote = null;
                }
                else
                {
                    current.Append(character);
                }

                continue;
            }

            if (character is '\'' or '"')
            {
                quote = character;
            }
            else if (character == ',')
            {
                AddCurrent(result, current);
            }
            else
            {
                current.Append(character);
            }
        }

        AddCurrent(result, current);
        return result;
    }

    private static void AddCurrent(List<string> result, StringBuilder current)
    {
        var family = current.ToString().Trim();
        current.Clear();
        if (family.Length > 0 && !result.Contains(family, StringComparer.OrdinalIgnoreCase))
        {
            result.Add(family);
        }
    }
}
