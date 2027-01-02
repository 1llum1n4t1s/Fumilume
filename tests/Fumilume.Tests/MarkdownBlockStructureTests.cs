using Fumilume.Services;

namespace Fumilume.Tests;

public sealed class MarkdownBlockStructureTests
{
    private static string Shape(string markdown)
        => string.Join(" / ", MarkdownDocumentParser.Parse(markdown)
            .Select(block => $"{block.Kind}:{block.Text.ReplaceLineEndings("\n")}"));

    [Theory]
    [InlineData("1. run\n\n   ```bash\ngit status\n   ```\n\n2. check\n\n## tail",
        "Numbered:run / Code:git status / Numbered:check / Heading:tail")]
    [InlineData("- ```\n**a**\n```\nb", "Bullet: / Code:**a** / Paragraph:b")]
    [InlineData("> - x\n>   ```\n> y\n>   ```\n> z", "Quote:•  x\ny\nz")]
    [InlineData("- x\n  ```\n  a\n**y**", "Bullet:x / Code:a / Paragraph:y")]
    [InlineData("- ~~~\na\n~~~\nb", "Bullet: / Code:a / Paragraph:b")]
    public void AFenceEndsAtItsClosingLineAndOtherwiseWithItsContainer(string markdown, string shape)
        => Assert.Equal(shape, Shape(markdown));

    [Theory]
    [InlineData("    # a", "Paragraph:# a")]
    [InlineData("- x\n\n      # a", "Bullet:x / Paragraph:# a")]
    [InlineData("- x\n\n     ### a", "Bullet:x / Heading:a")]
    [InlineData("t\n    # a", "Paragraph:t # a")]
    [InlineData("#\u3000a", "Paragraph:#\u3000a")]
    public void AHashIndentedByFourFromItsContainerIsText(string markdown, string shape)
        => Assert.Equal(shape, Shape(markdown));

    [Theory]
    [InlineData("[a](<b c>)", "a")]
    [InlineData("![a](<b c.png>)", "画像: a")]
    [InlineData("[![a](<b c>)](<d e> \"t\")", "画像: a")]
    [InlineData("[a](u \"t\" )", "a")]
    [InlineData("[a](u \"x)\")", "a")]
    [InlineData("[a](u 'x)')", "a")]
    [InlineData("[a](u (t))", "a")]
    [InlineData("[a]( <b c> )", "a")]
    [InlineData("[a](b(c)d)", "a")]
    [InlineData("[a](b c)", "[a](b c)")]
    [InlineData("[a](<b c)", "[a](<b c)")]
    [InlineData("<https://e.com/_next_/a>", "<https://e.com/_next_/a>")]
    [InlineData("<https://e.com/**a**> **b**", "<https://e.com/**a**> b")]
    [InlineData("<a_b_@e.com>", "<a_b_@e.com>")]
    public void LinkTargetsAndAutolinksAreReadBeforeEmphasis(string markdown, string text)
        => Assert.Equal(text, MarkdownDocumentParser.StripInlineMarkup(markdown));

    [Theory]
    [InlineData("1. ```bash\n   x\n   ```\n## a\n\n## b")]
    [InlineData("1. ```bash\nx\n   ```\n## a\n\n## b")]
    [InlineData("- ## a\n- b")]
    [InlineData("- x\n\n    ### a")]
    [InlineData("- x\n\n        # a\n\n# b")]
    [InlineData("        # a\n# b")]
    [InlineData("#\u3000a\n# b")]
    [InlineData("- ```\n# a\n# b")]
    public void TheOutlineListsTheHeadingsOfThePreview(string markdown)
        => Assert.Equal(
            MarkdownDocumentParser.Parse(markdown)
                .Where(block => block.Kind == MarkdownBlockKind.Heading)
                .Select(block => (block.Level, block.Text)),
            OutlineService.Parse("a.md", markdown).Select(item => (item.Level, item.Title)));

    [Theory]
    [InlineData("---\ntitle: x\ndescription: |\n  例:\n  ```\n  a\n...\n# Real\n## B", "8:1:Real / 9:2:B")]
    [InlineData("---\ntitle: a\nmemo: |\n---\nTitle | Sub\n===\n# B", "5:1:Title | Sub / 7:1:B")]
    [InlineData("---\n{}\n---\n# Body", "4:1:Body")]
    [InlineData("---\n\n# 手順\n\n注意: x\n\n```yaml\n---\na: 1\n```\n\n## 次", "3:1:手順 / 12:2:次")]
    [InlineData("---\ntitle: 下書き\n\n本文\n\n```py\n...\n```\n## 次", "9:2:次")]
    [InlineData("---\nnote: x\n\n1. a\n\n   ```yaml\n   ---\n   b: 1\n   ```\n\n## 次", "11:2:次")]
    [InlineData("---\ntags:\n- a\n- b\ntext: >\n  x\n\n  y\n---\n# Body", "10:1:Body")]
    [InlineData("---\n\n# Title\n\n```yaml\n---\nfoo: 1\n```\n## Real", "3:1:Title / 9:2:Real")]
    [InlineData("1. step\n\n| a | b |\n|---|---|\n| 1 | 2 |\n\n    # shell comment", "")]
    [InlineData("1. step\n\n| a | b |\n|---|---|\n\n   ```\n   x\ny\n# H", "")]
    public void FrontMatterAndTablesDoNotCarryTheirStateIntoTheOutline(string markdown, string headings)
        => Assert.Equal(
            headings,
            string.Join(" / ", OutlineService.Parse("a.md", markdown)
                .Select(item => $"{item.LineNumber}:{item.Level}:{item.Title}")));

    [Theory]
    [InlineData("---\ntitle: x\nmemo: |\n  ```\n---\n# Real",
        "Rule: / Paragraph:title: x memo: | / Code:--- / Heading:Real")]
    [InlineData("---\n\n```\n---\n```", "Rule: / Code:---")]
    [InlineData("1. step\n\n| a |\n|---|\n\n   ```\n   x\ny\n# H", "Numbered:step / Table: / Code:x\ny\n# H")]
    [InlineData("> - a\n>   ```\n>   code\n> b\n> ## c", "Quote:•  a\ncode\nb\nc")]
    [InlineData("> - a\n>\n>   ```\n>   code\n> b", "Quote:•  a\n\ncode\nb")]
    [InlineData("> - a\n>   ```\n>   code\n> b\n>   ```\n> ## c", "Quote:•  a\ncode\nb\nc")]
    public void ListColumnsAndFrontMatterBoundTheirBlocks(string markdown, string shape)
        => Assert.Equal(shape, Shape(markdown));

    [Fact]
    public void ManyUnclosedFencesAndLinkTargetsAreReadInLinearTime()
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        MarkdownDocumentParser.Parse(string.Concat(Enumerable.Repeat("- ```a\n", 40000)));
        MarkdownDocumentParser.Parse(string.Concat(Enumerable.Repeat("> ```a\n", 40000)));
        MarkdownDocumentParser.StripInlineMarkup(string.Concat(Enumerable.Repeat("[a](<", 40000)));
        MarkdownDocumentParser.StripInlineMarkup(string.Concat(Enumerable.Repeat("[a](u \"", 40000)));
        MarkdownDocumentParser.StripInlineMarkup(string.Concat(Enumerable.Repeat("[a](u (", 40000)));
        MarkdownDocumentParser.StripInlineMarkup(string.Concat(Enumerable.Repeat("<a:", 40000)));
        MarkdownDocumentParser.Parse(new string('\\', 160000));
        MarkdownDocumentParser.Parse("[a](" + new string('\\', 160000));

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), watch.Elapsed.ToString());
    }
}
