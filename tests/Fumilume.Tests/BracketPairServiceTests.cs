using AvaloniaEdit;
using AvaloniaEdit.Document;
using AvaloniaEdit.Indentation;
using Fumilume.Services;

namespace Fumilume.Tests;

public sealed class BracketPairServiceTests
{
    [Fact]
    public void TenThousandNestedInterpolationsDoNotExhaustTheStack()
    {
        var text = string.Concat(Enumerable.Repeat("$\"{", 10_000)) + "1"
            + string.Concat(Enumerable.Repeat("}\"", 10_000)) + ";();";

        var analysis = BracketPairService.Analyze(text, BracketLanguage.CSharp);

        Assert.Equal("()", Characters(analysis));
    }

    [Theory]
    [InlineData("$\"abc\n();")]
    [InlineData("$\"abc\r\n();")]
    [InlineData("$\"abc\\\n();")]
    [InlineData("$\"{ $\"abc\n}\"; ();")]
    public void AnUnterminatedInterpolatedStringStopsAtTheEndOfItsLine(string code)
    {
        var analysis = BracketPairService.Analyze(code, BracketLanguage.CSharp);

        Assert.Equal("()", Characters(analysis));
    }

    [Theory]
    [InlineData(@"C:\tmp\Program.cs", "CSharp")]
    [InlineData(@"C:\tmp\data.json", "Json")]
    [InlineData(@"C:\tmp\settings.jsonc", "JsonWithComments")]
    [InlineData(@"C:\tmp\note.txt", "None")]
    public void FileExtensionSelectsTheBracketLanguage(string path, string expected)
        => Assert.Equal(expected, BracketPairService.LanguageFor(path).ToString());

    [Fact]
    public void NestedBracketsGetStableDepthsAndPairs()
    {
        var analysis = BracketPairService.Analyze("{[()]}", BracketLanguage.Json);

        Assert.Equal([0, 1, 2, 2, 1, 0], analysis.Tokens.Select(token => token.Depth));
        Assert.Equal([5, 4, 3, 2, 1, 0], analysis.Tokens.Select(token => token.PairOffset));
    }

    [Fact]
    public void BracketsInsideCSharpStringsCharactersAndCommentsAreIgnored()
    {
        const string text = """
            class C
            {
                var a = "[ignored]";
                var b = @"{ignored}";
                var c = '}';
                // (ignored)
                /* [ignored] */
                void M() { }
            }
            """;

        var analysis = BracketPairService.Analyze(text, BracketLanguage.CSharp);

        Assert.Equal("{(){}}", new string(analysis.Tokens.Select(token => token.Character).ToArray()));
        Assert.All(analysis.Tokens, token => Assert.True(token.PairOffset >= 0));
    }

    [Fact]
    public void JsonStringsDoNotCreateBracketPairs()
    {
        const string text = """{"value":"([{}])","items":[1]}""";

        var analysis = BracketPairService.Analyze(text, BracketLanguage.Json);

        Assert.Equal("{[]}", new string(analysis.Tokens.Select(token => token.Character).ToArray()));
    }

    [Theory]
    [InlineData("$\"ignored { (value) }\"")]
    [InlineData("$\"\"\"ignored { (value) }\"\"\"")]
    [InlineData("$$\"\"\"ignored {{ (value) }}\"\"\"")]
    public void InterpolatedStringContentDoesNotCreateFalseBracketPairs(string literal)
    {
        var analysis = BracketPairService.Analyze($"M({literal});", BracketLanguage.CSharp);

        Assert.Equal("()", new string(analysis.Tokens.Select(token => token.Character).ToArray()));
    }

    [Theory]
    [InlineData("$\"\"")]
    [InlineData("$\"{Get(\"[\")}\"")]
    [InlineData("$@\"{Get(\"[\")}\"")]
    [InlineData("@$\"{Get(\"[\")}\"")]
    [InlineData("$@\"\"\"text\"")]
    [InlineData("@$\"\"\"text\"")]
    [InlineData("$\"{Get(\n\"[\")}\"")]
    [InlineData("$@\"line\n[\"")]
    [InlineData("$\"{d:yyyy'}\"")]
    [InlineData("$\"{d:hh\\\"}\"")]
    [InlineData("$@\"{d:yyyy\"\"}\"")]
    [InlineData("$\"{global::A.B,3:'[}\"")]
    [InlineData("$\"{(a ? b : \"[\")}\"")]
    [InlineData("$\"\"\"{Get(\"\"\" [ \"\"\")}\"\"\"")]
    [InlineData("$$\"\"\"{ {{d:'}} \"\"\"")]
    public void InterpolatedStringEndsBeforeFollowingCode(string literal)
    {
        var analysis = BracketPairService.Analyze($"M({literal}); N();", BracketLanguage.CSharp);

        Assert.Equal("()()", new string(analysis.Tokens.Select(token => token.Character).ToArray()));
        Assert.All(analysis.Tokens, token => Assert.True(token.PairOffset >= 0));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(5)]
    [InlineData(6)]
    public void PairIsFoundOnEitherSideOfTheCaret(int caretOffset)
    {
        var analysis = BracketPairService.Analyze("{test}", BracketLanguage.CSharp);

        Assert.True(analysis.TryGetPairBesideCaret(caretOffset, out var token, out var pair));
        Assert.Equal(5, token.Offset + pair.Offset);
    }

