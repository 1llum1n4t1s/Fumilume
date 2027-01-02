using System.Text;
using Fumilume.Models;

namespace Fumilume.Services;

public static class TextTransforms
{
    private const int WidthOffset = 0xFEE0;

    private const int KanaOffset = 0x60;

    private const string HalfWidthKatakana =
        "｡｢｣､･ｦｧｨｩｪｫｬｭｮｯｰｱｲｳｴｵｶｷｸｹｺｻｼｽｾｿﾀﾁﾂﾃﾄﾅﾆﾇﾈﾉﾊﾋﾌﾍﾎﾏﾐﾑﾒﾓﾔﾕﾖﾗﾘﾙﾚﾛﾜﾝﾞﾟ";

    private const string FullWidthKatakana =
        "。「」、・ヲァィゥェォャュョッーアイウエオカキクケコサシスセソタチツテトナニヌネノハヒフヘホマミムメモヤユヨラリルレロワン゛゜";

    private const string VoicedKatakana = "ガギグゲゴザジズゼゾダヂヅデドバビブベボヴヷヺ";
    private const string VoicedBase = "カキクケコサシスセソタチツテトハヒフヘホウワヲ";

    private const string SemiVoicedKatakana = "パピプペポ";
    private const string SemiVoicedBase = "ハヒフヘホ";

    public static string ToLower(string text) => text.ToLowerInvariant();

    public static string ToUpper(string text) => text.ToUpperInvariant();

    public static string ToFullWidthAlphanumeric(string text)
    {
        var builder = new StringBuilder(text.Length);
        foreach (var character in text)
        {
            builder.Append(character switch
            {
                ' ' => '　',
                >= '!' and <= '~' => (char)(character + WidthOffset),
                _ => character,
            });
        }

        return builder.ToString();
    }

    public static string ToHalfWidthAlphanumeric(string text)
    {
        var builder = new StringBuilder(text.Length);
        foreach (var character in text)
        {
            builder.Append(character switch
            {
                '　' => ' ',
                >= '！' and <= '～' => (char)(character - WidthOffset),
                _ => character,
            });
        }

        return builder.ToString();
    }

    public static string ToHalfWidth(string text)
        => ToHalfWidthKatakana(ToHalfWidthAlphanumeric(text));

    public static string ToFullWidth(string text)
        => ToFullWidthAlphanumeric(ToFullWidthKatakana(text));

    public static string ToHalfWidthKatakana(string text)
    {
        var builder = new StringBuilder(text.Length);
        foreach (var character in text)
        {
            var voiced = VoicedKatakana.IndexOf(character);
            if (voiced >= 0)
            {
                AppendHalfWidthKatakana(builder, VoicedBase[voiced]);
                builder.Append('ﾞ');
                continue;
            }

            var semiVoiced = SemiVoicedKatakana.IndexOf(character);
            if (semiVoiced >= 0)
            {
                AppendHalfWidthKatakana(builder, SemiVoicedBase[semiVoiced]);
                builder.Append('ﾟ');
                continue;
            }

            AppendHalfWidthKatakana(builder, character);
        }

        return builder.ToString();
    }

    public static string ToFullWidthKatakana(string text)
    {
        var builder = new StringBuilder(text.Length);
        for (var index = 0; index < text.Length; index++)
        {
            var position = HalfWidthKatakana.IndexOf(text[index]);
            if (position < 0)
            {
                builder.Append(text[index]);
                continue;
            }

            var full = FullWidthKatakana[position];

            if (index + 1 < text.Length)
            {
                var combined = Combine(full, text[index + 1]);
                if (combined != full)
                {
                    builder.Append(combined);
                    index++;
                    continue;
                }
            }

            builder.Append(full);
        }

        return builder.ToString();
    }

    public static string ToKatakana(string text)
    {
        var builder = new StringBuilder(text.Length);
        foreach (var character in text)
        {
            builder.Append(character is >= 'ぁ' and <= 'ゖ'
                ? (char)(character + KanaOffset)
                : character);
        }

        return builder.ToString();
    }

    public static string ToHiragana(string text)
    {
        var builder = new StringBuilder(text.Length);
        foreach (var character in text)
        {
            builder.Append(character is >= 'ァ' and <= 'ヶ'
                ? (char)(character - KanaOffset)
                : character);
        }

        return builder.ToString();
    }

    public static string ToFullWidthKatakanaAll(string text)
        => ToKatakana(ToFullWidth(text));

    public static string ToFullWidthHiraganaAll(string text)
        => ToHiragana(ToFullWidth(text));

