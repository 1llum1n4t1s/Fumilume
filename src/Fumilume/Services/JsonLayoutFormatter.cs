using System.Text;
using System.Text.Json;

namespace Fumilume.Services;

internal static class JsonLayoutFormatter
{
    public static LayoutOutcome Format(string text, string newLine, string indent, out string formatted)
    {
        formatted = text;
        try
        {
            using var document = JsonDocument.Parse(text, new JsonDocumentOptions
            {
                AllowTrailingCommas = false,
                CommentHandling = JsonCommentHandling.Disallow,
            });
        }
        catch (Exception exception) when (exception is JsonException or ArgumentException or InvalidOperationException)
        {
            return LayoutOutcome.Invalid;
        }

        var rearranged = Rearrange(text, newLine, indent);
        if (rearranged is null)
        {
            return LayoutOutcome.TooLarge;
        }

        formatted = rearranged;
        return LayoutOutcome.Formatted;
    }

    private static string? Rearrange(string text, string newLine, string indent)
    {
        var builder = new StringBuilder(text.Length);
        var depth = 0;
        for (var index = SkipWhitespace(text, 0); index < text.Length; index = SkipWhitespace(text, index + 1))
        {
            var character = text[index];
            switch (character)
            {
                case '"':
                    var end = FindStringEnd(text, index);
                    builder.Append(text, index, end - index + 1);
                    index = end;
                    break;
                case '{' or '[':
                    builder.Append(character);
                    var next = SkipWhitespace(text, index + 1);
                    if (next < text.Length && text[next] is '}' or ']')
                    {
                        builder.Append(text[next]);
                        index = next;
                    }
                    else if (!TryAppendLineBreak(builder, newLine, indent, ++depth))
                    {
                        return null;
                    }

                    break;
                case '}' or ']':
                    if (!TryAppendLineBreak(builder, newLine, indent, --depth))
                    {
                        return null;
                    }

                    builder.Append(character);
                    break;
                case ',':
                    builder.Append(character);
                    if (!TryAppendLineBreak(builder, newLine, indent, depth))
                    {
                        return null;
                    }

                    break;
                case ':':
                    builder.Append(": ");
                    break;
                default:
                    builder.Append(character);
                    break;
            }
        }

        return builder.ToString();
    }

    private static int SkipWhitespace(string text, int index)
    {
        while (index < text.Length && text[index] is ' ' or '\t' or '\r' or '\n')
        {
            index++;
        }

        return index;
    }

    private static int FindStringEnd(string text, int start)
    {
        var index = start + 1;
        while (text[index] != '"')
        {
            index += text[index] == '\\' ? 2 : 1;
        }

        return index;
    }

    private static bool TryAppendLineBreak(StringBuilder builder, string newLine, string indent, int depth)
    {
        builder.Append(newLine);
        return LayoutLimit.TryAppendIndent(builder, indent, depth);
    }
}
