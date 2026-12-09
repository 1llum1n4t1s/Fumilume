using System.Diagnostics;
using Avalonia.Media;
using AvaloniaEdit.Document;
using AvaloniaEdit.Highlighting;
using Fumilume.Services;

namespace Fumilume.Tests;

/// <summary>
/// 拡張子から定義を引く面と、定義が付ける役割（色名）・テーマ別の色。
/// ウィンドウを使わずに <see cref="DocumentHighlighter"/> へ文書を直接当てるので、
/// 構文の境界ケースはここで速く確かめ、ウィンドウ側は配線だけを確かめる。
/// 強調表示の定義は Avalonia の Dispatcher に触れるので、ほかのウィンドウ系テストの UI スレッド取得と
/// 競合しないよう、同じコレクションへ入れて直列化する（ウィンドウは開かない）。
/// </summary>
[Collection(HeadlessAppCollection.Name)]
public sealed class SyntaxHighlightingServiceTests(HeadlessAppFixture fixture)
{
    private const string Toml = """"
        # first comment
        "quoted.key".bare = "hash # stays string and escaped \" quote"
        literal = 'literal # value'
        [server."primary"]
        enabled = true
        count = 1_234
        ratio = -1.25e+2
        timestamp = 1979-05-27T07:32:00Z
        localdate = 1979-05-27
        [[products]]
        array = [1, false, "array # value"]
        inline = { name = "inline value", active = false }
        basic = """multiline basic
        # still basic string
        escaped \" quote inside
        end basic"""
        # after basic
        afterbasic = 42
        multiline = '''multiline literal
        # still literal string
        end literal'''
        # after literal
        afterliteral = false
        """";

    private static readonly Probe[] TomlProbes =
    [
        new("# first comment", "Comment"), new("quoted.key", "Property"), new("bare", "Property"),
        new("hash # stays string", "String"), new("quote\"", "String"), new("literal # value", "String"),
        new("server", "Section"), new("true", "Bool"), new("1_234", "Number"),
        new("-1.25e+2", "Number"), new("1979-05-27T07:32:00Z", "Date"), new("1979-05-27", "Date", 1),
        new("products", "Section"), new("array # value", "String"), new("name", "Property"),
        new("inline value", "String"), new("false", "Bool"),
        new("# still basic string", "String"), new(" quote inside", "String"), new("end basic", "String"),
        new("# after basic", "Comment"), new("afterbasic", "Property"), new("42", "Number"),
        new("# still literal string", "String"), new("end literal", "String"),
        new("# after literal", "Comment"), new("afterliteral", "Property"), new("false", "Bool", 2),
    ];

    [Theory]
    [InlineData(@"C:\tmp\Program.cs", "C#")]
    [InlineData(@"C:\tmp\data.json", "Json")]
    [InlineData(@"C:\tmp\page.html", "HTML")]
    [InlineData(@"C:\tmp\style.css", "CSS")]
    [InlineData(@"C:\tmp\script.ps1", "PowerShell")]
    public void KnownExtensionsGetTheirDefinition(string path, string expected)
        => Assert.Equal(expected, SyntaxHighlightingService.Resolve(path, isDark: false)?.Name);

    /// <summary>Markdown は見出しの文字サイズまで変える定義を避ける（プレビューが別にあるため）。</summary>
    [Theory]
    [InlineData(@"C:\tmp\note.md")]
    [InlineData(@"C:\tmp\note.mdown")]
    [InlineData(@"C:\tmp\note.mkd")]
    public void MarkdownUsesTheDefinitionThatOnlyChangesColors(string path)
        => Assert.Equal("MarkDown", SyntaxHighlightingService.Resolve(path, isDark: false)?.Name);

    /// <summary>AvaloniaEdit に定義が無い形式は、文法の近いもので代用する。</summary>
    [Theory]
    [InlineData(@"C:\tmp\MainWindow.axaml", "XML")]
    [InlineData(@"C:\tmp\Fumilume.csproj", "XML")]
    [InlineData(@"C:\tmp\module.ts", "JavaScript")]
    [InlineData(@"C:\tmp\Program.csx", "C#")]
    [InlineData(@"C:\tmp\main.cxx", "C++")]
    [InlineData(@"C:\tmp\main.hh", "C++")]
    [InlineData(@"C:\tmp\main.hxx", "C++")]
    public void UnsupportedFormatsFallBackToASimilarDefinition(string path, string expected)
        => Assert.Equal(expected, SyntaxHighlightingService.Resolve(path, isDark: false)?.Name);

