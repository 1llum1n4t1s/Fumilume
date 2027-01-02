using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Fumilume.Models;

namespace Fumilume.Services;

internal enum BraceLanguage
{
    CSharp,
    JavaScript,
    TypeScript,
    Css,
}

internal sealed class BraceLayoutFormatter
{
    private static readonly HashSet<string> ExpressionKeywords = new(StringComparer.Ordinal)
    {
        "break", "case", "continue", "debugger", "default", "delete", "do", "else", "extends", "in", "instanceof",
        "new", "return", "throw", "typeof", "void",
    };

    private static readonly HashSet<string> ContextualKeywords = new(StringComparer.Ordinal)
    {
        "await", "of", "yield",
    };

    private static readonly HashSet<string> ControlKeywords = new(StringComparer.Ordinal)
    {
        "for", "if", "while", "with",
    };

    private static readonly HashSet<string> UnscannedDirectives = new(StringComparer.Ordinal)
    {
        "endregion", "error", "pragma", "region", "warning",
    };

    private static readonly HashSet<string> ConditionalDirectives = new(StringComparer.Ordinal)
    {
        "elif", "else", "endif", "if",
    };

    private static readonly HashSet<string> JsxPrefixKeywords = new(StringComparer.Ordinal)
    {
        "await", "break", "case", "continue", "default", "else", "return", "throw", "yield",
    };

    private const int MaximumLookahead = 256;

    private static readonly SearchValues<char> QuoteCharacters = SearchValues.Create("\"'`");

    private readonly BraceLanguage language;
    private readonly bool readsJsx;
    private readonly Frame root = new(FrameKind.Code);
    private readonly Stack<Frame> frames = new();
    private readonly Stack<string?> controlParentheses = new();
    private int braceDepth;
    private int parenthesisDepth;
    private int bracketDepth;
    private int conditionalDepth;
    private string? regexLine;
    private int[]? regexEnds;
    private int openStrings;
    private SlashMeaning slash = SlashMeaning.Regex;
    private bool afterDot;
    private int tokenLine = -1;
    private string? controlKeyword;
    private readonly string[] lines;
    private int lineIndex;
    private int trimmedLength;
    private bool expressionStart = true;
    private bool memberStart;
    private int nestedConditionals;
    private TypeSignatureReader? signatures;
    private readonly HashSet<(int Line, int Column)> ambiguousSignatures = [];
    private bool readsAmbiguousSignaturesAsMarkup;

    private BraceLayoutFormatter(BraceLanguage language, string[] lines, bool readsJsx)
    {
        this.language = language;
        this.lines = lines;
        this.readsJsx = readsJsx;
        frames.Push(root);
    }

    private bool IsScript => language is BraceLanguage.JavaScript or BraceLanguage.TypeScript;

    public static LayoutOutcome Format(
        string text,
        string newLine,
        string indent,
        BraceLanguage language,
        out string formatted)
    {
        var lines = DocumentNewLines.SplitLines(text);
        var signatures = language == BraceLanguage.JavaScript ? new TypeSignatureReader(lines) : null;
        var readsJsx = signatures is not null
            && (text.Contains("</", StringComparison.Ordinal)
                || text.Contains("/>", StringComparison.Ordinal)
                || signatures.HasSpacedTagMarker());
        var reading = new BraceLayoutFormatter(language, lines, readsJsx) { signatures = signatures };
        var outcome = reading.Run(text, newLine, indent, out formatted);
        if (outcome != LayoutOutcome.Formatted || reading.ambiguousSignatures.Count == 0)
        {
            return outcome;
        }

        var markupReading = new BraceLayoutFormatter(language, lines, readsJsx)
        {
            signatures = signatures,
            readsAmbiguousSignaturesAsMarkup = true,
        };
        if (reading.ambiguousSignatures.Count > 1
            || markupReading.Run(text, newLine, indent, out var alternative) != LayoutOutcome.Formatted
            || markupReading.ambiguousSignatures.Count > 1
            || alternative != formatted)
        {
            formatted = text;
            return LayoutOutcome.Invalid;
        }

        return outcome;
    }

    private LayoutOutcome Run(string text, string newLine, string indent, out string formatted)
    {
        var builder = new StringBuilder(text.Length);
        formatted = text;

        for (var number = 0; number < lines.Length; number++)
        {
            var line = lines[number];
            lineIndex = number;
            var preservesLine = openStrings > 0;
            var content = preservesLine ? line : line.TrimStart(' ', '\t');

            if (!preservesLine && content.Length > 0)
            {
                if (!LayoutLimit.TryAppendIndent(builder, indent, GetIndentationLevel(content)))
                {
                    return LayoutOutcome.TooLarge;
                }
            }

            builder.Append(content);
            if (number < lines.Length - 1)
            {
                builder.Append(newLine);
            }

            var isShebang = number == 0
                && IsScript
                && content.StartsWith("#!", StringComparison.Ordinal);
            trimmedLength = line.Length - content.Length;
            if (!isShebang && !ScanLine(content))
            {
                return LayoutOutcome.Invalid;
            }
        }

        if (frames.Count != 1 || root.Braces != 0 || root.Parentheses != 0 || root.Brackets != 0)
        {
            return LayoutOutcome.Invalid;
        }

        formatted = builder.ToString();
        return LayoutOutcome.Formatted;
    }

    private int GetIndentationLevel(string content)
    {
        if (language == BraceLanguage.CSharp && content[0] == '#')
        {
            return 0;
        }

        var braces = 0;
        var parentheses = 0;
        var brackets = 0;
        foreach (var character in content)
        {
            if (character == '}')
            {
                braces++;
            }
            else if (character == ')')
            {
                parentheses++;
            }
            else if (character == ']')
            {
                brackets++;
            }
            else
            {
                break;
            }
        }

        var hasContinuation = parenthesisDepth - parentheses > 0 || bracketDepth - brackets > 0;
        return Math.Max(0, braceDepth - braces) + (hasContinuation ? 1 : 0);
    }