    private static string Characters(BracketAnalysis analysis)
        => new(analysis.Tokens.Select(token => token.Character).ToArray());

    [Theory]
    [InlineData("M(@\"a\"\"[b\"); N();")]
    [InlineData("M(\"\"\"[ \" ( \"\"\"); N();")]
    [InlineData("M(\"\"\"\"[\"\"\"\"); N();")]
    [InlineData("M(\"a\\\"[\"); N();")]
    [InlineData("M('\\''); N();")]
    [InlineData("M(/* ( */); N(); // [")]
    public void CSharpVerbatimRawEscapedAndCommentContentsAreSkipped(string code)
    {
        var analysis = BracketPairService.Analyze(code, BracketLanguage.CSharp);

        Assert.Equal("()()", Characters(analysis));
        Assert.All(analysis.Tokens, token => Assert.True(token.PairOffset >= 0));
    }

    [Theory]
    [InlineData("// [\n{}", "{}")]
    [InlineData("/* ( */ [1]", "[]")]
    [InlineData("{\"a\": \"// [\"}", "{}")]
    public void JsonWithCommentsSkipsCommentsAndStrings(string text, string expected)
        => Assert.Equal(expected, Characters(BracketPairService.Analyze(text, BracketLanguage.JsonWithComments)));

    [Fact]
    public void PlainJsonDoesNotTreatSlashesAsComments()
        => Assert.Equal("[]", Characters(BracketPairService.Analyze("// [\n]", BracketLanguage.Json)));

    [Theory]
    [InlineData("(()", new[] { -1, 2, 1 })]
    [InlineData("())", new[] { 1, 0, -1 })]
    [InlineData("(]", new[] { -1, -1 })]
    [InlineData("]", new[] { -1 })]
    public void UnmatchedAndMismatchedBracketsHaveNoPair(string text, int[] pairs)
    {
        var analysis = BracketPairService.Analyze(text, BracketLanguage.CSharp);

        Assert.Equal(pairs, analysis.Tokens.Select(token => token.PairOffset));
    }

    [Theory]
    [InlineData("{test}", 3)]
    [InlineData("(", 0)]
    [InlineData("(]", 1)]
    [InlineData("", 0)]
    public void NoPairIsReportedAwayFromOrWithoutAMatchingBracket(string text, int caretOffset)
    {
        var analysis = BracketPairService.Analyze(text, BracketLanguage.CSharp);

        Assert.False(analysis.TryGetPairBesideCaret(caretOffset, out _, out _));
    }

    [Fact]
    public void PlainTextProducesNoBracketTokens()
        => Assert.Empty(BracketPairService.Analyze("{text}", BracketLanguage.None).Tokens);

    [Fact]
    public void PlainTextKeepsTheDefaultIndentationStrategy()
    {
        var strategy = EditorIndentationService.Resolve("memo.txt", new TextEditorOptions());

        Assert.IsType<DefaultIndentationStrategy>(strategy);
    }

    [Fact]
    public void JsonIndentationFollowsTheOpenBracketDepth()
    {
        var options = new TextEditorOptions { ConvertTabsToSpaces = true, IndentationSize = 2 };
        var strategy = EditorIndentationService.Resolve("data.json", options);
        var document = new TextDocument("{\n\"items\": [\nvalue");

        strategy.IndentLine(document, document.GetLineByNumber(2));
        strategy.IndentLine(document, document.GetLineByNumber(3));

        Assert.Equal("{\n  \"items\": [\n    value", document.Text);
    }

    [Theory]
    [InlineData("  ", 4)]
    [InlineData("\t", 2)]
    public void JsonIndentationFollowsTheIndentAlreadyUsedInTheDocument(string unit, int configuredSize)
    {
        var options = new TextEditorOptions { ConvertTabsToSpaces = true, IndentationSize = configuredSize };
        var strategy = EditorIndentationService.Resolve("settings.json", options);
        var document = new TextDocument($"{{\n{unit}\"a\": 1,\n");

        strategy.IndentLine(document, document.GetLineByNumber(3));

        Assert.Equal($"{{\n{unit}\"a\": 1,\n{unit}", document.Text);
    }

    [Fact]
    public void JsonIndentationFallsBackToTheConfiguredIndentWithoutExistingIndent()
    {
        var options = new TextEditorOptions { ConvertTabsToSpaces = true, IndentationSize = 4 };
        var strategy = EditorIndentationService.Resolve("settings.json", options);
        var document = new TextDocument("{\n");

        strategy.IndentLine(document, document.GetLineByNumber(2));

        Assert.Equal("{\n    ", document.Text);
    }

    [Fact]
    public void JsonClosingBracketReturnsToItsParentIndent()
    {
        var strategy = new JsonIndentationStrategy("  ");
        var document = new TextDocument("{\n\"items\": [\n]\n}");

        strategy.IndentLine(document, document.GetLineByNumber(2));
        strategy.IndentLine(document, document.GetLineByNumber(3));
        strategy.IndentLine(document, document.GetLineByNumber(4));

        Assert.Equal("{\n  \"items\": [\n  ]\n}", document.Text);
    }
}