    /// <summary>AvaloniaEdit に同梱されていない設定ファイルは、独自の定義を持つ。</summary>
    [Theory]
    [InlineData(@"C:\tmp\settings.toml", "TOML")]
    [InlineData(@"C:\tmp\settings.yaml", "YAML")]
    [InlineData(@"C:\tmp\settings.yml", "YAML")]
    [InlineData(@"C:\tmp\settings.ini", "INI")]
    [InlineData(@"C:\tmp\settings.jsonc", "JSONC")]
    public void ConfigurationFilesGetTheirOwnDefinition(string path, string expected)
        => Assert.Equal(expected, SyntaxHighlightingService.Resolve(path, isDark: false)?.Name);

    [Theory]
    [InlineData(@"C:\tmp\memo.txt")]
    [InlineData(@"C:\tmp\app.log")]
    [InlineData(@"C:\tmp\Makefile")]
    [InlineData(@"C:\tmp\plain.unlisted-syntax")]
    [InlineData(null)]
    [InlineData("")]
    public void PlainTextIsNotHighlighted(string? path)
        => Assert.Null(SyntaxHighlightingService.Resolve(path, isDark: false));

    [Theory]
    [InlineData(@"C:\tmp\Program.CS", "C#")]
    [InlineData(@"C:\tmp\SETTINGS.TOML", "TOML")]
    public void ExtensionsAreMatchedIgnoringCase(string path, string expected)
        => Assert.Equal(expected, SyntaxHighlightingService.Resolve(path, isDark: false)?.Name);

    [Fact]
    public void CSharpUsesTheOneDarkSemanticColors()
    {
        var definition = SyntaxHighlightingService.Resolve(@"C:\tmp\Program.cs", isDark: true)!;

        Assert.Equal(
            Hex("#5C6370", "#98C379", "#D19A66", "#C678DD", "#61AFEF", "#E5C07B", "#E5C07B"),
            ReadCSharpColors(definition));
    }

    [Fact]
    public void CSharpUsesTheOneLightSemanticColors()
    {
        var definition = SyntaxHighlightingService.Resolve(@"C:\tmp\Program.cs", isDark: false)!;

        Assert.Equal(
            Hex("#A0A1A7", "#50A14F", "#986801", "#A626A4", "#4078F2", "#C18401", "#C18401"),
            ReadCSharpColors(definition));
    }

    /// <summary>定義はプロセスで共有されるので、往復しても色が積み上がらず同じ値へ戻る。</summary>
    [Fact]
    public void CSharpColorsReturnToOneDarkAfterALightRoundTrip()
    {
        SyntaxHighlightingService.Resolve(@"C:\tmp\Program.cs", isDark: true);
        SyntaxHighlightingService.Resolve(@"C:\tmp\Program.cs", isDark: false);
        var definition = SyntaxHighlightingService.Resolve(@"C:\tmp\Program.cs", isDark: true)!;

        Assert.Equal(
            Hex("#5C6370", "#98C379", "#D19A66", "#C678DD", "#61AFEF", "#E5C07B", "#E5C07B"),
            ReadCSharpColors(definition));
    }

    /// <summary>エディタの規則は共有の定義が持つ色オブジェクトを指すので、色は差し替えず同じオブジェクトの中身を書き換える。</summary>
    [Fact]
    public void CSharpColorsAreUpdatedInPlaceOnTheSharedDefinition()
    {
        var comment = HighlightingManager.Instance.GetDefinition("C#")!.GetNamedColor("Comment")!;

        SyntaxHighlightingService.Resolve(@"C:\tmp\Program.cs", isDark: true);
        var dark = ReadColor(comment).ToString();
        SyntaxHighlightingService.Resolve(@"C:\tmp\Program.cs", isDark: false);
        var light = ReadColor(comment).ToString();

        Assert.Equal(Hex("#5C6370", "#A0A1A7"), new[] { dark, light });
    }

