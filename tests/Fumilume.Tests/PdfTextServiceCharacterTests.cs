using Avalonia;
using Fumilume.Models;
using Fumilume.Services;

namespace Fumilume.Tests;

/// <summary>
/// PdfTextService が実 PDF から文字を取り出す経路（回転・CropBox・読み順・日本語・範囲外）を確認する。
/// 6 ページの fixture は PdfTextSelectionE2ETests と同じ。1〜4 ページ目が 0/90/180/270 度回転、
/// 5 ページ目が CropBox 付き、6 ページ目が画像だけ。描画を伴わないので Headless の起動は要らない。
/// </summary>
public sealed class PdfTextServiceCharacterTests : IDisposable
{
    private const string PageText = "Alpha beta\nGamma delta\n日本語";
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"Fumilume-chars-{Guid.NewGuid():N}");
    private readonly PdfTextService _service;

    public PdfTextServiceCharacterTests()
    {
        Directory.CreateDirectory(_directory);
        var path = Path.Combine(_directory, "text.pdf");
        File.WriteAllBytes(path, PdfTextSelectionE2ETests.CreateFixturePdf());
        _service = new PdfTextService(path);
    }

    public void Dispose()
    {
        _service.Dispose();
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, true);
        }
    }

    private static string TextOf(PdfTextPage page)
        => string.Concat(page.Characters.Select(character => character.SeparatorBefore + character.Text));

    private Task<PdfTextPage> ReadAsync(int pageIndex) => _service.ReadPageAsync(pageIndex, TestContext.Current.CancellationToken);

    [Theory]
    [InlineData(0, "rotation 0")]
    [InlineData(1, "rotation 90")]
    [InlineData(2, "rotation 180")]
    [InlineData(3, "rotation 270")]
    [InlineData(4, "CropBox")]
    public async Task EveryOrientationReadsInTheSameOrder(int pageIndex, string _)
    {
        var page = await ReadAsync(pageIndex);

        Assert.Equal(PageText, TextOf(page));
    }

    [Theory]
    [InlineData(0, 320, 280)]
    [InlineData(1, 280, 320)]
    [InlineData(2, 320, 280)]
    [InlineData(3, 280, 320)]
    [InlineData(4, 280, 240)]
    [InlineData(5, 320, 280)]
    public async Task PageSizeFollowsRotationAndCropBox(int pageIndex, double width, double height)
    {
        var page = await ReadAsync(pageIndex);

        Assert.Equal(new Size(width, height), page.Size);
    }

    [Theory]
    [InlineData(0, "rotation 0")]
    [InlineData(1, "rotation 90")]
    [InlineData(2, "rotation 180")]
    [InlineData(3, "rotation 270")]
    [InlineData(4, "CropBox")]
    public async Task EveryCharacterBoundsLiesInsideThePage(int pageIndex, string _)
    {
        var page = await ReadAsync(pageIndex);

        Assert.All(page.Characters, character => Assert.True(
            new Rect(page.Size).Contains(character.Bounds.TopLeft) && new Rect(page.Size).Contains(character.Bounds.BottomRight)
                && character.Bounds.Width > 0 && character.Bounds.Height > 0,
            $"{character.Text}: {character.Bounds} / {page.Size}"));
    }

    [Fact]
    public async Task AnUnrotatedPageHasItsFirstLineAboveItsSecondLine()
    {
        var page = await ReadAsync(0);

        var alpha = page.Characters[0].Bounds;
        var gamma = page.Characters.Single(character => character.Text == "G").Bounds;
        Assert.True(alpha.Bottom <= gamma.Top, $"{alpha} / {gamma}");
    }

    [Fact]
    public async Task AnUnrotatedPageHasItsFirstCharacterAtTheLineStart()
    {
        var page = await ReadAsync(0);

        // 本文は x=40 から始まる。
        Assert.Equal(40, page.Characters[0].Bounds.Left, 1.0);
    }

    [Fact]
    public async Task AnImageOnlyPageHasNoCharacters()
    {
        var page = await ReadAsync(5);

        Assert.Empty(page.Characters);
    }

    [Fact]
    public async Task APageWithoutLinksHasNone()
    {
        var page = await ReadAsync(0);

        Assert.Empty(page.Links);
    }

    [Fact]
    public async Task APdfThatAllowsCopyingIsNotDenied()
    {
        var page = await ReadAsync(0);

        Assert.False(page.IsCopyDenied);
    }

    [Fact]
    public async Task ReadingThePageTwiceGivesTheSameCharacters()
    {
        var first = await ReadAsync(0);
        var second = await ReadAsync(0);

        Assert.Equal(TextOf(first), TextOf(second));
    }

    [Fact]
    public async Task ANegativePageIndexIsRejected()
    {
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => ReadAsync(-1));
    }

    [Fact]
    public async Task APageIndexPastTheLastPageIsRejected()
    {
        await Assert.ThrowsAnyAsync<ArgumentOutOfRangeException>(() => ReadAsync(6));
    }

    [Fact]
    public async Task ACancelledReadIsReportedAsCancelled()
    {
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _service.ReadPageAsync(0, cancelled.Token));
    }

    [Fact]
    public async Task ReadingAfterDisposeIsRejected()
    {
        _service.Dispose();

        await Assert.ThrowsAsync<ObjectDisposedException>(() => ReadAsync(0));
    }
}