    private bool ScanLine(string line)
    {
        var directive = ReadDirectiveName(line);
        if (ConditionalDirectives.Contains(directive))
        {
            if (conditionalDepth > 0 && frames.Peek() != root)
            {
                if (directive == "if")
                {
                    nestedConditionals++;
                }
                else if (nestedConditionals == 0)
                {
                    return false;
                }
                else if (directive == "endif")
                {
                    nestedConditionals--;
                }
            }

            if (frames.Peek() == root)
            {
                conditionalDepth += directive == "if" ? 1 : directive == "endif" ? -1 : 0;
            }
        }

        if (frames.Peek() == root && UnscannedDirectives.Contains(directive))
        {
            return true;
        }

        var continues = false;
        for (var index = 0; index < line.Length; index++)
        {
            var frame = frames.Peek();
            switch (frame.Kind)
            {
                case FrameKind.BlockComment:
                    var end = line.IndexOf("*/", index, StringComparison.Ordinal);
                    if (end < 0)
                    {
                        return true;
                    }

                    frames.Pop();
                    index = end + 1;
                    break;
                case FrameKind.Code:
                    if (StartsLineComment(line, index))
                    {
                        return true;
                    }

                    if (!ScanCode(line, ref index, frame))
                    {
                        return false;
                    }

                    break;
                case FrameKind.Raw:
                    ScanRawString(line, ref index, frame);
                    break;
                case FrameKind.JsxTag:
                    if (StartsLineComment(line, index))
                    {
                        return true;
                    }

                    if (!ScanJsxTag(line, ref index, frame))
                    {
                        return false;
                    }

                    break;
                case FrameKind.JsxChildren:
                    ScanJsxChildren(line, ref index);
                    break;
                case FrameKind.JsxAttribute:
                    if (line[index] == frame.Quote)
                    {
                        EndString();
                    }

                    break;
                default:
                    if (line[index] == '\\' && frame.Kind != FrameKind.Verbatim)
                    {
                        continues = index == line.Length - 1;
                        index++;
                    }
                    else
                    {
                        ScanString(line, ref index, frame);
                    }

                    break;
            }
        }

        return (nestedConditionals == 0 || frames.Peek() != root)
            && (frames.Peek().Kind != FrameKind.Quoted || (continues && language != BraceLanguage.CSharp));
    }

    private string ReadDirectiveName(string line)
    {
        var content = line.AsSpan().TrimStart(" \t");
        if (language != BraceLanguage.CSharp || !content.StartsWith('#'))
        {
            return string.Empty;
        }

        var name = content[1..].TrimStart();
        var length = 0;
        while (length < name.Length && char.IsAsciiLetter(name[length]))
        {
            length++;
        }

        return name[..length].ToString();
    }

    private bool StartsLineComment(string line, int index)
        => language != BraceLanguage.Css && line[index] == '/' && CharAt(line, index + 1) == '/';

    private bool ScanCode(string line, ref int index, Frame frame)
    {
        var character = line[index];
        if (char.IsWhiteSpace(character))
        {
            return true;
        }

        if (character == '/' && CharAt(line, index + 1) == '*')
        {
            frames.Push(new(FrameKind.BlockComment));
            index++;
            return true;
        }

        if (language == BraceLanguage.CSharp && TryStartCSharpString(line, ref index))
        {
            return true;
        }

        if (character is '"' or '\'')
        {
            StartString(new(FrameKind.Quoted) { Quote = character });
            return true;
        }

        if (IsScript)
        {
            if (StartsJsxElement(line, index))
            {
                PushTag(index);
                return true;
            }

            if (character == '<' && CharAt(line, index + 1) is '<' or '=')
            {
                index++;
                expressionStart = true;
                slash = SlashMeaning.Regex;
                return true;
            }

            if (character == '`')
            {
                StartString(new(FrameKind.Template) { Quote = character, Dollars = 1 });
                return true;
            }

            if (IsIdentifierPart(line, index) || character == '#')
            {
                ReadWord(line, ref index);
                return true;
            }

            if (character == '/')
            {
                return ScanSlash(line, ref index);
            }
        }
        else if (language == BraceLanguage.Css && character == '\\')
        {
            index++;
            return true;
        }

        return ScanPunctuator(line, ref index, frame);
    }

    private bool ScanPunctuator(string line, ref int index, Frame frame)
    {
        var character = line[index];
        var next = CharAt(line, index + 1);
        var precedingKeyword = controlKeyword;
        var closesControl = false;
        var startsExpression = true;
        controlKeyword = null;
        afterDot = character == '.';
        var isPostfixNot = character == '!'
            && language != BraceLanguage.JavaScript
            && slash == SlashMeaning.Division
            && tokenLine == lineIndex;
        tokenLine = lineIndex;
        var meaning = MeaningAfterPunctuator(character, next, slash, closesControl, isPostfixNot);

        switch (character)
        {
            case '{':
                frame.Braces++;
                braceDepth += openStrings == 0 ? 1 : 0;
                break;
            case '}':
                if (frames.Count > 1 && frame.Braces == 0)
                {
                    return TryCloseHole(line, ref index, frame);
                }

                if (--frame.Braces < 0)
                {
                    return false;
                }

                braceDepth -= openStrings == 0 ? 1 : 0;
                break;
            case '(':
                frame.Parentheses++;
                parenthesisDepth += openStrings == 0 ? 1 : 0;
                controlParentheses.Push(precedingKeyword);
                break;
            case ')':
                if (--frame.Parentheses < 0)
                {
                    return false;
                }

                parenthesisDepth -= openStrings == 0 ? 1 : 0;
                closesControl = controlParentheses.Pop() is not null;
                meaning = MeaningAfterPunctuator(character, next, slash, closesControl, isPostfixNot);
                startsExpression = closesControl;
                break;
            case '[':
                frame.Brackets++;
                bracketDepth += openStrings == 0 ? 1 : 0;
                break;
            case ']':
                if (--frame.Brackets < 0)
                {
                    return false;
                }

                bracketDepth -= openStrings == 0 ? 1 : 0;
                startsExpression = false;
                break;
            case '.':
                startsExpression = index > 0 && line[index - 1] == '.';
                break;
            case '+' or '-' when next == character:
                startsExpression = expressionStart;
                index++;
                break;
            case '!' when next != '=':
                startsExpression = !isPostfixNot;
                break;
            case '<' when next == '/' && CharAt(line, index + 2) is not ('/' or '*')
                && signatures?.ReadsClosingTag(lineIndex, trimmedLength + index + 1) != false:
                index++;
                meaning = SlashMeaning.Division;
                startsExpression = false;
                break;
            case ':' when IsFormatSpecifier(line, index, frame):
                var close = line.IndexOf('}', index);
                if (close < 0)
                {
                    return false;
                }

                index = close - 1;
                break;
            case ':' when next == ':':
                index++;
                break;
        }

        slash = meaning;
        expressionStart = startsExpression;
        memberStart = character is '{' or ';'
            || (character == ',' && frame.Openers.TryPeek(out var innermost) && innermost == '{')
            || (character == '|' && index > 0 && line[index - 1] == '{');
        if (character is '{' or '(' or '[')
        {
            frame.Openers.Push(character);
        }
        else if (character is '}' or ')' or ']')
        {
            frame.Openers.TryPop(out _);
        }
        return true;
    }

