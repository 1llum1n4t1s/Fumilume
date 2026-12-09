using System.Diagnostics;
using Fumilume.Services;

namespace Fumilume.Tests;

// Markdown 解析（プレビュー用ブロック分解）。入力は短い文字列、期待値は MarkdownBlock の全体比較で書く。
// 関数ごとにクラスを分ける。Parse は cccc 32、StripInlineMarkup は 14（どちらも基準超え）。

public sealed class MarkdownParseTests
{
    private static MarkdownBlock Single(string markdown) => Assert.Single(MarkdownDocumentParser.Parse(markdown));

    // コードブロックの行は実行環境の改行でつながる（MarkdownDocumentParser が AppendLine を使うため）。
    private static string Lines(params string[] lines) => string.Join(Environment.NewLine, lines);

    [Fact]
    public void ANullTextHasNoBlocks()
        => Assert.Empty(MarkdownDocumentParser.Parse(null));

    [Fact]
    public void AnEmptyTextHasNoBlocks()
        => Assert.Empty(MarkdownDocumentParser.Parse(string.Empty));

    [Fact]
    public void ABlankOnlyTextHasNoBlocks()
        => Assert.Empty(MarkdownDocumentParser.Parse("  \n\t\n"));

    [Fact]
    public void AHeadingKeepsItsLevelAndStripsMarkup()
        => Assert.Equal(
            new MarkdownBlock(MarkdownBlockKind.Heading, "見出し", 1),
            Single("# **見出し**"));

    [Fact]
    public void ASixthLevelHeadingIsAHeading()
        => Assert.Equal(
            new MarkdownBlock(MarkdownBlockKind.Heading, "six", 6),
            Single("###### six"));

    [Fact]
    public void ASeventhLevelHashRunIsAParagraph()
        => Assert.Equal(
            new MarkdownBlock(MarkdownBlockKind.Paragraph, "####### seven"),
            Single("####### seven"));

    [Fact]
    public void HashesWithoutASpaceAreAParagraph()
        => Assert.Equal(
            new MarkdownBlock(MarkdownBlockKind.Paragraph, "#tag"),
            Single("#tag"));

    [Fact]
    public void AloneHashIsAParagraph()
        => Assert.Equal(
            new MarkdownBlock(MarkdownBlockKind.Paragraph, "#"),
            Single("#"));

    [Fact]
    public void AnIndentedHeadingIsStillAHeading()
        => Assert.Equal(
            new MarkdownBlock(MarkdownBlockKind.Heading, "indented", 2),
            Single("   ## indented"));

    [Fact]
    public void ConsecutiveLinesJoinIntoOneParagraphWithASpace()
        => Assert.Equal(
            new MarkdownBlock(MarkdownBlockKind.Paragraph, "one two"),
            Single("one\n  two  "));

    [Fact]
    public void ABlankLineSplitsParagraphs()
        => Assert.Equal(
            [
                new MarkdownBlock(MarkdownBlockKind.Paragraph, "one"),
                new MarkdownBlock(MarkdownBlockKind.Paragraph, "two"),
            ],
            MarkdownDocumentParser.Parse("one\n\ntwo"));

    [Fact]
    public void AHeadingEndsTheParagraphBeforeIt()
        => Assert.Equal(
            [
                new MarkdownBlock(MarkdownBlockKind.Paragraph, "text"),
                new MarkdownBlock(MarkdownBlockKind.Heading, "title", 1),
            ],
            MarkdownDocumentParser.Parse("text\n# title"));

    [Theory]
    [InlineData("- item")]
    [InlineData("* item")]
    [InlineData("+ item")]
    public void EveryBulletMarkerMakesABullet(string markdown)
        => Assert.Equal(new MarkdownBlock(MarkdownBlockKind.Bullet, "item"), Single(markdown));

    [Fact]
    public void ABulletMarkerWithoutASpaceIsAParagraph()
        => Assert.Equal(
            new MarkdownBlock(MarkdownBlockKind.Paragraph, "-item"),
            Single("-item"));

