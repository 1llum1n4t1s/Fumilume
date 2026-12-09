using Fumilume.Services;

namespace Fumilume.Tests;

/// <summary>
/// Markdown のコードの柵が、どこで閉じるかの決まり。ブロック全体の読み方は
/// <see cref="MarkdownDocumentParserTests"/>、プレビューの描画は実ウィンドウの 1 本が見るので、
/// ここでは「柵の中身がコードのまま残り、閉じた後の行が通常の本文へ戻る」ことだけを確かめる。
/// </summary>
public sealed class MarkdownCodeFenceTests
{
    private static MarkdownBlock Code(string text)
        => new(MarkdownBlockKind.Code, text.Replace("\n", Environment.NewLine, StringComparison.Ordinal));

    private static MarkdownBlock Visible() => new(MarkdownBlockKind.Heading, "visible", 1);

    [Theory]
    [InlineData("````\n```\n# hidden\n````\n# visible", "```\n# hidden")]
    [InlineData("```\n# hidden\n````\t \n# visible", "# hidden")]
    public void AFenceIsClosedByAtLeastAsManyBackticksFollowedOnlyByBlanks(string text, string code)
    {
        Assert.Equal([Code(code), Visible()], MarkdownDocumentParser.Parse(text));
    }

    [Theory]
    [InlineData("```\n``` info\n# hidden\n```\n# visible", "``` info\n# hidden")]
    [InlineData("```\n``` \n# hidden\n```\n# visible", "``` \n# hidden")]
    public void ALineWithTrailingTextDoesNotCloseTheFence(string text, string code)
    {
        Assert.Equal([Code(code), Visible()], MarkdownDocumentParser.Parse(text));
    }

    [Fact]
    public void ALongerFenceOfAnotherMarkerStaysInsideTheCode()
    {
        var blocks = MarkdownDocumentParser.Parse("````\n~~~\n# hidden\n`````\n# visible");

        Assert.Equal([Code("~~~\n# hidden"), Visible()], blocks);
    }

    [Fact]
    public void AnUnclosedFenceKeepsTheRestOfTheDocumentAsCode()
    {
        var blocks = MarkdownDocumentParser.Parse("````\n```\n# hidden");

        Assert.Equal([Code("```\n# hidden")], blocks);
    }
}