    private bool IsFormatSpecifier(string line, int index, Frame frame)
        => language == BraceLanguage.CSharp
            && frames.Count > 1
            && frame is { Braces: 0, Parentheses: 0, Brackets: 0 }
            && CharAt(line, index + 1) != ':';

    private static SlashMeaning MeaningAfterPunctuator(
        char character,
        char next,
        SlashMeaning previous,
        bool closesControl,
        bool isPostfixNot = false)
        => character switch
        {
            '}' => SlashMeaning.Ambiguous,
            ')' => closesControl ? SlashMeaning.Regex : SlashMeaning.Division,
            ']' => SlashMeaning.Division,
            '+' or '-' when next == character => previous,
            '!' when next != '=' => isPostfixNot ? SlashMeaning.Division : SlashMeaning.Regex,
            _ => SlashMeaning.Regex,
        };

    private static SlashMeaning MeaningAfterWord(string word, bool isMember)
        => isMember ? SlashMeaning.Division
            : ExpressionKeywords.Contains(word) ? SlashMeaning.Regex
            : ContextualKeywords.Contains(word) ? SlashMeaning.Ambiguous
            : SlashMeaning.Division;

    private void ReadWord(string line, ref int index)
    {
        var start = index;
        var isNumber = char.IsAsciiDigit(line[start]);
        while (index + 1 < line.Length
            && (IsIdentifierPart(line, index + 1)
                || (isNumber && line[index + 1] == '.')))
        {
            index++;
        }

        var word = line[start..(index + 1)];
        var isMember = afterDot;
        afterDot = false;
        var isForOf = !isMember && word == "of" && controlParentheses.TryPeek(out var enclosing) && enclosing == "for";
        controlKeyword = isMember ? null
            : ControlKeywords.Contains(word) ? word
            : word == "await" ? controlKeyword
            : null;
        expressionStart = !isMember && JsxPrefixKeywords.Contains(word);
        memberStart = false;
        tokenLine = lineIndex;
        slash = isForOf ? SlashMeaning.Regex : MeaningAfterWord(word, isMember);
    }

    private bool ScanSlash(string line, ref int index)
    {
        afterDot = false;
        controlKeyword = null;
        expressionStart = false;
        memberStart = false;
        var end = slash == SlashMeaning.Division ? -1 : FindRegexEnd(line, index);
        if (end >= 0 && slash == SlashMeaning.Regex)
        {
            index = end;
            tokenLine = lineIndex;
            slash = SlashMeaning.Division;
            return true;
        }

        if (end >= 0 && !ReadsAsDivision(line, index, end))
        {
            return false;
        }

        slash = SlashMeaning.Regex;
        expressionStart = true;
        return true;
    }

    private int FindRegexEnd(string line, int start)
    {
        if (!ReferenceEquals(regexLine, line))
        {
            regexLine = line;
            regexEnds = BuildRegexEnds(line);
        }

        return regexEnds![start + 1];
    }

    private static int[] BuildRegexEnds(string line)
    {
        var outside = new int[line.Length + 2];
        var inside = new int[line.Length + 2];
        outside[line.Length] = outside[line.Length + 1] = -1;
        inside[line.Length] = inside[line.Length + 1] = -1;
        for (var index = line.Length - 1; index >= 0; index--)
        {
            var step = line[index] == '\\' ? 2 : 1;
            var (nextOutside, nextInside) = (outside[index + step], inside[index + step]);
            (outside[index], inside[index]) = line[index] switch
            {
                '[' => (nextInside, nextInside),
                ']' => (nextOutside, nextOutside),
                '/' => (index, nextInside),
                _ => (nextOutside, nextInside),
            };
        }

        return outside;
    }

    private static bool ReadsAsDivision(string line, int start, int end)
    {
        if (CharAt(line, start + 1) == '>' || CharAt(line, end + 1) is '/' or '*')
        {
            return true;
        }

        var after = end + 1;
        var limit = Math.Min(line.Length, end + MaximumLookahead);
        while (after < limit && "dgimsuvy".Contains(line[after], StringComparison.Ordinal))
        {
            after++;
        }

        while (after < limit && char.IsWhiteSpace(line[after]))
        {
            after++;
        }

        var following = CharAt(line, after);
        return IsIdentifierPart(line, after)
            || following is '"' or '\'' or '`' or '{'
            || (end - start <= MaximumLookahead && IsStructurallyNeutral(line.AsSpan(start + 1, end - start - 1)));
    }

    private static bool IsStructurallyNeutral(ReadOnlySpan<char> body)
    {
        if (body.ContainsAny(QuoteCharacters) || body.Contains("/*", StringComparison.Ordinal))
        {
            return false;
        }

        var braces = 0;
        var parentheses = 0;
        var brackets = 0;
        foreach (var character in body)
        {
            braces += character == '{' ? 1 : character == '}' ? -1 : 0;
            parentheses += character == '(' ? 1 : character == ')' ? -1 : 0;
            brackets += character == '[' ? 1 : character == ']' ? -1 : 0;
            if (braces < 0 || parentheses < 0 || brackets < 0)
            {
                return false;
            }
        }

        return braces == 0 && parentheses == 0 && brackets == 0;
    }

