namespace Fumilume.Services;

internal static class BracketPairService
{
    private static readonly HashSet<string> CSharpExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".cs",
        ".csx",
    };

    public static BracketLanguage LanguageFor(string? filePath)
    {
        var extension = Path.GetExtension(filePath) ?? string.Empty;
        if (CSharpExtensions.Contains(extension))
        {
            return BracketLanguage.CSharp;
        }

        if (string.Equals(extension, ".json", StringComparison.OrdinalIgnoreCase))
        {
            return BracketLanguage.Json;
        }

        if (string.Equals(extension, ".jsonc", StringComparison.OrdinalIgnoreCase))
        {
            return BracketLanguage.JsonWithComments;
        }

        return BracketLanguage.None;
    }

    public static BracketAnalysis Analyze(string text, BracketLanguage language)
    {
        if (language == BracketLanguage.None || text.Length == 0)
        {
            return BracketAnalysis.Empty;
        }

        var tokens = new List<BracketToken>();
        var openTokens = new Stack<int>();
        var mode = ScanMode.Code;
        var rawQuoteCount = 0;
        var allowComments = language is BracketLanguage.CSharp or BracketLanguage.JsonWithComments;

        for (var offset = 0; offset < text.Length; offset++)
        {
            var current = text[offset];
            var next = offset + 1 < text.Length ? text[offset + 1] : '\0';

            switch (mode)
            {
                case ScanMode.LineComment:
                    if (current is '\r' or '\n')
                    {
                        mode = ScanMode.Code;
                    }

                    continue;

                case ScanMode.BlockComment:
                    if (current == '*' && next == '/')
                    {
                        mode = ScanMode.Code;
                        offset++;
                    }

                    continue;

                case ScanMode.String:
                    if (current == '\\')
                    {
                        offset++;
                    }
                    else if (current == '"' || current is '\r' or '\n')
                    {
                        mode = ScanMode.Code;
                    }

                    continue;

                case ScanMode.VerbatimString:
                    if (current == '"' && next == '"')
                    {
                        offset++;
                    }
                    else if (current == '"')
                    {
                        mode = ScanMode.Code;
                    }

                    continue;

                case ScanMode.Character:
                    if (current == '\\')
                    {
                        offset++;
                    }
                    else if (current == '\'' || current is '\r' or '\n')
                    {
                        mode = ScanMode.Code;
                    }

                    continue;

                case ScanMode.RawString:
                    if (current == '"')
                    {
                        var runLength = CountRun(text, offset, '"');
                        if (runLength >= rawQuoteCount)
                        {
                            offset += rawQuoteCount - 1;
                            mode = ScanMode.Code;
                        }
                        else
                        {
                            offset += runLength - 1;
                        }
                    }

                    continue;
            }

            if (allowComments && current == '/' && next == '/')
            {
                mode = ScanMode.LineComment;
                offset++;
                continue;
            }

            if (allowComments && current == '/' && next == '*')
            {
                mode = ScanMode.BlockComment;
                offset++;
                continue;
            }

            if (language == BracketLanguage.CSharp
                && TrySkipInterpolatedString(text, offset, out var interpolatedEnd))
            {
                offset = interpolatedEnd;
                continue;
            }

            if (language == BracketLanguage.CSharp && current == '@' && next == '"')
            {
                mode = ScanMode.VerbatimString;
                offset++;
                continue;
            }

            if (current == '"')
            {
                rawQuoteCount = language == BracketLanguage.CSharp ? CountRun(text, offset, '"') : 0;
                if (rawQuoteCount >= 3)
                {
                    mode = ScanMode.RawString;
                    offset += rawQuoteCount - 1;
                }
                else
                {
                    mode = ScanMode.String;
                }

                continue;
            }

            if (language == BracketLanguage.CSharp && current == '\'')
            {
                mode = ScanMode.Character;
                continue;
            }

            if (IsOpening(current))
            {
                tokens.Add(new BracketToken(offset, current, openTokens.Count));
                openTokens.Push(tokens.Count - 1);
                continue;
            }

            if (!IsClosing(current))
            {
                continue;
            }

            if (openTokens.TryPeek(out var openingIndex)
                && IsPair(tokens[openingIndex].Character, current))
            {
                openTokens.Pop();
                var opening = tokens[openingIndex];
                tokens[openingIndex] = opening with { PairOffset = offset };
                tokens.Add(new BracketToken(offset, current, opening.Depth, opening.Offset));
            }
            else
            {
                tokens.Add(new BracketToken(offset, current, Math.Max(0, openTokens.Count - 1)));
            }
        }

        return new BracketAnalysis(tokens);
    }

    private static int CountRun(string text, int start, char value)
    {
        var count = 0;
        while (start + count < text.Length && text[start + count] == value)
        {
            count++;
        }

        return count;
    }

    private static bool TrySkipInterpolatedString(string text, int start, out int endOffset)
    {
        endOffset = start;
        if (!TryReadInterpolatedOpening(text, start, out var quoteOffset, out var verbatim))
        {
            return false;
        }

        endOffset = FindInterpolatedStringEnd(text, quoteOffset, verbatim);
        return true;
    }

    private static InterpolationFrame ReadInterpolationFrame(string text, ref int quoteOffset, bool verbatim)
    {
        var quoteCount = CountRun(text, quoteOffset, '"');
        if (verbatim || quoteCount < 3)
        {
            return new InterpolationFrame(verbatim, BraceDepth: 0);
        }

        var dollars = 0;
        for (var offset = quoteOffset - 1; offset >= 0 && text[offset] == '$'; offset--)
        {
            dollars++;
        }

        quoteOffset += quoteCount - 1;
        return new InterpolationFrame(Verbatim: false, BraceDepth: 0, QuoteCount: quoteCount, Dollars: dollars);
    }

    private static int SkipFormatSpecifier(string text, int colon, bool verbatim, bool raw)
    {
        var offset = colon + 1;
        while (offset < text.Length && text[offset] is not ('}' or '\r' or '\n'))
        {
            if (text[offset] == '\\' && !verbatim && !raw)
            {
                offset++;
            }
            else if (text[offset] == '"')
            {
                if (!verbatim || offset + 1 >= text.Length || text[offset + 1] != '"')
                {
                    break;
                }

                offset++;
            }

            offset++;
        }

        return offset - 1;
    }

    private static bool TryReadInterpolatedOpening(string text, int start, out int quoteOffset, out bool verbatim)
    {
        quoteOffset = -1;
        verbatim = false;

        if (text[start] == '@'
            && start + 2 < text.Length
            && text[start + 1] == '$'
            && text[start + 2] == '"')
        {
            quoteOffset = start + 2;
            verbatim = true;
        }
        else if (text[start] == '$'
            && (start == 0 || text[start - 1] != '$'
                || (start + 1 < text.Length && text[start + 1] == '@')))
        {
            var dollarCount = CountRun(text, start, '$');
            var afterDollars = start + dollarCount;
            if (dollarCount == 1
                && afterDollars + 1 < text.Length
                && text[afterDollars] == '@'
                && text[afterDollars + 1] == '"')
            {
                quoteOffset = afterDollars + 1;
                verbatim = true;
            }
            else if (afterDollars < text.Length && text[afterDollars] == '"')
            {
                quoteOffset = afterDollars;
            }
        }

        return quoteOffset >= 0;
    }

    private static int FindInterpolatedStringEnd(string text, int openingQuoteOffset, bool verbatim)
    {
        var frames = new Stack<InterpolationFrame>();
        var contentOffset = openingQuoteOffset;
        frames.Push(ReadInterpolationFrame(text, ref contentOffset, verbatim));

        for (var offset = contentOffset + 1; offset < text.Length; offset++)
        {
            var frame = frames.Pop();
            var current = text[offset];
            var next = offset + 1 < text.Length ? text[offset + 1] : '\0';

            if (frame.BraceDepth == 0 && frame.QuoteCount > 0)
            {
                if (current == '"')
                {
                    var quotes = CountRun(text, offset, '"');
                    if (quotes >= frame.QuoteCount)
                    {
                        offset += frame.QuoteCount - 1;
                        if (frames.Count == 0)
                        {
                            return offset;
                        }

                        continue;
                    }

                    offset += quotes - 1;
                    frames.Push(frame);
                }
                else if (current == '{')
                {
                    var braces = CountRun(text, offset, '{');
                    offset += braces - 1;
                    frames.Push(frame);
                    if (braces >= frame.Dollars)
                    {
                        frames.Push(new InterpolationFrame(Verbatim: false, BraceDepth: 1));
                    }
                }
                else
                {
                    frames.Push(frame);
                }
            }
            else if (frame.BraceDepth == 0)
            {
                if (current == '"' && !(frame.Verbatim && next == '"')
                    || (!frame.Verbatim && current is '\r' or '\n'))
                {
                    if (frames.Count == 0)
                    {
                        return offset;
                    }

                    continue;
                }

                frames.Push(frame);
                if (!frame.Verbatim && current == '\\')
                {
                    offset += next is '\r' or '\n' ? 0 : 1;
                }
                else if (current == '"' || (current is '{' or '}' && next == current))
                {
                    offset++;
                }
                else if (current == '{')
                {
                    frames.Push(new InterpolationFrame(Verbatim: false, BraceDepth: 1));
                }
            }
            else if (TryReadInterpolatedOpening(text, offset, out var quoteOffset, out var nestedVerbatim))
            {
                frames.Push(frame);
                frames.Push(ReadInterpolationFrame(text, ref quoteOffset, nestedVerbatim));
                offset = quoteOffset;
            }
            else if (current == '}')
            {
                if (frame.BraceDepth > 1)
                {
                    frames.Push(frame with { BraceDepth = frame.BraceDepth - 1 });
                }
                else if (frames.TryPeek(out var enclosing) && enclosing.QuoteCount > 0)
                {
                    offset += Math.Min(CountRun(text, offset, '}'), enclosing.Dollars) - 1;
                }
            }
            else if (current is '(' or '[')
            {
                frames.Push(frame with { Nesting = frame.Nesting + 1 });
            }
            else if (current is ')' or ']')
            {
                frames.Push(frame with { Nesting = frame.Nesting - 1 });
            }
            else if (current == ':' && next == ':')
            {
                frames.Push(frame);
                offset++;
            }
            else if (current == ':' && frame is { BraceDepth: 1, Nesting: 0 }
                && frames.TryPeek(out var owner))
            {
                frames.Push(frame);
                offset = SkipFormatSpecifier(text, offset, owner.Verbatim, owner.QuoteCount > 0);
            }
            else if (current == '{')
            {
                frames.Push(frame with { BraceDepth = frame.BraceDepth + 1 });
            }
            else
            {
                frames.Push(frame);
                offset = SkipTokenInHole(text, offset);
            }
        }

        return text.Length - 1;
    }

    private static int SkipTokenInHole(string text, int offset)
    {
        var current = text[offset];
        var next = offset + 1 < text.Length ? text[offset + 1] : '\0';

        if (current == '@' && next == '"')
        {
            return FindVerbatimStringEnd(text, offset + 1);
        }

        if (current == '"')
        {
            var quoteCount = CountRun(text, offset, '"');
            return quoteCount >= 3
                ? FindRawStringEnd(text, offset, quoteCount)
                : FindStringEnd(text, offset, '"');
        }

        if (current == '\'')
        {
            return FindStringEnd(text, offset, '\'');
        }

        if (current == '/' && next == '/')
        {
            return FindLineEnd(text, offset + 2);
        }

        if (current == '/' && next == '*')
        {
            return FindBlockCommentEnd(text, offset + 2);
        }

        return offset;
    }

    private static int FindStringEnd(string text, int openingQuoteOffset, char quote)
    {
        for (var offset = openingQuoteOffset + 1; offset < text.Length; offset++)
        {
            if (text[offset] == '\\')
            {
                offset++;
            }
            else if (text[offset] == quote || text[offset] is '\r' or '\n')
            {
                return offset;
            }
        }

        return text.Length - 1;
    }

    private static int FindVerbatimStringEnd(string text, int openingQuoteOffset)
    {
        for (var offset = openingQuoteOffset + 1; offset < text.Length; offset++)
        {
            if (text[offset] != '"')
            {
                continue;
            }

            if (offset + 1 < text.Length && text[offset + 1] == '"')
            {
                offset++;
                continue;
            }

            return offset;
        }

        return text.Length - 1;
    }

    private static int FindRawStringEnd(string text, int openingQuoteOffset, int quoteCount)
    {
        for (var offset = openingQuoteOffset + quoteCount; offset < text.Length; offset++)
        {
            if (text[offset] == '"')
            {
                var runLength = CountRun(text, offset, '"');
                if (runLength >= quoteCount)
                {
                    return offset + quoteCount - 1;
                }

                offset += runLength - 1;
            }
        }

        return text.Length - 1;
    }

    private static int FindLineEnd(string text, int start)
    {
        var offset = start;
        while (offset < text.Length && text[offset] is not ('\r' or '\n'))
        {
            offset++;
        }

        return Math.Min(offset, text.Length - 1);
    }

    private static int FindBlockCommentEnd(string text, int start)
    {
        for (var offset = start; offset + 1 < text.Length; offset++)
        {
            if (text[offset] == '*' && text[offset + 1] == '/')
            {
                return offset + 1;
            }
        }

        return text.Length - 1;
    }

    private static bool IsOpening(char value) => value is '(' or '[' or '{';

    private static bool IsClosing(char value) => value is ')' or ']' or '}';

    private static bool IsPair(char opening, char closing)
        => (opening, closing) is ('(', ')') or ('[', ']') or ('{', '}');

    private readonly record struct InterpolationFrame(
        bool Verbatim,
        int BraceDepth,
        int QuoteCount = 0,
        int Dollars = 0,
        int Nesting = 0);

    private enum ScanMode
    {
        Code,
        LineComment,
        BlockComment,
        String,
        VerbatimString,
        Character,
        RawString,
    }
}