    [Fact]
    public void ANumberedItemKeepsItsNumber()
        => Assert.Equal(
            new MarkdownBlock(MarkdownBlockKind.Numbered, "七番目", Number: 7),
            Single("7. 七番目"));

    [Fact]
    public void AMultiDigitNumberIsKept()
        => Assert.Equal(
            new MarkdownBlock(MarkdownBlockKind.Numbered, "twelve", Number: 12),
            Single("12. twelve"));

    [Fact]
    public void ANumberWithoutASpaceAfterTheDotIsAParagraph()
        => Assert.Equal(
            new MarkdownBlock(MarkdownBlockKind.Paragraph, "1.x"),
            Single("1.x"));

    [Fact]
    public void ANumberWithoutTextAfterTheDotIsAParagraph()
        => Assert.Equal(
            new MarkdownBlock(MarkdownBlockKind.Paragraph, "3."),
            Single("3."));

    [Fact]
    public void AQuoteStripsTheMarkerAndMarkup()
        => Assert.Equal(
            new MarkdownBlock(MarkdownBlockKind.Quote, "引用"),
            Single("> *引用*"));

    [Fact]
    public void AQuoteMarkerWithoutASpaceIsAParagraph()
        => Assert.Equal(
            new MarkdownBlock(MarkdownBlockKind.Paragraph, ">no"),
            Single(">no"));

    [Theory]
    [InlineData("---")]
    [InlineData("-----")]
    [InlineData("***")]
    [InlineData("- - -")]
    [InlineData("* * *")]
    public void ThreeOrMoreDashesOrStarsMakeARule(string markdown)
        => Assert.Equal(new MarkdownBlock(MarkdownBlockKind.Rule, string.Empty), Single(markdown));

    [Fact]
    public void TwoDashesAreNotARule()
        => Assert.Equal(
            new MarkdownBlock(MarkdownBlockKind.Paragraph, "--"),
            Single("--"));

    [Fact]
    public void MixedDashesAndStarsAreNotARule()
        => Assert.Equal(
            new MarkdownBlock(MarkdownBlockKind.Paragraph, "--"), // 段落になり、星は書式として落ちる
            Single("-*-"));

    [Fact]
    public void AFencedBlockKeepsItsLinesVerbatim()
        => Assert.Equal(
            new MarkdownBlock(MarkdownBlockKind.Code, Lines("var value = **1**;", "", "# not a heading")),
            Single("```cs\nvar value = **1**;\n\n# not a heading\n```"));

    [Fact]
    public void AFenceEndsTheParagraphBeforeIt()
        => Assert.Equal(
            [
                new MarkdownBlock(MarkdownBlockKind.Paragraph, "text"),
                new MarkdownBlock(MarkdownBlockKind.Code, "code"),
            ],
            MarkdownDocumentParser.Parse("text\n```\ncode\n```"));

    [Fact]
    public void AnUnclosedFenceKeepsTheCodeReadSoFar()
        => Assert.Equal(
            new MarkdownBlock(MarkdownBlockKind.Code, Lines("open", "lines")),
            Single("```\nopen\nlines"));

    [Fact]
    public void AnUnclosedFenceWithoutCodeHasNoBlock()
        => Assert.Empty(MarkdownDocumentParser.Parse("```"));

    [Fact]
    public void AShorterFenceInsideDoesNotCloseTheBlock()
        => Assert.Equal(
            new MarkdownBlock(MarkdownBlockKind.Code, Lines("a", "```", "b")),
            Single("````\na\n```\nb\n````"));

    [Fact]
    public void AFenceWithTrailingTextInsideDoesNotCloseTheBlock()
        => Assert.Equal(
            new MarkdownBlock(MarkdownBlockKind.Code, Lines("a", "```cs", "b")),
            Single("```\na\n```cs\nb\n```"));