    private bool TryStartCSharpString(string line, ref int index)
    {
        var quoteIndex = index;
        var dollars = 0;
        var isVerbatim = false;
        while (quoteIndex < line.Length && line[quoteIndex] is '$' or '@')
        {
            if (line[quoteIndex] == '$')
            {
                dollars++;
            }
            else
            {
                isVerbatim = true;
            }

            quoteIndex++;
        }

        if (CharAt(line, quoteIndex) != '"')
        {
            if (quoteIndex == index)
            {
                return false;
            }

            index = quoteIndex - 1;
            return true;
        }

        var quoteCount = CountRun(line, quoteIndex, '"');
        var kind = isVerbatim ? FrameKind.Verbatim
            : quoteCount >= 3 ? FrameKind.Raw
            : FrameKind.Quoted;
        StartString(new(kind) { Quote = '"', Dollars = dollars, QuoteCount = quoteCount });
        index = kind == FrameKind.Raw ? quoteIndex + quoteCount - 1 : quoteIndex;
        return true;
    }

    private void StartString(Frame frame)
    {
        frames.Push(frame);
        openStrings++;
    }

    private void EndString()
    {
        frames.Pop();
        openStrings--;
        tokenLine = lineIndex;
        expressionStart = false;
        memberStart = false;
        slash = SlashMeaning.Division;
        afterDot = false;
        controlKeyword = null;
    }

    private void ScanString(string line, ref int index, Frame frame)
    {
        var character = line[index];
        if (character == frame.Quote)
        {
            if (frame.Kind == FrameKind.Verbatim && CharAt(line, index + 1) == '"')
            {
                index++;
                return;
            }

            EndString();
        }
        else if (frame.Kind == FrameKind.Template)
        {
            if (character == '$' && CharAt(line, index + 1) == '{')
            {
                index++;
                OpenHole();
            }
        }
        else if (frame.Dollars > 0 && character is '{' or '}')
        {
            if (CharAt(line, index + 1) == character)
            {
                index++;
            }
            else if (character == '{')
            {
                OpenHole();
            }
        }
    }

    private void ScanRawString(string line, ref int index, Frame frame)
    {
        var character = line[index];
        if (character == '"')
        {
            var quotes = CountRun(line, index, '"');
            if (quotes >= frame.QuoteCount)
            {
                EndString();
                index += frame.QuoteCount - 1;
            }
            else
            {
                index += quotes - 1;
            }
        }
        else if (character == '{' && frame.Dollars > 0)
        {
            var braces = CountRun(line, index, '{');
            if (braces >= frame.Dollars)
            {
                OpenHole();
            }

            index += braces - 1;
        }
    }

    private void OpenHole()
    {
        frames.Push(new(FrameKind.Code));
        expressionStart = true;
        memberStart = false;
        slash = SlashMeaning.Regex;
        afterDot = false;
        controlKeyword = null;
    }

    private bool StartsJsxElement(string line, int index)
        => readsJsx
            && line[index] == '<'
            && expressionStart
            && signatures!.OpensMarkup(lineIndex, trimmedLength + index)
            && !StartsTypeParameters(line, index);

    private void PushTag(int index)
    {
        var (name, closes) = signatures!.ReadTag(lineIndex, trimmedLength + index);
        frames.Push(new(FrameKind.JsxTag) { Name = name, ClosesElement = closes });
    }

    private bool StartsTypeParameters(string line, int index)
    {
        var isSignature = signatures!.IsSignature(
            lineIndex,
            trimmedLength + index,
            allowsBody: index > 0 && char.IsAsciiLetter(line[index - 1]),
            isMember: memberStart,
            out var mayBeMarkup);
        if (!isSignature || !mayBeMarkup)
        {
            return isSignature;
        }

        ambiguousSignatures.Add((lineIndex, trimmedLength + index));
        return !readsAmbiguousSignaturesAsMarkup;
    }

    private sealed class TypeSignatureReader
    {
        private static readonly HashSet<string> TypeOperators = new(StringComparer.Ordinal)
        {
            "asserts", "extends", "implies", "infer", "is", "keyof", "new", "readonly", "renders", "typeof", "unique",
        };

        private static readonly Regex TagMarker = new(@"<\s*/|/\s*>", RegexOptions.NonBacktracking);

        private readonly string text;
        private readonly int[] lineStarts;
        private readonly Dictionary<int, int> brackets = [];
        private readonly Dictionary<int, int> angles = [];
        private readonly Dictionary<long, (ReturnTypeEnd End, bool SkippedLiteral)> returnTypes = [];
        private readonly HashSet<int> groupsWithLiterals = [];
        private readonly Dictionary<int, int> triviaEnds = [];
        private Dictionary<string, int>? closingTags;
        private int lastSelfClosing;
        private (int From, int To) nextNewLine = (-1, -1);
        private (int From, int To) nextCommentEnd = (-1, -1);
        private readonly HashSet<int> groupsWithClosingTags = [];
        private readonly Dictionary<int, int[]> regexEnds = [];
        private readonly Dictionary<int, (int End, bool HidesTag)> comments = [];
        private readonly string[] lines;
        private int unclosedCommentFrom = int.MaxValue;
        private int unclosedTemplateFrom = int.MaxValue;
        private readonly Dictionary<int, int> templateEnds = [];
        private (int From, int To) unclosedSingleQuote;
        private (int From, int To) unclosedDoubleQuote;

        public TypeSignatureReader(string[] lines)
        {
            this.lines = lines;
            text = string.Join('\n', lines);
            lineStarts = new int[lines.Length];
            for (var index = 1; index < lines.Length; index++)
            {
                lineStarts[index] = lineStarts[index - 1] + lines[index - 1].Length + 1;
            }
        }

        public bool HasSpacedTagMarker()
        {
            for (var index = 0; index < text.Length; index++)
            {
                if (text[index] is not ('<' or '/'))
                {
                    continue;
                }

                var next = SkipTrivia(index + 1);
                if (next > index + 1
                    && (text[index] == '<' ? StartsClosingSlash(next) : CharacterAt(next) == '>'))
                {
                    return true;
                }
            }

            return false;
        }

        public bool OpensMarkup(int lineIndex, int column)
        {
            var name = SkipTrivia(lineStarts[lineIndex] + column + 1);
            return CharacterAt(name) == '>' || (IsIdentifierPart(text, name) && !char.IsDigit(text[name]));
        }

        public (string Name, bool Closes) ReadTag(int lineIndex, int column)
        {
            var position = SkipTrivia(lineStarts[lineIndex] + column + 1);
            var closes = CharacterAt(position) == '/';
            if (closes)
            {
                position = SkipTrivia(position + 1);
            }

            return (ReadTagName(position).Name, closes);
        }