internal enum BracketLanguage
{
    None,
    CSharp,
    Json,
    JsonWithComments,
}

internal readonly record struct BracketToken(
    int Offset,
    char Character,
    int Depth,
    int PairOffset = -1);

internal sealed class BracketAnalysis
{
    public static BracketAnalysis Empty { get; } = new([]);

    private readonly BracketToken[] _tokens;
    private readonly Dictionary<int, BracketToken> _tokensByOffset;

    public BracketAnalysis(IEnumerable<BracketToken> tokens)
    {
        _tokens = [.. tokens];
        _tokensByOffset = _tokens.ToDictionary(token => token.Offset);
    }

    public IReadOnlyList<BracketToken> Tokens => _tokens;

    public IEnumerable<BracketToken> InRange(int startOffset, int endOffset)
    {
        var low = 0;
        var high = _tokens.Length;
        while (low < high)
        {
            var middle = low + ((high - low) / 2);
            if (_tokens[middle].Offset < startOffset)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        for (var index = low; index < _tokens.Length && _tokens[index].Offset < endOffset; index++)
        {
            yield return _tokens[index];
        }
    }

    public bool TryGetPairBesideCaret(int caretOffset, out BracketToken token, out BracketToken pair)
    {
        if (caretOffset > 0 && TryGetPair(caretOffset - 1, out token, out pair))
        {
            return true;
        }

        return TryGetPair(caretOffset, out token, out pair);
    }

    private bool TryGetPair(int offset, out BracketToken token, out BracketToken pair)
    {
        if (_tokensByOffset.TryGetValue(offset, out token)
            && token.PairOffset >= 0
            && _tokensByOffset.TryGetValue(token.PairOffset, out pair))
        {
            return true;
        }

        token = default;
        pair = default;
        return false;
    }
}