    [Fact]
    public void ALongerClosingFenceClosesTheBlock()
        => Assert.Equal(
            new MarkdownBlock(MarkdownBlockKind.Code, "a"),
            Single("```\na\n````"));

    [Fact]
    public void AClosingFenceMayHaveTrailingBlanks()
        => Assert.Equal(
            new MarkdownBlock(MarkdownBlockKind.Code, "a"),
            Single("```\na\n```  "));

    [Fact]
    public void ABareCarriageReturnSeparatesBlocks()
        => Assert.Equal(
            [
                new MarkdownBlock(MarkdownBlockKind.Heading, "見出し", 1),
                new MarkdownBlock(MarkdownBlockKind.Paragraph, "本文"),
            ],
            MarkdownDocumentParser.Parse("# 見出し\r\r本文"));

    [Fact]
    public void ALinkImageAndBoldKeepTheirLabelsInAParagraph()
        => Assert.Equal(
            new MarkdownBlock(MarkdownBlockKind.Paragraph, "link 画像: alt bold"),
            Single("[link](https://example.test) ![alt](image) **bold**"));

    [Fact]
    public void MalformedLinkHeavyInputKeepsEveryCharacterInTwoBlocks()
    {
        // 解析が入力長の二乗にならないこと（同じ末尾を繰り返し探索しない）を、ブロックの形と所要時間で確かめる。
        var openBrackets = new string('[', 600_000);
        var missingUrls = string.Concat(Enumerable.Repeat("[x](", 150_000));
        var stopwatch = Stopwatch.StartNew();

        var blocks = MarkdownDocumentParser.Parse(openBrackets + "\n\n" + missingUrls);

        stopwatch.Stop();
        Assert.Equal(
            [
                new MarkdownBlock(MarkdownBlockKind.Paragraph, openBrackets),
                new MarkdownBlock(MarkdownBlockKind.Paragraph, missingUrls),
            ],
            blocks);
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(2), $"解析に {stopwatch.Elapsed} かかりました。");
    }

    [Fact]
    public void CommonBlocksAreParsedInOrder()
    {
        var blocks = MarkdownDocumentParser.Parse(
            """
            # 見出し

            本文 **太字** と [リンク](https://example.com)

            - 項目
            7. 七番目
            > 引用
            ```cs
            var value = 1;
            ```
            ---
            """);

        Assert.Equal(
            [
                new MarkdownBlock(MarkdownBlockKind.Heading, "見出し", 1),
                new MarkdownBlock(MarkdownBlockKind.Paragraph, "本文 太字 と リンク"),
                new MarkdownBlock(MarkdownBlockKind.Bullet, "項目"),
                new MarkdownBlock(MarkdownBlockKind.Numbered, "七番目", Number: 7),
                new MarkdownBlock(MarkdownBlockKind.Quote, "引用"),
                new MarkdownBlock(MarkdownBlockKind.Code, "var value = 1;"),
                new MarkdownBlock(MarkdownBlockKind.Rule, string.Empty),
            ],
            blocks);
    }
}

public sealed class MarkdownParseTableTests
{
    private static MarkdownTable SingleTable(string markdown)
    {
        var block = Assert.Single(MarkdownDocumentParser.Parse(markdown));
        Assert.Equal(MarkdownBlockKind.Table, block.Kind);
        return Assert.IsType<MarkdownTable>(block.Table);
    }

    [Fact]
    public void TheHeaderAndTheRowsAfterTheDelimiterRowAreTheTableRows()
        => Assert.Equal(
            [["名前", "数"], ["りんご", "3"]],
            SingleTable("| 名前 | 数 |\n|---|---|\n| りんご | 3 |").Rows);

    [Fact]
    public void DelimiterCellsWithoutColonsAlignLeft()
        => Assert.Equal(
            [MarkdownColumnAlignment.Left, MarkdownColumnAlignment.Left],
            SingleTable("| 名前 | 数 |\n|---|---|").Alignments);

