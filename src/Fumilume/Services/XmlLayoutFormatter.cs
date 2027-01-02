using System.Text;
using System.Xml;

namespace Fumilume.Services;

internal static class XmlLayoutFormatter
{
    private const string SvgNamespace = "http://www.w3.org/2000/svg";

    private const string XhtmlNamespace = "http://www.w3.org/1999/xhtml";

    private static readonly HashSet<string> XamlNamespaces = new(StringComparer.Ordinal)
    {
        "https://github.com/avaloniaui",
        "http://schemas.microsoft.com/winfx/2006/xaml/presentation",
        "http://schemas.microsoft.com/netfx/2007/xaml/presentation",
    };

    private static readonly HashSet<string> XamlInlineElements = new(StringComparer.Ordinal)
    {
        "Bold", "Figure", "Floater", "Hyperlink", "InlineUIContainer", "Italic", "LineBreak", "Run", "Span", "Underline",
    };

    private static readonly HashSet<string> XamlTextContainers = new(StringComparer.Ordinal)
    {
        "AccessText", "Bold", "Hyperlink", "Italic", "Paragraph", "Run", "SelectableTextBlock", "Span", "TextBlock",
        "Underline",
    };

    private static readonly HashSet<string> SvgTextElements = new(StringComparer.Ordinal)
    {
        "altGlyph", "desc", "foreignObject", "script", "style", "text", "textPath", "title", "tref", "tspan",
    };

    private static readonly HashSet<string> XhtmlStructuralElements = new(StringComparer.Ordinal)
    {
        "colgroup", "head", "html", "table", "tbody", "tfoot", "thead", "tr",
    };

    private static readonly HashSet<string> XhtmlPreservedElements = new(StringComparer.Ordinal)
    {
        "listing", "plaintext", "pre", "script", "style", "textarea", "xmp",
    };

    public static LayoutOutcome Format(
        string text,
        string extension,
        string newLine,
        string indent,
        out string formatted)
    {
        formatted = text;
        var elements = new List<ElementLayout>();
        try
        {
            using var textReader = new StringReader(text);
            using var reader = XmlReader.Create(textReader, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
            });
            while (reader.Read())
            {
                if (reader.NodeType == XmlNodeType.Element)
                {
                    elements.Add(Describe(reader, extension));
                }
            }
        }
        catch (Exception exception) when (exception is XmlException or ArgumentException or InvalidOperationException)
        {
            return LayoutOutcome.Invalid;
        }

        var tokens = Tokenize(text);
        var rearranged = Rearrange(text, tokens, FindElementLayouts(text, tokens, elements), newLine, indent);
        if (rearranged is null)
        {
            return LayoutOutcome.TooLarge;
        }

