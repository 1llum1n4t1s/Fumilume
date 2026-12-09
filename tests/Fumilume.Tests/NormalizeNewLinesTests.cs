using Fumilume.Services;

namespace Fumilume.Tests;

/// <summary>DocumentFileService.NormalizeNewLines。保存時に本文の改行を文書の改行へそろえる純粋関数。</summary>
public sealed class NormalizeNewLinesTests
{
    [Theory]
    [InlineData("", "\n", "")]
    [InlineData("no break", "\n", "no break")]
    [InlineData("a\nb", "\n", "a\nb")]
    [InlineData("a\r\nb", "\n", "a\nb")]
    [InlineData("a\rb", "\n", "a\nb")]
    [InlineData("a\r\n\r\nb\rc\nd", "\n", "a\n\nb\nc\nd")]
    [InlineData("a\r", "\n", "a\n")]
    public void ALineFeedDocumentUsesOnlyLineFeeds(string text, string newLine, string expected)
        => Assert.Equal(expected, DocumentFileService.NormalizeNewLines(text, newLine));

    [Theory]
    [InlineData("", "\r", "")]
    [InlineData("a\rb", "\r", "a\rb")]
    [InlineData("a\r\nb", "\r", "a\rb")]
    [InlineData("a\nb", "\r", "a\rb")]
    [InlineData("a\r\n\r\nb\rc\nd", "\r", "a\r\rb\rc\rd")]
    public void ACarriageReturnDocumentUsesOnlyCarriageReturns(string text, string newLine, string expected)
        => Assert.Equal(expected, DocumentFileService.NormalizeNewLines(text, newLine));

    [Theory]
    [InlineData("", "\r\n", "")]
    [InlineData("no break", "\r\n", "no break")]
    [InlineData("a\r\nb", "\r\n", "a\r\nb")]
    [InlineData("a\nb", "\r\n", "a\r\nb")]
    [InlineData("a\rb", "\r\n", "a\r\nb")]
    [InlineData("a\r", "\r\n", "a\r\n")]
    [InlineData("a\r\rb", "\r\n", "a\r\n\r\nb")]
    [InlineData("a\r\n\r\nb\rc\nd", "\r\n", "a\r\n\r\nb\r\nc\r\nd")]
    public void ACrLfDocumentUsesOnlyCrLfPairs(string text, string newLine, string expected)
        => Assert.Equal(expected, DocumentFileService.NormalizeNewLines(text, newLine));

    [Fact]
    public void ANormalizedTextIsReturnedAsTheSameInstance()
    {
        var text = "a\r\nb\r\nc";

        Assert.Same(text, DocumentFileService.NormalizeNewLines(text, "\r\n"));
    }

    [Theory]
    [InlineData("a\nb", "|", "a|b")]
    [InlineData("a\r\nb\rc", "\n\n", "a\n\nb\n\nc")]
    [InlineData("a\r\nb\rc", "<br>", "a<br>b<br>c")]
    [InlineData("a\r\nb", "", "ab")]
    public void ADocumentWithAnotherSeparatorReplacesEveryBreakWithIt(string text, string newLine, string expected)
        => Assert.Equal(expected, DocumentFileService.NormalizeNewLines(text, newLine));
}