        private bool StartsClosingSlash(int position)
            => CharacterAt(position) == '/' && CharacterAt(position + 1) is not ('/' or '*');

        private (string Name, int End) ReadTagName(int position)
        {
            var name = new StringBuilder(ReadNameSegment(position));
            var end = position + name.Length;
            var separator = SkipTrivia(end);
            while (CharacterAt(separator) is '.' or ':')
            {
                var start = SkipTrivia(separator + 1);
                var segment = ReadNameSegment(start);
                name.Append(text[separator]).Append(segment);
                end = start + segment.Length;
                separator = SkipTrivia(end);
            }

            return (name.ToString(), end);
        }

        private string ReadNameSegment(int start)
        {
            var end = start;
            while (IsIdentifierPart(text, end) || CharacterAt(end) == '-')
            {
                end++;
            }

            return text[start..end];
        }

        public bool IsSignature(int lineIndex, int column, bool allowsBody, bool isMember, out bool mayBeMarkup)
        {
            mayBeMarkup = false;
            var typeStart = lineStarts[lineIndex] + column;
            if (CharacterAt(SkipTrivia(typeStart + 1)) == '>')
            {
                return false;
            }

            var typeEnd = Match(typeStart, angles);
            if (typeEnd < 0)
            {
                return false;
            }

            var parameters = Next(typeEnd + 1);
            if (parameters.Character != '(')
            {
                return false;
            }

            var parametersEnd = Match(parameters.Start, brackets);
            if (parametersEnd < 0)
            {
                return false;
            }

            var following = Next(parametersEnd + 1);
            if (groupsWithClosingTags.Contains(parameters.Start))
            {
                allowsBody = false;
                isMember = false;
            }

            var skippedLiteral = groupsWithLiterals.Contains(typeStart) || groupsWithLiterals.Contains(parameters.Start);
            if (following.Kind == TokenKind.Arrow)
            {
                mayBeMarkup = skippedLiteral && CanBeMarkup(typeStart);
                return true;
            }

            if (following.Character is ':' or '{' && allowsBody)
            {
                var body = Next(following.End);
                if (body.Kind != TokenKind.HiddenTag)
                {
                    mayBeMarkup = (skippedLiteral || body.Kind == TokenKind.Literal) && CanBeMarkup(typeStart);
                    return true;
                }
            }

            if (following.Character != ':')
            {
                return false;
            }

            var returnType = ReadReturnType(following.End);
            var isSignature = EndsAsSignature(returnType.End, isMember);
            mayBeMarkup = isSignature && (skippedLiteral || returnType.SkippedLiteral) && CanBeMarkup(typeStart);
            return isSignature;
        }

        private char CharacterAt(int position)
            => position < text.Length ? text[position] : '\0';

        private bool CanBeMarkup(int typeStart)
        {
            closingTags ??= IndexClosingTags();
            var nameStart = SkipTrivia(typeStart + 1);
            var name = ReadName(nameStart);
            var (tagName, nameEnd) = ReadTagName(nameStart);
            var following = SkipTrivia(nameEnd);
            if (!ContinuesTag(tagName, following))
            {
                return false;
            }

            return (closingTags.TryGetValue(name, out var closing) && closing > typeStart)
                || (CharacterAt(following) != '>' && lastSelfClosing > typeStart);
        }

        private bool ContinuesTag(string name, int following)
            => !name.EndsWith(':')
                && !name.EndsWith('.')
                && CharacterAt(following) switch
                {
                    '{' or '/' or '>' => true,
                    '<' => !name.Contains(':'),
                    _ => IsIdentifierPart(text, following) && !char.IsDigit(text[following]),
                };

        private Dictionary<string, int> IndexClosingTags()
        {
            lastSelfClosing = -1;
            for (var slash = text.IndexOf('/'); slash >= 0; slash = text.IndexOf('/', slash + 1))
            {
                if (CharacterAt(SkipTrivia(slash + 1)) == '>')
                {
                    lastSelfClosing = slash;
                }
            }

            var tags = new Dictionary<string, int>(StringComparer.Ordinal);
            var names = new Dictionary<int, string>();
            for (var tag = text.IndexOf('<'); tag >= 0; tag = text.IndexOf('<', tag + 1))
            {
                var slash = SkipTrivia(tag + 1);
                if (CharacterAt(slash) != '/')
                {
                    continue;
                }

                var nameStart = SkipTrivia(slash + 1);
                if (!names.TryGetValue(nameStart, out var name))
                {
                    names[nameStart] = name = ReadName(nameStart);
                }

                tags[name] = tag;
            }

            return tags;
        }

        private string ReadName(int start)
        {
            var end = start;
            while (IsIdentifierPart(text, end))
            {
                end++;
            }

            return text[start..end];
        }

        private int SkipTrivia(int position)
        {
            var visited = new List<int>();
            while (position < text.Length)
            {
                if (triviaEnds.TryGetValue(position, out var known))
                {
                    position = known;
                    break;
                }

                var start = position;
                if (char.IsWhiteSpace(text[position]))
                {
                    while (position < text.Length && char.IsWhiteSpace(text[position]))
                    {
                        position++;
                    }
                }
                else if (StartsWith(position, '/', '/'))
                {
                    position = FindForward("\n", position + 2, ref nextNewLine);
                }
                else if (StartsWith(position, '/', '*'))
                {
                    position = Math.Min(text.Length, FindForward("*/", position + 2, ref nextCommentEnd) + 2);
                }
                else
                {
                    break;
                }

                visited.Add(start);
            }

            foreach (var start in visited)
            {
                triviaEnds[start] = position;
            }

            return position;
        }

        private int FindForward(string marker, int start, ref (int From, int To) cache)
        {
            if (start < cache.From || start > cache.To)
            {
                var found = text.IndexOf(marker, start, StringComparison.Ordinal);
                cache = (start, found < 0 ? text.Length : found);
            }

            return cache.To;
        }

