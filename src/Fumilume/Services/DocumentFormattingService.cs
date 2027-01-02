using System.Text;
using Fumilume.Models;

namespace Fumilume.Services;

public enum DocumentFormatOutcome
{
    Success,
    Unsupported,
    Invalid,
}

public sealed record DocumentFormatResult(
    DocumentFormatOutcome Outcome,
    string? Text = null,
    string? Message = null);

internal enum LayoutOutcome
{
    Formatted,
    Invalid,
    TooLarge,
}

internal static class LayoutLimit
{
    public const int MaximumLength = 64 * 1024 * 1024;

    public static bool TryAppendIndent(StringBuilder builder, string indent, int level)
    {
        if (builder.Length + ((long)indent.Length * level) > MaximumLength)
        {
            return false;
        }

        for (var count = 0; count < level; count++)
        {
            builder.Append(indent);
        }

        return true;
    }
}

public static class DocumentFormattingService
{
    private static readonly HashSet<string> JsonExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".json",
    };

    private static readonly HashSet<string> XmlExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".xml", ".axaml", ".xaml", ".config", ".csproj", ".props", ".targets", ".slnx", ".svg",
    };

    private static readonly HashSet<string> BraceLanguageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".cs", ".js", ".mjs", ".cjs", ".ts", ".css",
    };

    public static DocumentFormatResult Format(
        string? filePath,
        string text,
        string newLine,
        int indentationSize,
        bool convertTabsToSpaces)
    {
        if (filePath is null)
        {
            return new(
                DocumentFormatOutcome.Unsupported,
                Message: "保存してファイル形式を確定してから書式整形してください");
        }

        var extension = Path.GetExtension(filePath);
        newLine = DocumentNewLines.IsSupported(newLine) ? newLine : Environment.NewLine;
        indentationSize = Math.Clamp(indentationSize, 1, 16);
        var indent = convertTabsToSpaces ? new string(' ', indentationSize) : "\t";

        if (JsonExtensions.Contains(extension))
        {
            var outcome = JsonLayoutFormatter.Format(text, newLine, indent, out var json);
            return ToResult(
                outcome,
                outcome == LayoutOutcome.Formatted ? PreserveFinalNewLine(json, text, newLine) : json,
                "JSONの構文を解釈できないため書式整形できませんでした");
        }

        if (XmlExtensions.Contains(extension))
        {
            var outcome = XmlLayoutFormatter.Format(text, extension, newLine, indent, out var xml);
            return ToResult(
                outcome,
                outcome == LayoutOutcome.Formatted ? PreserveFinalNewLine(xml, text, newLine) : xml,
                "XMLの構文を解釈できないため書式整形できませんでした");
        }

        if (BraceLanguageExtensions.Contains(extension))
        {
            var language = extension.ToUpperInvariant() switch
            {
                ".CS" => BraceLanguage.CSharp,
                ".CSS" => BraceLanguage.Css,
                ".TS" => BraceLanguage.TypeScript,
                _ => BraceLanguage.JavaScript,
            };
            return ToResult(
                BraceLayoutFormatter.Format(text, newLine, indent, language, out var formatted),
                formatted,
                "括弧、文字列、コメント、タグの対応を読み取れないため書式整形できませんでした");
        }

        return new(
            DocumentFormatOutcome.Unsupported,
            Message: $"{extension} ファイルの書式整形には対応していません");
    }

    private static DocumentFormatResult ToResult(LayoutOutcome outcome, string formatted, string invalidMessage)
        => outcome switch
        {
            LayoutOutcome.Formatted => new(DocumentFormatOutcome.Success, formatted),
            LayoutOutcome.TooLarge => new(
                DocumentFormatOutcome.Invalid,
                Message: "整形後の文書が大きすぎるため書式整形できませんでした"),
            _ => new(DocumentFormatOutcome.Invalid, Message: invalidMessage),
        };

    private static string PreserveFinalNewLine(string formatted, string original, string newLine)
    {
        var normalized = DocumentFileService.NormalizeNewLines(formatted, newLine).TrimEnd('\r', '\n');
        return EndsWithNewLine(original) ? normalized + newLine : normalized;
    }

    private static bool EndsWithNewLine(string text)
        => text.EndsWith('\r') || text.EndsWith('\n');
}