        formatted = rearranged;
        return LayoutOutcome.Formatted;
    }

    private static ElementLayout Describe(XmlReader reader, string extension)
    {
        var dialect = XamlNamespaces.Contains(reader.NamespaceURI)
            || extension.Equals(".xaml", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".axaml", StringComparison.OrdinalIgnoreCase)
                ? Dialect.Xaml
                : reader.NamespaceURI == SvgNamespace || extension.Equals(".svg", StringComparison.OrdinalIgnoreCase)
                    ? Dialect.Svg
                    : reader.NamespaceURI == XhtmlNamespace ? Dialect.Xhtml : Dialect.Generic;
        var name = reader.LocalName;
        var isPrefixed = reader.Prefix.Length > 0;
        return new ElementLayout
        {
            IsPreserved = reader.XmlSpace == XmlSpace.Preserve
                || (dialect == Dialect.Svg && SvgTextElements.Contains(name))
                || (dialect == Dialect.Xhtml && PreservesXhtmlWhitespace(reader, name)),
            IsInline = dialect == Dialect.Xaml && (isPrefixed || XamlInlineElements.Contains(name)),
            IsTextContainer = dialect switch
            {
                Dialect.Xaml => isPrefixed
                    || XamlTextContainers.Contains(name)
                    || name.EndsWith(".Inlines", StringComparison.Ordinal),
                Dialect.Xhtml => !XhtmlStructuralElements.Contains(name),
                _ => false,
            },
        };
    }

    private static bool PreservesXhtmlWhitespace(XmlReader reader, string name)
        => XhtmlPreservedElements.Contains(name)
           || reader.GetAttribute("style")?.Contains("white-space", StringComparison.OrdinalIgnoreCase) == true;

    private static List<Token> Tokenize(string text)
    {
        var tokens = new List<Token>();
        var index = 0;
        while (index < text.Length)
        {
            var start = index;
            TokenKind kind;
            if (text[index] != '<')
            {
                var next = text.IndexOf('<', index);
                index = next < 0 ? text.Length : next;
                kind = TokenKind.Text;
            }
            else if (StartsAt(text, index, "<!--"))
            {
                index = FindEnd(text, index + 4, "-->");
                kind = TokenKind.Markup;
            }
            else if (StartsAt(text, index, "<![CDATA["))
            {
                index = FindEnd(text, index + 9, "]]>");
                kind = TokenKind.CData;
            }
            else if (StartsAt(text, index, "<?"))
            {
                index = FindEnd(text, index + 2, "?>");
                kind = TokenKind.Markup;
            }
            else
            {
                index = FindTagEnd(text, index);
                kind = text[start + 1] == '/'
                    ? TokenKind.EndTag
                    : text[index - 2] == '/' ? TokenKind.EmptyElement : TokenKind.StartTag;
            }

            tokens.Add(new(kind, start, index - start));
        }

        return tokens;
    }

    private static bool StartsAt(string text, int index, string value)
        => text.AsSpan(index).StartsWith(value, StringComparison.Ordinal);

    private static int FindEnd(string text, int from, string terminator)
        => text.IndexOf(terminator, from, StringComparison.Ordinal) + terminator.Length;

    private static int FindTagEnd(string text, int start)
    {
        var quote = '\0';
        for (var index = start + 1; ; index++)
        {
            var character = text[index];
            if (quote != '\0')
            {
                if (character == quote)
                {
                    quote = '\0';
                }
            }
            else if (character is '"' or '\'')
            {
                quote = character;
            }
            else if (character == '>')
            {
                return index + 1;
            }
        }
    }

    private static List<ElementLayout> FindElementLayouts(
        string text,
        List<Token> tokens,
        List<ElementLayout> elements)
    {
        var layouts = new List<ElementLayout>();
        var open = new Stack<ElementLayout>();
        var element = 0;
        foreach (var token in tokens)
        {
            var parent = open.Count > 0 ? open.Peek() : null;
            switch (token.Kind)
            {
                case TokenKind.Text when parent is not null:
                    if (IsLineBreakingWhitespace(text.AsSpan(token.Start, token.Length)))
                    {
                        parent.HasWhitespace = true;
                    }
                    else
                    {
                        parent.HasSignificantText = true;
                    }

                    break;
                case TokenKind.CData when parent is not null:
                    parent.HasSignificantText = true;
                    break;
                case TokenKind.Markup when parent is not null:
                    parent.HasNodes = true;
                    break;
                case TokenKind.StartTag or TokenKind.EmptyElement:
                    var layout = elements[element++];
                    if (parent is not null)
                    {
                        parent.HasNodes = true;
                        parent.HasInlineChild |= layout.IsInline;
                    }

                    if (token.Kind == TokenKind.StartTag)
                    {
                        layouts.Add(layout);
                        open.Push(layout);
                    }

                    break;
                case TokenKind.EndTag:
                    open.Pop();
                    break;
            }
        }

        return layouts;
    }

    private static bool IsLineBreakingWhitespace(ReadOnlySpan<char> value)
        => value.IndexOfAnyExcept(" \t\r\n") < 0 && value.IndexOfAny('\r', '\n') >= 0;

    private static string? Rearrange(
        string text,
        List<Token> tokens,
        List<ElementLayout> layouts,
        string newLine,
        string indent)
    {
        var builder = new StringBuilder(text.Length + 64);
        var open = new Stack<(ElementLayout Layout, bool Rearranges)>();
        var element = 0;
        var followsWhitespace = false;
        foreach (var token in tokens)
        {
            var rearranging = open.Count == 0 || open.Peek().Rearranges;
            var startsLine = rearranging
                && (followsWhitespace || open.Count == 0 || open.Peek().Layout.AllowsNewWhitespace);
            if (token.Kind == TokenKind.EndTag)
            {
                var closed = open.Pop();
                startsLine = closed.Rearranges
                    && closed.Layout.HasNodes
                    && (followsWhitespace || closed.Layout.AllowsNewWhitespace);
            }
            else if (token.Kind == TokenKind.Text && rearranging)
            {
                followsWhitespace = true;
                continue;
            }

            followsWhitespace = false;
            if (startsLine && builder.Length > 0)
            {
                builder.Append(newLine);
                if (!LayoutLimit.TryAppendIndent(builder, indent, open.Count))
                {
                    return null;
                }
            }

            builder.Append(text, token.Start, token.Length);
            if (token.Kind == TokenKind.StartTag)
            {
                var layout = layouts[element++];
                open.Push((layout, rearranging && layout.CanRearrange));
            }
        }

        return builder.ToString();
    }

    private sealed class ElementLayout
    {
        public bool IsPreserved { get; init; }

        public bool IsInline { get; init; }

        public bool IsTextContainer { get; init; }

        public bool HasInlineChild { get; set; }

        public bool AllowsNewWhitespace => !IsTextContainer && !HasInlineChild;

        public bool HasNodes { get; set; }

        public bool HasWhitespace { get; set; }

        public bool HasSignificantText { get; set; }

        public bool CanRearrange => !IsPreserved && !HasSignificantText && (HasNodes || !HasWhitespace);
    }

    private enum Dialect
    {
        Generic,
        Xaml,
        Svg,
        Xhtml,
    }

    private enum TokenKind
    {
        Text,
        CData,
        Markup,
        StartTag,
        EndTag,
        EmptyElement,
    }

    private readonly record struct Token(TokenKind Kind, int Start, int Length);
}