        private int Match(int open, Dictionary<int, int> matches)
        {
            if (matches.TryGetValue(open, out var known))
            {
                return known;
            }

            var openers = new Stack<int>();
            openers.Push(open);
            var position = open + 1;
            var previous = text[open];
            var meaning = SlashMeaning.Regex;
            while (true)
            {
                var token = Next(position, meaning);
                position = token.End;
                var opener = text[openers.Peek()];
                if (token.Kind is TokenKind.End or TokenKind.HiddenTag || (token.Kind == TokenKind.ClosingTag && opener == '<'))
                {
                    break;
                }

                if (token.Kind == TokenKind.ClosingTag)
                {
                    groupsWithClosingTags.Add(openers.Peek());
                    meaning = SlashMeaning.Division;
                    previous = '>';
                    continue;
                }

                if (token.Kind == TokenKind.Literal)
                {
                    groupsWithLiterals.Add(openers.Peek());
                }

                var character = token.Character;
                meaning = MeaningAfter(token, previous, meaning);
                if (character is '(' or '[' or '{' || (character == '<' && opener == '<'))
                {
                    var nested = character == '<' ? angles : brackets;
                    if (!nested.TryGetValue(token.Start, out var end))
                    {
                        openers.Push(token.Start);
                    }
                    else if (end < 0)
                    {
                        break;
                    }
                    else
                    {
                        PassContentsOutward(token.Start, openers.Peek());
                        position = end + 1;
                        character = text[end];
                        meaning = MeaningAfterGroup(token.Start, character);
                    }
                }
                else if (character is ')' or ']' or '}' || (character == '>' && opener == '<'))
                {
                    var expected = opener switch { '(' => ')', '[' => ']', '{' => '}', _ => '>' };
                    if (character != expected || (character == '>' && previous == '/'))
                    {
                        break;
                    }

                    var start = openers.Pop();
                    (opener == '<' ? angles : brackets)[start] = token.Start;
                    if (openers.Count == 0)
                    {
                        return token.Start;
                    }

                    PassContentsOutward(start, openers.Peek());
                    meaning = MeaningAfterGroup(start, character);
                }

                previous = character;
            }

            foreach (var start in openers)
            {
                (text[start] == '<' ? angles : brackets)[start] = -1;
            }

            return -1;
        }

        private void PassContentsOutward(int inner, int outer)
        {
            if (groupsWithClosingTags.Contains(inner))
            {
                groupsWithClosingTags.Add(outer);
            }

            if (groupsWithLiterals.Contains(inner))
            {
                groupsWithLiterals.Add(outer);
            }
        }

        private SlashMeaning MeaningAfter(Token token, char previousCharacter, SlashMeaning previous)
            => token.Kind switch
            {
                TokenKind.Word => MeaningAfterWord(text[token.Start..token.End], previousCharacter == '.'),
                TokenKind.Literal => SlashMeaning.Division,
                TokenKind.Arrow => SlashMeaning.Regex,
                _ => MeaningAfterPunctuator(
                    token.Character,
                    token.End - token.Start == 2 ? token.Character : text.Length > token.End ? text[token.End] : '\0',
                    previous,
                    closesControl: false),
            };

        private SlashMeaning MeaningAfterGroup(int open, char closer)
            => MeaningAfterPunctuator(closer, '\0', SlashMeaning.Regex, closer == ')' && FollowsControlKeyword(open));

        private bool FollowsControlKeyword(int open)
        {
            var end = open;
            while (end > 0 && char.IsWhiteSpace(text[end - 1]))
            {
                end--;
            }

            var start = end;
            while (start > 0 && IsIdentifierPart(text, start - 1))
            {
                start--;
            }

            return (start == 0 || text[start - 1] != '.') && ControlKeywords.Contains(text[start..end]);
        }

        private int? FindRegexLiteralEnd(int start)
        {
            var found = Array.BinarySearch(lineStarts, start);
            var number = found >= 0 ? found : ~found - 1;
            if (!regexEnds.TryGetValue(number, out var ends))
            {
                regexEnds[number] = ends = BuildRegexEnds(lines[number]);
            }

            var end = ends[start - lineStarts[number] + 1];
            return end < 0 ? null : lineStarts[number] + end + 1;
        }

        private static bool EndsAsSignature(ReturnTypeEnd end, bool isMember)
            => end == ReturnTypeEnd.Arrow || (end == ReturnTypeEnd.Member && isMember);

        private (ReturnTypeEnd End, bool SkippedLiteral) ReadReturnType(int position)
        {
            var visited = new List<(long Key, bool ReadsLiteral)>();
            var hasOperand = false;
            var skippedLiteral = false;
            ReturnTypeEnd? result = null;
            while (result is null)
            {
                var key = ((long)position << 1) | (hasOperand ? 1L : 0L);
                if (returnTypes.TryGetValue(key, out var known))
                {
                    (result, skippedLiteral) = known;
                    break;
                }

                var token = Next(position);
                visited.Add((key, token.Kind == TokenKind.Literal));
                position = token.End;
                switch (token.Kind)
                {
                    case TokenKind.Arrow:
                        result = ReturnTypeEnd.Arrow;
                        break;
                    case TokenKind.End or TokenKind.ClosingTag or TokenKind.HiddenTag:
                        result = ReturnTypeEnd.Unreadable;
                        break;
                    case TokenKind.Word when IsTypeOperator(token):
                        hasOperand = false;
                        break;
                    case TokenKind.Word or TokenKind.Literal:
                        if (hasOperand)
                        {
                            result = token.AfterNewLine ? ReturnTypeEnd.Member : ReturnTypeEnd.Unreadable;
                        }

                        hasOperand = true;
                        break;
                    default:
                        switch (token.Character)
                        {
                            case ',' or ';' or '}':
                                result = ReturnTypeEnd.Member;
                                break;
                            case '(' or '{' when hasOperand:
                                result = token.AfterNewLine ? ReturnTypeEnd.Member : ReturnTypeEnd.Unreadable;
                                break;
                            case '<' or '(' or '[' or '{':
                                var end = Match(token.Start, token.Character == '<' ? angles : brackets);
                                if (end < 0)
                                {
                                    result = ReturnTypeEnd.Unreadable;
                                    break;
                                }

                                visited[^1] = (key, groupsWithLiterals.Contains(token.Start));
                                position = end + 1;
                                hasOperand |= token.Character != '<';
                                break;
                            case '|' or '&' or '?' or ':' or '.' or '-' or '+' or '*' or '%':
                                hasOperand = false;
                                break;
                            default:
                                result = ReturnTypeEnd.Unreadable;
                                break;
                        }

                        break;
                }
            }

            for (var index = visited.Count - 1; index >= 0; index--)
            {
                skippedLiteral |= visited[index].ReadsLiteral;
                returnTypes[visited[index].Key] = (result.Value, skippedLiteral);
            }

            return (result.Value, skippedLiteral);
        }

