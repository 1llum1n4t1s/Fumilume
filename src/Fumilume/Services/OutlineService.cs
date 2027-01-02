using System.Text;
using System.Text.RegularExpressions;
using Fumilume.Models;

namespace Fumilume.Services;

public sealed record OutlineItem(int Level, string Title, int LineNumber)
{
    public double Indent => (Level - 1) * 10.0;
}

public static partial class OutlineService
{
    internal const int MaximumItems = 2000;

    private const int MaximumLevel = 6;

    private static readonly HashSet<string> MarkdownExtensions =
        new(StringComparer.OrdinalIgnoreCase) { ".md", ".markdown", ".mdown", ".mkd" };

    private static readonly HashSet<string> BraceExtensions =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ".cs", ".csx", ".c", ".h", ".cpp", ".hpp", ".cc", ".hh", ".cxx", ".hxx",
            ".java", ".kt", ".kts", ".scala", ".swift", ".go", ".rs",
            ".js", ".mjs", ".cjs", ".jsx", ".ts", ".tsx", ".php",
        };

    private static readonly HashSet<string> NotDeclarations =
        new(StringComparer.Ordinal)
        {
            "if", "else", "while", "for", "foreach", "do", "switch", "case", "when",
            "try", "catch", "finally", "using", "lock", "fixed", "unchecked", "checked",
            "return", "throw", "yield", "await", "new", "break", "continue", "goto",
            "typeof", "nameof", "sizeof", "default", "is", "as", "in", "out",
        };

    public static IReadOnlyList<OutlineItem> Parse(string? filePath, string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return [];
        }

        var extension = filePath is null ? string.Empty : Path.GetExtension(filePath);
        return MarkdownExtensions.Contains(extension) ? ParseMarkdown(text)
            : BraceExtensions.Contains(extension) ? ParseBraces(DocumentNewLines.EnumerateLines(text), LeadingSymbolsFor(extension))
            : [];
    }

    public static bool IsSupported(string? filePath)
    {
        var extension = filePath is null ? string.Empty : Path.GetExtension(filePath);
        return MarkdownExtensions.Contains(extension) || BraceExtensions.Contains(extension);
    }

    private static List<OutlineItem> ParseMarkdown(string text)
    {
        var outline = MarkdownDocumentParser.ReadOutline(text);

        var frontMatterEnd = outline.FrontMatterEnd;
        var items = new List<OutlineItem>();
        items.AddRange(outline.Headings
            .Where(heading => heading.Line > frontMatterEnd && heading.Title.Length > 0)
            .Select(heading => new OutlineItem(heading.Level, heading.Title, heading.Line)));
        items.AddRange(ReadSetextHeadings(text, frontMatterEnd, outline.LiteralLines));
        return items.OrderBy(item => item.LineNumber).Take(MaximumItems).ToList();
    }

    private static IEnumerable<OutlineItem> ReadSetextHeadings(
        string text, int frontMatterEnd, List<(int Start, int End)> literalLines)
    {
        var lines = DocumentNewLines.EnumerateLines(text).ToList();
        var literal = 0;
        for (var index = frontMatterEnd; index + 1 < lines.Count; index++)
        {
            while (literal < literalLines.Count && literalLines[literal].End <= index)
            {
                literal++;
            }

            if (literal < literalLines.Count && literalLines[literal].Start <= index)
            {
                continue;
            }

            var title = lines[index].Trim();
            var underline = lines[index + 1].Trim();
            if (title.Length == 0
                || title[0] is '#' or '-' or '*' or '+' or '>' or '|' or '='
                || underline.Length < 2
                || !(underline.All(c => c == '=') || underline.All(c => c == '-'))
                || MarkdownSyntax.TryReadOrderedMarker(title, out _, out _))
            {
                continue;
            }

            yield return new OutlineItem(underline[0] == '=' ? 1 : 2, title, index + 1);
            index++;
        }
    }

    private static List<OutlineItem> ParseBraces(IEnumerable<string> lines, LeadingSymbols symbols)
    {
        var items = new List<OutlineItem>();
        var depth = 0;
        var inBlockComment = false;
        BodyProbe? probe = null;

        var lineNumber = 0;
        foreach (var line in lines)
        {
            lineNumber++;
            var code = StripCommentsAndStrings(line, ref inBlockComment);
            var trimmed = code.Trim();
            if (Declaration(trimmed, symbols, out var requiresBody) is { } title)
            {
                var item = new OutlineItem(Math.Clamp(depth + 1, 1, MaximumLevel), title, lineNumber);
                if (requiresBody)
                {
                    probe = new BodyProbe(item, items.Count);
                }
                else
                {
                    items.Add(item);
                }
            }

            if (probe?.Read(trimmed) is { } hasBody)
            {
                if (hasBody)
                {
                    items.Insert(probe.Index, probe.Item);
                }

                probe = null;
            }

            if (items.Count >= MaximumItems) break;
            depth = Math.Max(0, depth + code.Count(c => c == '{') - code.Count(c => c == '}'));
        }

        return items;
    }

    private static string? Declaration(string trimmed, LeadingSymbols symbols, out bool requiresBody)
    {
        requiresBody = false;


        if (trimmed.Length == 0 || trimmed[0] is '[' or '#' or '.' or '}' or ')' or ':' or ',')
        {
            return null;
        }

        if (TypePattern().Match(trimmed) is { Success: true } type)
        {
            return type.Groups["name"].Value.Trim();
        }

        if (!CanStartMember(trimmed, symbols, out requiresBody))
        {
            return null;
        }

        var member = MemberPattern().Match(trimmed);
        if (!member.Success)
        {
            member = PropertyPattern().Match(trimmed);
        }

        if (!member.Success || NotDeclarations.Contains(member.Groups["name"].Value))
        {
            return null;
        }

        var signature = member.Groups["signature"].Value;
        return WordPattern().Matches(signature).Any(word => NotDeclarations.Contains(word.Value))
            ? null
            : member.Groups["name"].Value.Trim();
    }

    private static bool CanStartMember(string trimmed, LeadingSymbols symbols, out bool requiresBody)
    {
        requiresBody = false;
        if (trimmed[0] is '_' or '@' or '~'
            || (Rune.TryGetRuneAt(trimmed, 0, out var first) && Rune.IsLetter(first)))
        {
            return true;
        }

        switch (symbols)
        {
            case LeadingSymbols.Java:
                return JavaTypeParametersPattern().IsMatch(trimmed);
            case LeadingSymbols.Php:
                return trimmed.StartsWith("<?php ", StringComparison.Ordinal);
            case LeadingSymbols.Rust:
                return RustMacroVisibilityPattern().IsMatch(trimmed);
            case LeadingSymbols.Script when ScriptFunctionExpressionPattern().IsMatch(trimmed):
                return true;
            case LeadingSymbols.Script:
                requiresBody = GeneratorPrefixPattern().IsMatch(trimmed);
                return requiresBody;
            case LeadingSymbols.CFamily:
                requiresBody = PointerReturnPrefixPattern().IsMatch(trimmed);
                return requiresBody;
            default:
                return false;
        }
    }

    private static LeadingSymbols LeadingSymbolsFor(string extension) => extension.ToLowerInvariant() switch
    {
        ".c" or ".h" or ".cpp" or ".hpp" or ".cc" or ".hh" or ".cxx" or ".hxx" => LeadingSymbols.CFamily,
        ".js" or ".mjs" or ".cjs" or ".jsx" or ".ts" or ".tsx" => LeadingSymbols.Script,
        ".java" => LeadingSymbols.Java,
        ".php" => LeadingSymbols.Php,
        ".rs" => LeadingSymbols.Rust,
        _ => LeadingSymbols.None,
    };

    private enum LeadingSymbols
    {
        None,
        CFamily,
        Script,
        Java,
        Php,
        Rust,
    }

    private sealed partial class BodyProbe(OutlineItem item, int index)
    {
        private const int MaximumSignatureLines = 50;

        private const int MaximumSuffixLength = 200;

        private readonly StringBuilder _suffix = new();
        private int _parentheses;
        private int _lines;
        private bool _closed;

        public OutlineItem Item { get; } = item;

        public int Index { get; } = index;

        public bool? Read(string code)
        {
            foreach (var character in code)
            {
                if (_closed)
                {
                    _suffix.Append(character);
                    if (character == '{' || _suffix.Length > MaximumSuffixLength) break;
                }
                else if (character == '(')
                {
                    _parentheses++;
                }
                else if (character == ')')
                {
                    _closed = --_parentheses <= 0;
                }
            }

            _suffix.Append(' ');
            if (++_lines > MaximumSignatureLines || _suffix.Length > MaximumSuffixLength)
            {
                return false;
            }

            if (!_closed) return null;

            var suffix = _suffix.ToString();
            if (BodyPattern().IsMatch(suffix)) return true;
            return SignatureSuffixPattern().IsMatch(suffix) ? null : false;
        }

        [GeneratedRegex(@"^\s*(?::[\w\s<>\[\]|.,&?]*|(?:(?:const|noexcept|override|final)\b\s*)*)\{")]
        private static partial Regex BodyPattern();

        [GeneratedRegex(@"^\s*(?::[\w\s<>\[\]|.,&?]*|(?:(?:const|noexcept|override|final)\b\s*)*)$")]
        private static partial Regex SignatureSuffixPattern();
    }

    private static string StripCommentsAndStrings(string line, ref bool inBlockComment)
    {
        var builder = new StringBuilder(line.Length);
        var quote = '\0';

        for (var index = 0; index < line.Length; index++)
        {
            var current = line[index];

            if (inBlockComment)
            {
                if (current == '*' && index + 1 < line.Length && line[index + 1] == '/')
                {
                    inBlockComment = false;
                    index++;
                }

                continue;
            }

            if (quote != '\0')
            {
                if (current == '\\' && index + 1 < line.Length)
                {
                    index++;
                }
                else if (current == quote)
                {
                    quote = '\0';
                }

                continue;
            }

            if (current is '"' or '\'')
            {
                quote = current;
                builder.Append(' ');
                continue;
            }

            if (current == '/' && index + 1 < line.Length)
            {
                if (line[index + 1] == '/')
                {
                    break;
                }

                if (line[index + 1] == '*')
                {
                    inBlockComment = true;
                    index++;
                    continue;
                }
            }

            builder.Append(current);
        }

        return builder.ToString();
    }

    [GeneratedRegex(
        @"^(?:(?:public|private|protected|internal|file|static|sealed|abstract|partial|export|declare|final|readonly|ref|unsafe|new)\s+)*"
        + @"(?:namespace|class|struct|interface|enum(?:\s+(?:class|struct))?|module|trait|impl|record(?:\s+(?:class|struct))?)\s+"
        + @"(?<name>[@\w][\w\d_]*(?:\.[\w\d_]+)*(?:\s*<[^<>]*>)?)")]
    private static partial Regex TypePattern();

    [GeneratedRegex(@"^(?<signature>[^;{}=()]*\S\s+)(?<name>[@\w][\w\d_]*(?:\s*<[^<>()]*>)?)\s*\(")]
    private static partial Regex MemberPattern();

    [GeneratedRegex(@"^(?<signature>[^;{}=()]*\S\s+)(?<name>[@\w][\w\d_]*)\s*(?:\{\s*(?:get|set|init)\b|=>)")]
    private static partial Regex PropertyPattern();

    [GeneratedRegex(@"[A-Za-z_]\w*")]
    private static partial Regex WordPattern();

    [GeneratedRegex(@"^<(?>[\w.,?\[\]@\s]+|(?<!&)&(?!&)|<(?<open>)|>(?<-open>))*(?(open)(?!))>\s+(?=[\w@])")]
    private static partial Regex JavaTypeParametersPattern();

    [GeneratedRegex(@"^\*\s+(?=[\w@])")]
    private static partial Regex GeneratorPrefixPattern();

    [GeneratedRegex(@"^(?:\*+|&&?|>)\s+(?=[\w@])")]
    private static partial Regex PointerReturnPrefixPattern();

    [GeneratedRegex(@"^[!+\-]\s*(?:async\s+)?function\b")]
    private static partial Regex ScriptFunctionExpressionPattern();

    [GeneratedRegex(@"^\$\w+\s+(?:\w+\s+)*fn\s")]
    private static partial Regex RustMacroVisibilityPattern();
}