    [Fact]
    public void JsonUsesTheOneDarkPalette()
    {
        var json = SyntaxHighlightingService.Resolve(@"C:\tmp\data.json", isDark: true)!;

        Assert.Equal(
            Hex("#98C379", "#D19A66", "#D19A66"),
            ReadColors(json, "String", "Number", "FieldName"));
    }

    [Fact]
    public void XmlUsesTheOneDarkPalette()
    {
        var xml = SyntaxHighlightingService.Resolve(@"C:\tmp\view.axaml", isDark: true)!;

        Assert.Equal(
            Hex("#E06C75", "#D19A66", "#98C379"),
            ReadColors(xml, "XmlTag", "AttributeName", "AttributeValue"));
    }

    [Fact]
    public void MarkdownUsesTheOneDarkPalette()
    {
        var markdown = SyntaxHighlightingService.Resolve(@"C:\tmp\note.md", isDark: true)!;

        Assert.Equal(
            Hex("#E06C75", "#98C379", "#61AFEF"),
            ReadColors(markdown, "Heading", "Code", "Link"));
    }

    [Fact]
    public void MarkdownIndentedCodeAlsoUsesTheOneDarkPalette()
    {
        var markdown = SyntaxHighlightingService.Resolve(@"C:\tmp\SKILL.md", isDark: true)!;
        var importedCSharp = markdown.MainRuleSet.Spans
            .Select(span => span.RuleSet)
            .First(ruleSet => ruleSet is not null)!;

        var keyword = importedCSharp.Rules
            .Select(rule => rule.Color)
            .First(color => color?.Name == "Keywords")!;
        var text = importedCSharp.Spans
            .Select(span => span.SpanColor)
            .First(color => color?.Name == "String")!;
        var comment = importedCSharp.Spans
            .Select(span => span.SpanColor)
            .First(color => color?.Name == "Comment")!;

        Assert.Equal(
            Hex("#C678DD", "#98C379", "#5C6370"),
            new[] { keyword, text, comment }.Select(color => ReadColor(color).ToString()));
    }

    // ===== 構文の境界（役割と色） =====

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TomlTokensKeepTheirRolesAfterBothMultilineStrings(bool isDark)
        => AssertTokens("settings.toml", Toml, isDark, TomlProbes);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TomlNestedArraysAndAQuotedBracketInTheTableNameKeepTheirRoles(bool isDark)
        => AssertTokens(
            "nested.toml",
            "matrix = [\n [1, 2],\n [3, \"nested # string\"],\n]\n[servers.\"east]west\"]\nport = 42\n",
            isDark,
            new("matrix", "Property"), new("1", "Number"), new("2", "Number"), new("3", "Number"),
            new("nested # string", "String"), new("east]west", "Section"), new("port", "Property"),
            new("42", "Number"));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void IniCommentMarkersInsideStringsStayStrings(bool isDark)
        => AssertTokens(
            "config.ini",
            "[server]\nname = \"hash # value\"\nliteral = 'literal # text'\n; real comment\nport = 42\n",
            isDark,
            new("server", "Section"), new("name", "Property"), new("hash # value", "String"),
            new("literal # text", "String"), new("; real comment", "Comment"), new("42", "Number"));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void JsoncCommentMarkersInsideStringsStayStrings(bool isDark)
        => AssertTokens(
            "config.jsonc",
            "{\n  \"name\": \"https://host/#value\", // real comment\n  /* block\n     comment */\n  \"after\": true,\n  \"count\": 42\n}\n",
            isDark,
            new("name", "Property"), new("https://host/#value", "String"), new("// real comment", "Comment"),
            new("block", "Comment"), new("comment */", "Comment"), new("after", "Property"),
            new("true", "Bool"), new("42", "Number"));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void YamlCommentMarkersInsideStringsStayStrings(bool isDark)
        => AssertTokens(
            "config.yaml",
            "name: \"hash # value\"\nliteral: 'literal # text'\n# real comment\nenabled: true\ncount: 42\n",
            isDark,
            new("name", "Property"), new("hash # value", "String"), new("literal # text", "String"),
            new("# real comment", "Comment"), new("true", "Bool"), new("42", "Number"));

