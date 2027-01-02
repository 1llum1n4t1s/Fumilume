using AvaloniaEdit;
using AvaloniaEdit.Document;
using AvaloniaEdit.Indentation;
using AvaloniaEdit.Indentation.CSharp;

namespace Fumilume.Services;

internal static class EditorIndentationService
{
    public static IIndentationStrategy Resolve(string? filePath, TextEditorOptions options)
    {
        var language = BracketPairService.LanguageFor(filePath);
        return language switch
        {
            BracketLanguage.CSharp => new CSharpIndentationStrategy(options),
            BracketLanguage.Json or BracketLanguage.JsonWithComments
                => new JsonIndentationStrategy(options.IndentationString, language),
            _ => new DefaultIndentationStrategy(),
        };
    }

    public static int IndentLine(
        TextDocument document,
        int offset,
        string? filePath,
        TextEditorOptions options)
    {
        var line = document.GetLineByOffset(Math.Clamp(offset, 0, document.TextLength));
        Resolve(filePath, options).IndentLine(document, line);

        line = document.GetLineByNumber(line.LineNumber);
        var text = document.GetText(line);
        var indentationLength = 0;
        while (indentationLength < text.Length && text[indentationLength] is ' ' or '\t')
        {
            indentationLength++;
        }

        return line.Offset + indentationLength;
    }
}

internal sealed class JsonIndentationStrategy(
    string indentationString,
    BracketLanguage language = BracketLanguage.Json) : IIndentationStrategy
{
    public void IndentLine(TextDocument document, DocumentLine line)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(line);

        var tokens = BracketPairService.Analyze(document.Text, language).Tokens;
        var depth = 0;
        foreach (var token in tokens)
        {
            if (token.Offset >= line.Offset)
            {
                break;
            }

            depth = StepDepth(depth, token);
        }

        var text = document.GetText(line);
        var existingIndentLength = CountIndentLength(text);
        if (StartsWithClosingBracket(text, existingIndentLength))
        {
            depth = Math.Max(0, depth - 1);
        }

        var unit = DetectIndentUnit(document, tokens, line.LineNumber);
        document.Replace(
            line.Offset,
            existingIndentLength,
            string.Concat(Enumerable.Repeat(unit, depth)),
            OffsetChangeMappingType.RemoveAndInsert);
    }

    private string DetectIndentUnit(TextDocument document, IReadOnlyList<BracketToken> tokens, int excludedLineNumber)
    {
        var depth = 0;
        var tokenIndex = 0;
        for (var lineNumber = 1; lineNumber <= document.LineCount; lineNumber++)
        {
            var line = document.GetLineByNumber(lineNumber);
            while (tokenIndex < tokens.Count && tokens[tokenIndex].Offset < line.Offset)
            {
                depth = StepDepth(depth, tokens[tokenIndex]);
                tokenIndex++;
            }

            if (line.LineNumber == excludedLineNumber)
            {
                continue;
            }

            var text = document.GetText(line);
            var indentLength = CountIndentLength(text);
            if (indentLength == 0 || indentLength == text.Length)
            {
                continue;
            }

            var lineDepth = StartsWithClosingBracket(text, indentLength) ? depth - 1 : depth;
            if (lineDepth == 1)
            {
                return text[..indentLength];
            }
        }

        return indentationString;
    }

    private static int StepDepth(int depth, BracketToken token)
        => Math.Max(0, depth + (token.Character is '(' or '[' or '{' ? 1 : -1));

    private static int CountIndentLength(string text)
    {
        var length = 0;
        while (length < text.Length && text[length] is ' ' or '\t')
        {
            length++;
        }

        return length;
    }

    private static bool StartsWithClosingBracket(string text, int indentLength)
        => indentLength < text.Length && text[indentLength] is ']' or '}';

    public void IndentLines(TextDocument document, int beginLine, int endLine)
    {
        ArgumentNullException.ThrowIfNull(document);
        for (var lineNumber = beginLine; lineNumber <= endLine; lineNumber++)
        {
            IndentLine(document, document.GetLineByNumber(lineNumber));
        }
    }
}
