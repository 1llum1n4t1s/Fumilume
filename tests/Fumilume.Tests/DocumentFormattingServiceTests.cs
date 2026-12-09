using Fumilume.Models;
using Fumilume.Services;

namespace Fumilume.Tests;

public sealed class DocumentFormattingServiceTests
{
    [Theory]
    [InlineData("http://example.com/a.png")]
    [InlineData("https://example.com/a.png")]
    [InlineData("//example.com/a.png")]
    public void CssUrlsAreNotLineComments(string url)
    {
        var result = DocumentFormattingService.Format("style.CSS",
            $".image {{\nbackground: url({url}); /* }} */\n}}", "\n",
            DocumentEncoding.Utf8, 2, true);

        Assert.Equal(DocumentFormatOutcome.Success, result.Outcome);
        Assert.Equal($".image {{\n  background: url({url}); /* }} */\n}}", result.Text);
    }

    [Fact]
    public void JsonUsesConfiguredSpacesAndPreservesTheNewLine()
    {
        var result = DocumentFormattingService.Format(
            @"C:\tmp\settings.json",
            "{\"name\":\"Fumilume\",\"items\":[1,2]}\r\n",
            DocumentNewLines.CrLf,
            DocumentEncoding.Utf8,
            indentationSize: 2,
            convertTabsToSpaces: true);

        Assert.Equal(DocumentFormatOutcome.Success, result.Outcome);
        Assert.Equal(
            "{\r\n  \"name\": \"Fumilume\",\r\n  \"items\": [\r\n    1,\r\n    2\r\n  ]\r\n}\r\n",
            result.Text);
    }

    [Fact]
    public void XmlKeepsTheDeclaredDocumentEncoding()
    {
        var result = DocumentFormattingService.Format(
            @"C:\tmp\view.axaml",
            "<?xml version=\"1.0\" encoding=\"utf-16\"?><Root><Child Value=\"1\" /></Root>",
            DocumentNewLines.Lf,
            DocumentEncoding.Utf16LittleEndian,
            indentationSize: 4,
            convertTabsToSpaces: false);

        Assert.Equal(DocumentFormatOutcome.Success, result.Outcome);
        Assert.StartsWith("<?xml version=\"1.0\" encoding=\"utf-16\"?>\n", result.Text);
        Assert.Contains("\n\t<Child Value=\"1\" />\n", result.Text);
    }

    [Fact]
    public void XmlUsesTheSelectedLegacyJapaneseEncodingName()
    {
        var result = DocumentFormattingService.Format(
            @"C:\tmp\view.xml",
            "<?xml version=\"1.0\" encoding=\"shift_jis\"?><Root />",
            DocumentNewLines.Lf,
            DocumentEncoding.ShiftJis,
            indentationSize: 2,
            convertTabsToSpaces: true);

        Assert.Equal(DocumentFormatOutcome.Success, result.Outcome);
        Assert.StartsWith("<?xml version=\"1.0\" encoding=\"shift_jis\"?>\n", result.Text);
    }

    [Fact]
    public void BraceLanguageIgnoresBracesInsideStringsAndComments()
    {
        const string source = "class Sample\n{\nvoid Write(\nstring value)\n{\n// } はコメント\nConsole.WriteLine(\"{value}\");\n}\n}";

        var result = DocumentFormattingService.Format(
            @"C:\tmp\Sample.cs",
            source,
            DocumentNewLines.Lf,
            DocumentEncoding.Utf8,
            indentationSize: 4,
            convertTabsToSpaces: true);

        Assert.Equal(DocumentFormatOutcome.Success, result.Outcome);
        Assert.Equal(
            "class Sample\n{\n    void Write(\n        string value)\n    {\n        // } はコメント\n        Console.WriteLine(\"{value}\");\n    }\n}",
            result.Text);
    }

    private static DocumentFormatResult FormatCSharp(string source)
        => DocumentFormattingService.Format(@"C:\tmp\Sample.cs", source, DocumentNewLines.Lf,
            DocumentEncoding.Utf8, indentationSize: 4, convertTabsToSpaces: true);

    [Theory]
    [InlineData("class A\n{\nvar a = @\"{\n\";\nvar b = 1;\n}", "class A\n{\n    var a = @\"{\n\";\n    var b = 1;\n}")]
    [InlineData("class A\n{\nvar a = '{';\nvar b = 1;\n}", "class A\n{\n    var a = '{';\n    var b = 1;\n}")]
    [InlineData("class A\n{\nvar a = '\\'';\nvar b = \"}\";\n}", "class A\n{\n    var a = '\\'';\n    var b = \"}\";\n}")]
    [InlineData("class A\n{\nvar a = \"\"\"\n{\n\"\"\";\nvar b = 1;\n}", "class A\n{\n    var a = \"\"\"\n{\n\"\"\";\n    var b = 1;\n}")]
    [InlineData("class A\n{\n/* {\n*/\nvar b = 1;\n}", "class A\n{\n    /* {\n    */\n    var b = 1;\n}")]
    public void BracesInsideVerbatimRawCharAndBlockCommentLiteralsDoNotChangeTheIndentDepth(string source, string expected)
    {
        var result = FormatCSharp(source);

        Assert.Equal(DocumentFormatOutcome.Success, result.Outcome);
        Assert.Equal(expected, result.Text);
    }

    [Theory]
    [InlineData("")]
    [InlineData("{\"a\":")]
    [InlineData("not json")]
    public void InvalidJsonDoesNotReturnReplacementText(string source)
    {
        var result = DocumentFormattingService.Format(@"C:\tmp\a.json", source, DocumentNewLines.Lf,
            DocumentEncoding.Utf8, indentationSize: 2, convertTabsToSpaces: true);

        Assert.Equal(DocumentFormatOutcome.Invalid, result.Outcome);
        Assert.Null(result.Text);
    }

    [Fact]
    public void BraceLanguageUsesTabsWhenSpacesAreNotRequested()
    {
        var result = DocumentFormattingService.Format(@"C:\tmp\Sample.cs", "class A\n{\nint b;\n}",
            DocumentNewLines.Lf, DocumentEncoding.Utf8, indentationSize: 4, convertTabsToSpaces: false);

        Assert.Equal("class A\n{\n\tint b;\n}", result.Text);
    }

    [Fact]
    public void InvalidSyntaxDoesNotReturnReplacementText()
    {
        var result = DocumentFormattingService.Format(
            @"C:\tmp\Sample.cs",
            "class Sample\n{",
            DocumentNewLines.Lf,
            DocumentEncoding.Utf8,
            indentationSize: 4,
            convertTabsToSpaces: true);

        Assert.Equal(DocumentFormatOutcome.Invalid, result.Outcome);
        Assert.Null(result.Text);
    }

    [Fact]
    public void IndentationSensitiveFormatsAreNotChanged()
    {
        var result = DocumentFormattingService.Format(
            @"C:\tmp\settings.yml",
            "root:\n  child: value",
            DocumentNewLines.Lf,
            DocumentEncoding.Utf8,
            indentationSize: 4,
            convertTabsToSpaces: true);

        Assert.Equal(DocumentFormatOutcome.Unsupported, result.Outcome);
        Assert.Null(result.Text);
    }
}