    public static string HalfWidthKatakanaToHiragana(string text)
        => ToHiragana(ToFullWidthKatakana(text));

    public static string TabToSpace(string text, int tabWidth)
    {
        tabWidth = Math.Max(1, tabWidth);
        var builder = new StringBuilder(text.Length);
        var column = 0;
        foreach (var character in text)
        {
            if (character == '\t')
            {
                var width = tabWidth - (column % tabWidth);
                builder.Append(' ', width);
                column += width;
            }
            else if (character is '\n' or '\r')
            {
                builder.Append(character);
                column = 0;
            }
            else
            {
                builder.Append(character);
                column++;
            }
        }

        return builder.ToString();
    }

    public static string SpaceToTab(string text, int tabWidth)
    {
        tabWidth = Math.Max(1, tabWidth);
        var builder = new StringBuilder(text.Length);
        var pending = 0;
        var column = 0;

        foreach (var character in text)
        {
            if (character == ' ')
            {
                pending++;
                column++;
                if (column % tabWidth == 0)
                {
                    builder.Append(pending == 1 ? " " : "\t");
                    pending = 0;
                }

                continue;
            }

            builder.Append(' ', pending);
            pending = 0;

            if (character is '\n' or '\r')
            {
                builder.Append(character);
                column = 0;
                continue;
            }

            builder.Append(character);
            column = character == '\t' ? column + tabWidth - (column % tabWidth) : column + 1;
        }

        builder.Append(' ', pending);
        return builder.ToString();
    }

    public static string TrimLineStarts(string text)
        => TransformLines(text, line => line.TrimStart(' ', '\t', '　'));

    public static string TrimLineEnds(string text)
        => TransformLines(text, line => line.TrimEnd(' ', '\t', '　'));

    public static string SortLines(string text, bool descending)
    {
        var (lines, newLine, trailing) = SplitLines(text);
        var sorted = descending
            ? lines.OrderByDescending(line => line, StringComparer.Ordinal)
            : lines.OrderBy(line => line, StringComparer.Ordinal);
        return string.Join(newLine, sorted) + trailing;
    }

    public static string MergeLines(string text)
    {
        var (lines, newLine, trailing) = SplitLines(text);
        var merged = new List<string>(lines.Count);
        foreach (var line in lines)
        {
            if (merged.Count == 0 || !string.Equals(merged[^1], line, StringComparison.Ordinal))
            {
                merged.Add(line);
            }
        }

        return string.Join(newLine, merged) + trailing;
    }

    public static string Base64Encode(string text)
        => Convert.ToBase64String(Encoding.UTF8.GetBytes(text));

    public static string? Base64Decode(string text)
    {
        try
        {
            return Encoding.UTF8.GetString(Convert.FromBase64String(text.Trim()));
        }
        catch (FormatException)
        {
            return null;
        }
    }

    public static string UrlEncode(string text) => Uri.EscapeDataString(text);

    public static string? UrlDecode(string text)
    {
        try
        {
            return Uri.UnescapeDataString(text);
        }
        catch (UriFormatException)
        {
            return null;
        }
    }

    private static void AppendHalfWidthKatakana(StringBuilder builder, char character)
    {
        var position = FullWidthKatakana.IndexOf(character);
        builder.Append(position >= 0 ? HalfWidthKatakana[position] : character);
    }

    private static char Combine(char full, char mark)
    {
        if (mark == 'ﾞ')
        {
            var position = VoicedBase.IndexOf(full);
            return position >= 0 ? VoicedKatakana[position] : full;
        }

        if (mark == 'ﾟ')
        {
            var position = SemiVoicedBase.IndexOf(full);
            return position >= 0 ? SemiVoicedKatakana[position] : full;
        }

        return full;
    }

    private static string TransformLines(string text, Func<string, string> transform)
        => DocumentNewLines.TransformLines(text, transform);

    private static (List<string> Lines, string NewLine, string Trailing) SplitLines(string text)
    {
        var newLine = DetectNewLine(text);
        var trailing = string.Empty;
        var lines = DocumentNewLines.SplitLines(text).ToList();
        if (text.Length > 0 && text[^1] is '\r' or '\n')
        {
            trailing = newLine;
            lines.RemoveAt(lines.Count - 1);
        }

        return (lines, newLine, trailing);
    }

    private static string DetectNewLine(string text)
    {
        var index = text.IndexOf('\n');
        if (index < 0)
        {
            return text.Contains('\r') ? "\r" : Environment.NewLine;
        }

        return index > 0 && text[index - 1] == '\r' ? "\r\n" : "\n";
    }
}