    [Fact]
    public void ColonsInTheDelimiterRowSetTheAlignments()
        => Assert.Equal(
            [MarkdownColumnAlignment.Left, MarkdownColumnAlignment.Right, MarkdownColumnAlignment.Center],
            SingleTable("| a | b | c |\n|:--|--:|:-:|").Alignments);

    [Fact]
    public void AnEscapedPipeStaysInsideItsCell()
        => Assert.Equal(
            ["a|b", "c"],
            SingleTable("| x | y |\n|--|--|\n| a\\|b | c |").Rows[1]);

    [Fact]
    public void APipeInsideACodeSpanDoesNotSplitTheCell()
        => Assert.Equal(
            ["a|b", "c"],
            SingleTable("| x | y |\n|--|--|\n| `a|b` | c |").Rows[1]);

    [Fact]
    public void InlineMarkupInCellsIsStripped()
        => Assert.Equal(
            ["りんご", "label"],
            SingleTable("| x | y |\n|--|--|\n| **りんご** | [label](url) |").Rows[1]);

    [Fact]
    public void AShortRowIsPaddedWithEmptyCells()
        => Assert.Equal(
            ["みかん", "5", ""],
            SingleTable("| a | b | c |\n|--|--|--|\n| みかん | 5 |").Rows[1]);

    [Fact]
    public void ALongRowIsCutToTheColumnCount()
        => Assert.Equal(
            ["1", "2"],
            SingleTable("| a | b |\n|--|--|\n| 1 | 2 | 3 |").Rows[1]);

    [Fact]
    public void OuterPipesAreOptional()
        => Assert.Equal(
            [["a", "b"], ["1", "2"]],
            SingleTable("a | b\n--|--\n1 | 2").Rows);

    [Fact]
    public void AHeaderWithOnlyADelimiterRowIsATableWithOneRow()
        => Assert.Equal(
            [["a", "b"]],
            SingleTable("| a | b |\n|--|--|").Rows);

    [Fact]
    public void ABlankLineEndsTheTable()
        => Assert.Equal(
            [MarkdownBlockKind.Table, MarkdownBlockKind.Paragraph],
            MarkdownDocumentParser.Parse("| a |\n|--|\n| 1 |\n\nafter").Select(block => block.Kind));

    [Fact]
    public void ALineWithoutAPipeEndsTheTable()
        => Assert.Equal(
            [MarkdownBlockKind.Table, MarkdownBlockKind.Paragraph],
            MarkdownDocumentParser.Parse("| a |\n|--|\n| 1 |\nafter").Select(block => block.Kind));

    [Fact]
    public void ATableEndsTheParagraphBeforeIt()
        => Assert.Equal(
            [MarkdownBlockKind.Paragraph, MarkdownBlockKind.Table],
            MarkdownDocumentParser.Parse("前置き\n| a |\n|--|").Select(block => block.Kind));

    [Fact]
    public void PipeLinesWithoutADelimiterRowStayAParagraph()
        => Assert.Equal(
            new MarkdownBlock(MarkdownBlockKind.Paragraph, "a | b c | d"),
            Assert.Single(MarkdownDocumentParser.Parse("a | b\nc | d")));

    [Fact]
    public void ADelimiterRowWithADifferentColumnCountIsNotATable()
        => Assert.Equal(
            MarkdownBlockKind.Paragraph,
            Assert.Single(MarkdownDocumentParser.Parse("| a | b |\n|--|")).Kind);

    [Fact]
    public void ADelimiterCellWithoutDashesIsNotATable()
        => Assert.Equal(
            MarkdownBlockKind.Paragraph,
            Assert.Single(MarkdownDocumentParser.Parse("| a |\n| x |")).Kind);

    [Fact]
    public void ATableIsCutAtTheRowLimit()
    {
        var rows = Enumerable.Range(0, 5_100).Select(row => $"| {row} |");
        var markdown = "| head |\n|--|\n" + string.Join('\n', rows);

        var table = MarkdownDocumentParser.Parse(markdown)[0].Table!;

        Assert.Equal(5_000, table.Rows.Count);
    }
}