    [Fact]
    public void YamlRootBlockScalarEndsAtTheDocumentMarker()
        => AssertTokens(
            "root.yaml",
            "|+\n  # root scalar\n---\nnext: 42\n",
            isDark: false,
            new("# root scalar", "String"), new("next", "Property"), new("42", "Number"));

    [Fact]
    public void YamlMappingBlockScalarEndsAtTheNextKey()
        => AssertTokens(
            "mapping.yaml",
            "body: |\n  # mapping scalar\nnext: 42\n",
            isDark: false,
            new("body", "Property"), new("# mapping scalar", "String"), new("next", "Property"), new("42", "Number"));

    [Fact]
    public void YamlNestedBlockScalarEndsAtItsSiblingKey()
        => AssertTokens(
            "nested-mapping.yaml",
            "outer:\n  body: >-\n    # nested scalar\n  next: 42\n",
            isDark: false,
            new("body", "Property"), new("# nested scalar", "String"), new("next", "Property"), new("42", "Number"));

    [Fact]
    public void YamlSequenceMappingBlockScalarEndsAtItsSiblingKey()
        => AssertTokens(
            "sequence-mapping.yaml",
            "- body: |\n    # sequence mapping scalar\n  next: 42\n- other: true\n",
            isDark: false,
            new("body", "Property"), new("# sequence mapping scalar", "String"), new("next", "Property"),
            new("42", "Number"), new("other", "Property"), new("true", "Bool"));

    [Fact]
    public void YamlSequenceBlockScalarEndsAtTheNextEntry()
        => AssertTokens(
            "sequence.yaml",
            "- |\n  # direct scalar\n- 42\n",
            isDark: false,
            new("# direct scalar", "String"), new("42", "Number"));

    [Fact]
    public void YamlExplicitBlockIndentAndHeaderCommentHaveSeparateColors()
        => AssertTokens(
            "explicit.yaml",
            "body: |2- # header comment\n  # explicit scalar\nnext: 42\n",
            isDark: false,
            new("body", "Property"), new("# header comment", "Comment"), new("# explicit scalar", "String"),
            new("next", "Property"), new("42", "Number"));

    [Theory]
    [InlineData("it's fine")]
    [InlineData("foo\"bar")]
    [InlineData("a 'quote in plain")]
    public void YamlQuotesInsidePlainScalarsDoNotStartMultilineStrings(string plainValue)
    {
        var text = $"message: {plainValue}\nnext: true\n";
        var quoteOffset = text.IndexOfAny(['\'', '"']);

        AssertTokens("plain.yaml", text, isDark: false,
            new("message", "Property"), new("next", "Property"), new("true", "Bool"));
        Assert.DoesNotContain(
            Highlight("plain.yaml", text, isDark: false, line: 1),
            section => section.Color.Name == "String"
                && section.Offset <= quoteOffset
                && section.Offset + section.Length > quoteOffset);
    }

    [Theory]
    [InlineData('\'')]
    [InlineData('"')]
    public void YamlQuotedScalarsKeepTheirCommentMarkerAsAString(char delimiter)
        => AssertTokens(
            "quoted.yaml",
            $"message: {delimiter}quoted # scalar{delimiter}\nnext: true\n",
            isDark: false,
            new("quoted # scalar", "String"), new("next", "Property"), new("true", "Bool"));

    [Fact]
    public void AnEmptyTomlFileHasNothingToHighlight()
        => Assert.Empty(Highlight("empty.toml", string.Empty, isDark: false, line: 1));

    [Theory]
    [InlineData("csx", "class Example {}")]
    [InlineData("cxx", "int count = 42;")]
    [InlineData("hh", "int count = 42;")]
    [InlineData("hxx", "int count = 42;")]
    [InlineData("mdown", "# Heading")]
    [InlineData("mkd", "# Heading")]
    public void AdditionalExtensionsHighlightTheirFirstLine(string extension, string text)
        => Assert.NotEmpty(Highlight($"sample.{extension}", text, isDark: false, line: 1));