        private bool IsTypeOperator(Token token)
            => TypeOperators.GetAlternateLookup<ReadOnlySpan<char>>().Contains(text.AsSpan(token.Start, token.End - token.Start));

        private Token Next(int position, SlashMeaning slash = SlashMeaning.Division)
        {
            var afterNewLine = false;
            while (position < text.Length)
            {
                var skipped = position;
                if (char.IsWhiteSpace(text[position]))
                {
                    position++;
                }
                else if (StartsWith(position, '/', '/')
                    || (StartsWith(position, '/', '*') && position < unclosedCommentFrom))
                {
                    if (HidesTag(ref position))
                    {
                        return new(TokenKind.HiddenTag, '\0', skipped, position, afterNewLine);
                    }

                    if (position == skipped)
                    {
                        break;
                    }
                }
                else
                {
                    break;
                }

                afterNewLine |= text.AsSpan(skipped, position - skipped).Contains('\n');
            }

            if (position >= text.Length)
            {
                return new(TokenKind.End, '\0', text.Length, text.Length, afterNewLine);
            }

            var character = text[position];
            if (IsWordCharacter(position))
            {
                var end = position + 1;
                while (end < text.Length && IsWordCharacter(end))
                {
                    end++;
                }

                return new(TokenKind.Word, '\0', position, end, afterNewLine);
            }

            var literalEnd = character switch
            {
                '\'' => FindQuoteEnd(position, ref unclosedSingleQuote),
                '"' => FindQuoteEnd(position, ref unclosedDoubleQuote),
                '`' => FindTemplateEnd(position),
                _ => -1,
            };
            if (literalEnd >= 0)
            {
                return new(TokenKind.Literal, '\0', position, literalEnd, afterNewLine);
            }

            if (StartsWith(position, '=', '>'))
            {
                return new(TokenKind.Arrow, '\0', position, position + 2, afterNewLine);
            }

            if (character == '<' && SkipTrivia(position + 1) is var closingSlash && FindClosingTagEnd(closingSlash) is { } closingEnd)
            {
                return new(TokenKind.ClosingTag, character, position, closingEnd, afterNewLine);
            }

            if (character == '/' && slash == SlashMeaning.Regex && FindRegexLiteralEnd(position) is { } regexEnd)
            {
                return new(TokenKind.Literal, '\0', position, regexEnd, afterNewLine);
            }

            var length = StartsWith(position, '+', '+') || StartsWith(position, '-', '-') ? 2 : 1;
            return new(TokenKind.Punctuator, character, position, position + length, afterNewLine);
        }

        public bool ReadsClosingTag(int lineIndex, int slashColumn)
            => FindClosingTagEnd(lineStarts[lineIndex] + slashColumn) is not null;

        private int? FindClosingTagEnd(int slash)
        {
            if (!StartsClosingSlash(slash))
            {
                return null;
            }

            var end = SkipTrivia(ReadTagName(SkipTrivia(slash + 1)).End);
            return CharacterAt(end) == '>' ? end + 1 : null;
        }

        private int FindQuoteEnd(int start, ref (int From, int To) unclosed)
        {
            if (start >= unclosed.From && start < unclosed.To)
            {
                return -1;
            }

            var end = start + 1;
            while (end < text.Length && text[end] != '\n')
            {
                if (text[end] == text[start])
                {
                    return end + 1;
                }

                end += text[end] == '\\' ? 2 : 1;
            }

            unclosed = (start, end);
            return -1;
        }

        private int FindTemplateEnd(int start)
        {
            if (templateEnds.TryGetValue(start, out var known))
            {
                return known;
            }

            if (start >= unclosedTemplateFrom)
            {
                return -1;
            }

            var templates = new Stack<(int Start, int Braces)>();
            templates.Push((start, 0));
            var inHole = false;
            var readsHole = false;
            var position = start + 1;
            var previous = '{';
            var meaning = SlashMeaning.Regex;
            while (position < text.Length)
            {
                if (!inHole)
                {
                    if (text[position] == '\\')
                    {
                        position += 2;
                    }
                    else if (text[position] == '`')
                    {
                        var closed = templates.Pop().Start;
                        templateEnds[closed] = ++position;
                        if (templates.Count == 0)
                        {
                            return position;
                        }

                        inHole = true;
                        previous = '`';
                        meaning = SlashMeaning.Division;
                    }
                    else if (StartsWith(position, '$', '{'))
                    {
                        position += 2;
                        inHole = true;
                        readsHole = true;
                        previous = '{';
                        meaning = SlashMeaning.Regex;
                    }
                    else
                    {
                        position++;
                    }

                    continue;
                }

                position = SkipTrivia(position);
                if (position >= text.Length)
                {
                    break;
                }

                if (text[position] == '`')
                {
                    if (!templateEnds.TryGetValue(position, out var end))
                    {
                        templates.Push((position++, 0));
                        inHole = false;
                        continue;
                    }

                    if (end < 0)
                    {
                        break;
                    }

                    position = end;
                    previous = '`';
                    meaning = SlashMeaning.Division;
                    continue;
                }

                var token = Next(position, meaning);
                position = token.End;
                var character = token.Character;
                meaning = MeaningAfter(token, previous, meaning);
                previous = character;
                var (opening, braces) = templates.Peek();
                if (character == '{')
                {
                    templates.Pop();
                    templates.Push((opening, braces + 1));
                }
                else if (character == '}')
                {
                    templates.Pop();
                    templates.Push((opening, Math.Max(0, braces - 1)));
                    inHole = braces > 0;
                }
            }

            foreach (var (opening, _) in templates)
            {
                templateEnds[opening] = -1;
            }

            if (!readsHole)
            {
                unclosedTemplateFrom = start;
            }

            return -1;
        }

        private bool StartsWith(int position, char first, char second)
            => position + 1 < text.Length && text[position] == first && text[position + 1] == second;