public sealed class StripInlineMarkupTests
{
    [Fact]
    public void BoldMarkersAreRemoved()
        => Assert.Equal("bold", MarkdownDocumentParser.StripInlineMarkup("**bold**"));

    [Fact]
    public void CodeSpanMarkersAreRemoved()
        => Assert.Equal("code", MarkdownDocumentParser.StripInlineMarkup("`code`"));

    [Fact]
    public void ALinkKeepsOnlyItsLabel()
        => Assert.Equal("label", MarkdownDocumentParser.StripInlineMarkup("[label](https://example.test)"));

    [Fact]
    public void AnImageBecomesItsAltTextWithAPrefix()
        => Assert.Equal("画像: alt", MarkdownDocumentParser.StripInlineMarkup("![alt](image.png)"));

    [Fact]
    public void ALinkWithoutAUrlStaysAsText()
        => Assert.Equal("[label]", MarkdownDocumentParser.StripInlineMarkup("[label]"));

    [Fact]
    public void ALinkWithAnUnclosedUrlStaysAsText()
        => Assert.Equal("[label](url", MarkdownDocumentParser.StripInlineMarkup("[label](url"));

    [Fact]
    public void AnUnclosedLabelStaysAsText()
        => Assert.Equal("[label", MarkdownDocumentParser.StripInlineMarkup("[label"));

    [Fact]
    public void AnImageWithoutAUrlStaysAsText()
        => Assert.Equal("![alt]", MarkdownDocumentParser.StripInlineMarkup("![alt]"));

    [Fact]
    public void ABangWithoutABracketStaysAsText()
        => Assert.Equal("wow!", MarkdownDocumentParser.StripInlineMarkup("wow!"));

    [Fact]
    public void TextAfterALinkIsKept()
        => Assert.Equal("see label now", MarkdownDocumentParser.StripInlineMarkup("see [label](u) now"));

    [Fact]
    public void ATwoLinkLineKeepsBothLabels()
        => Assert.Equal("a b", MarkdownDocumentParser.StripInlineMarkup("[a](u) [b](v)"));

    [Fact]
    public void AnUnderscoreInsideAWordStays()
        => Assert.Equal("snake_case", MarkdownDocumentParser.StripInlineMarkup("snake_case"));

    [Fact]
    public void AnUnderscoreAtTheStartIsRemoved()
        => Assert.Equal("emphasis", MarkdownDocumentParser.StripInlineMarkup("_emphasis"));

    [Fact]
    public void AnUnderscoreAtTheEndIsRemoved()
        => Assert.Equal("emphasis", MarkdownDocumentParser.StripInlineMarkup("emphasis_"));

    [Fact]
    public void AnUnderscoreAfterASpaceIsRemoved()
        => Assert.Equal("an emphasis", MarkdownDocumentParser.StripInlineMarkup("an _emphasis"));

    [Fact]
    public void AnEmptyTextStaysEmpty()
        => Assert.Equal(string.Empty, MarkdownDocumentParser.StripInlineMarkup(string.Empty));
}

public sealed class MarkdownPreviewToggleTests
{
    [Fact]
    public void AnUnsavedDocumentWithoutAnExtensionDoesNotTogglePreview()
    {
        var document = new Fumilume.ViewModels.DocumentViewModel("無題", _ => Task.CompletedTask);

        document.TogglePreview();

        Assert.False(document.IsMarkdownPreview);
    }

    [Fact]
    public void ADocumentSavedAsMdTogglesPreviewAndHidesTheEditor()
    {
        var document = new Fumilume.ViewModels.DocumentViewModel("無題", _ => Task.CompletedTask);
        document.MarkSaved(@"C:\tmp\readme.md");

        document.TogglePreview();

        Assert.True(document.IsMarkdown);
        Assert.True(document.IsMarkdownPreview);
        Assert.False(document.IsEditorVisible);
    }
}