    /// <summary>
    /// 閉じない文字列のような途中の入力が 1 行に長く続いても、強調表示が詰まらない。
    /// 実際に開いて描くところまでの時間はウィンドウ側の 1 本が見る。
    /// </summary>
    [Theory]
    [InlineData("toml")]
    [InlineData("yaml")]
    [InlineData("ini")]
    [InlineData("jsonc")]
    public void LongPartialInputDoesNotBlockHighlighting(string extension)
    {
        var watch = Stopwatch.StartNew();

        Highlight($"partial.{extension}", new string('a', 16_384), isDark: false, line: 1);

        watch.Stop();
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5),
            $"{extension} の長行の強調表示が5秒以内に完了しませんでした: {watch.Elapsed.TotalMilliseconds:F0}ms");
    }

    // ===== 補助 =====

    private sealed record Probe(string Text, string Role, int Occurrence = 0);

    private sealed record Token(string Text, string Role, string Color);

    /// <summary><see cref="DocumentHighlighter"/> は Dispatcher の UI スレッドでしか作れないので、固定のスレッドへ送る。</summary>
    private IReadOnlyList<HighlightedSection> Highlight(string path, string text, bool isDark, int line)
    {
        IReadOnlyList<HighlightedSection> sections = [];
        fixture.Run(() =>
        {
            var definition = SyntaxHighlightingService.Resolve(path, isDark)!;
            using var highlighter = new DocumentHighlighter(new TextDocument(text), definition);
            sections = highlighter.HighlightLine(line).Sections.ToArray();
        });
        return sections;
    }

    /// <summary>各プローブの文字列を覆う最後の区間の役割と色を、期待する役割・色と一覧ごと比べる。</summary>
    private void AssertTokens(string path, string text, bool isDark, params Probe[] probes)
        => fixture.Run(() => AssertTokensOnUiThread(path, text, isDark, probes));

    private static void AssertTokensOnUiThread(string path, string text, bool isDark, Probe[] probes)
    {
        var definition = SyntaxHighlightingService.Resolve(path, isDark)!;
        var document = new TextDocument(text);
        using var highlighter = new DocumentHighlighter(document, definition);

        var observed = probes.Select(probe =>
        {
            var offset = text.IndexOf(probe.Text, StringComparison.Ordinal);
            for (var occurrence = 0; occurrence < probe.Occurrence && offset >= 0; occurrence++)
            {
                offset = text.IndexOf(probe.Text, offset + probe.Text.Length, StringComparison.Ordinal);
            }

            Assert.True(offset >= 0, $"検証トークンがありません: {probe.Text}");
            var line = document.GetLineByOffset(offset);
            var section = highlighter.HighlightLine(line.LineNumber).Sections.LastOrDefault(value =>
                value.Offset <= offset && value.Offset + value.Length >= offset + probe.Text.Length);
            return new Token(
                probe.Text,
                section?.Color.Name ?? "(区間なし)",
                section?.Color.Foreground is { } brush ? brush.GetColor(null!)!.Value.ToString() : "(色なし)");
        }).ToArray();

        var expected = probes
            .Select(probe => new Token(probe.Text, probe.Role, Color.Parse(ExpectedColor(probe.Role, isDark)).ToString()))
            .ToArray();
        Assert.Equal(expected, observed);
    }

    private static string ExpectedColor(string role, bool isDark) => role switch
    {
        "Comment" => isDark ? "#5C6370" : "#A0A1A7",
        "String" => isDark ? "#98C379" : "#50A14F",
        "Section" => isDark ? "#E06C75" : "#E45649",
        _ => isDark ? "#D19A66" : "#986801",
    };

    private static string[] ReadCSharpColors(IHighlightingDefinition definition)
        => ReadColors(
            definition, "Comment", "String", "NumberLiteral", "Keywords", "MethodCall", "TypeKeywords", "ValueTypeKeywords");

    private static string[] ReadColors(IHighlightingDefinition definition, params string[] names)
        => names.Select(name => ReadColor(definition.GetNamedColor(name)!).ToString()).ToArray();

    private static string[] Hex(params string[] colors) => colors.Select(color => Color.Parse(color).ToString()).ToArray();

    private static Color ReadColor(HighlightingColor color) => color.Foreground!.GetColor(null!)!.Value;
}