        private bool IsWordCharacter(int position)
            => IsIdentifierPart(text, position) || text[position] == '#';

        private bool HidesTag(ref int position)
        {
            if (!comments.TryGetValue(position, out var comment))
            {
                var isBlock = text[position + 1] == '*';
                var bodyEnd = text.IndexOf(isBlock ? "*/" : "\n", position + 2, StringComparison.Ordinal);
                if (isBlock && bodyEnd < 0)
                {
                    unclosedCommentFrom = position;
                    return false;
                }

                bodyEnd = bodyEnd < 0 ? text.Length : bodyEnd;
                var body = text.AsSpan(position + 2, bodyEnd - position - 2);
                comment = (
                    isBlock ? bodyEnd + 2 : bodyEnd,
                    TagMarker.IsMatch(body));
                comments[position] = comment;
            }

            position = comment.End;
            return comment.HidesTag;
        }

        private enum ReturnTypeEnd
        {
            Unreadable,
            Arrow,
            Member,
        }

        private enum TokenKind
        {
            End,
            Word,
            Literal,
            Arrow,
            ClosingTag,
            HiddenTag,
            Punctuator,
        }

        private readonly record struct Token(TokenKind Kind, char Character, int Start, int End, bool AfterNewLine);
    }

    private void OpenJsxHole()
    {
        OpenHole();
        braceDepth += openStrings == 0 ? 1 : 0;
    }

    private bool ScanJsxTag(string line, ref int index, Frame tag)
    {
        var character = line[index];
        var next = CharAt(line, index + 1);
        if (char.IsWhiteSpace(character))
        {
            return true;
        }

        if (character == '/' && next == '*')
        {
            frames.Push(new(FrameKind.BlockComment));
            index++;
            return true;
        }

        var awaitsValue = tag.AwaitsValue;
        tag.AwaitsValue = character == '=';
        if (character is '"' or '\'')
        {
            StartString(new(FrameKind.JsxAttribute) { Quote = character });
        }
        else if (character == '{')
        {
            OpenJsxHole();
        }
        else if (character == '<' && (tag.TypeArgumentDepth > 0 || !awaitsValue))
        {
            tag.TypeArgumentDepth++;
        }
        else if (character == '<')
        {
            PushTag(index);
            return !frames.Peek().ClosesElement;
        }
        else if (character == '>' && tag.TypeArgumentDepth > 0)
        {
            tag.TypeArgumentDepth -= index > 0 && line[index - 1] == '=' ? 0 : 1;
        }
        else if (character == '/')
        {
            tag.HasSlash = true;
        }
        else if (character == '>' && tag.HasSlash && !tag.ClosesElement)
        {
            CloseJsx();
        }
        else if (character == '>')
        {
            frames.Pop();
            if (!tag.ClosesElement)
            {
                frames.Push(new(FrameKind.JsxChildren) { Name = tag.Name });
                return true;
            }

            var opened = frames.Peek().Name;
            if (opened != tag.Name)
            {
                return false;
            }

            CloseJsx();
        }

        return true;
    }

    private static bool IsIdentifierPart(string value, int index)
    {
        if (index >= value.Length)
        {
            return false;
        }

        var character = value[index];
        if (char.IsAscii(character))
        {
            return char.IsAsciiLetterOrDigit(character) || character is '_' or '$';
        }

        var start = char.IsLowSurrogate(character) && index > 0 && char.IsHighSurrogate(value[index - 1]) ? index - 1 : index;
        return character is '\u200C' or '\u200D'
            || (Rune.TryGetRuneAt(value, start, out var rune)
                && Rune.GetUnicodeCategory(rune) is UnicodeCategory.UppercaseLetter
                    or UnicodeCategory.LowercaseLetter
                    or UnicodeCategory.TitlecaseLetter
                    or UnicodeCategory.ModifierLetter
                    or UnicodeCategory.OtherLetter
                    or UnicodeCategory.LetterNumber
                    or UnicodeCategory.NonSpacingMark
                    or UnicodeCategory.SpacingCombiningMark
                    or UnicodeCategory.DecimalDigitNumber
                    or UnicodeCategory.ConnectorPunctuation);
    }

    private void ScanJsxChildren(string line, ref int index)
    {
        if (line[index] == '{')
        {
            OpenJsxHole();
        }
        else if (line[index] == '<')
        {
            PushTag(index);
        }
    }

    private void CloseJsx()
    {
        frames.Pop();
        tokenLine = lineIndex;
        expressionStart = false;
        memberStart = false;
        slash = SlashMeaning.Division;
        afterDot = false;
        controlKeyword = null;
    }

    private bool TryCloseHole(string line, ref int index, Frame hole)
    {
        if (hole.Parentheses != 0 || hole.Brackets != 0)
        {
            return false;
        }

        frames.Pop();
        var text = frames.Peek();
        if (text.Kind is FrameKind.JsxTag or FrameKind.JsxChildren)
        {
            braceDepth -= openStrings == 0 ? 1 : 0;
        }

        if (text.Kind == FrameKind.Raw)
        {
            if (CountRun(line, index, '}') < text.Dollars)
            {
                return false;
            }

            index += text.Dollars - 1;
        }

        return true;
    }

    private static char CharAt(string line, int index)
        => index < line.Length ? line[index] : '\0';

    private static int CountRun(string text, int start, char character)
    {
        var index = start;
        while (index < text.Length && text[index] == character)
        {
            index++;
        }

        return index - start;
    }

    private sealed class Frame(FrameKind kind)
    {
        public FrameKind Kind { get; } = kind;

        public char Quote { get; init; }

        public int QuoteCount { get; init; }

        public int Dollars { get; init; }

        public int Braces { get; set; }

        public int Parentheses { get; set; }

        public int Brackets { get; set; }

        public Stack<char> Openers { get; } = new();

        public bool ClosesElement { get; init; }

        public string? Name { get; init; }

        public int TypeArgumentDepth { get; set; }

        public bool AwaitsValue { get; set; }

        public bool HasSlash { get; set; }
    }

    private enum FrameKind
    {
        Code,
        BlockComment,
        Quoted,
        Verbatim,
        Raw,
        Template,
        JsxTag,
        JsxChildren,
        JsxAttribute,
    }

    private enum SlashMeaning
    {
        Regex,
        Division,
        Ambiguous,
    }
}
