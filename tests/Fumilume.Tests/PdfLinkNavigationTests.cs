using Avalonia;
using Fumilume.Models;
using Fumilume.Services;
using Fumilume.ViewModels;
using static Fumilume.Tests.PdfDocumentViewModelTests;
using static Fumilume.Tests.PdfLinkFixture;

namespace Fumilume.Tests;

/// <summary>文書内リンクをたどるときのページ移動を、実PDFの読み取りとスタブ描画で確認する。</summary>
[Collection(HeadlessAppCollection.Name)]
public sealed class PdfLinkNavigationTests(HeadlessAppFixture fixture) : IDisposable
{
    private const int PageTotal = 6;
    private const int TargetIndex = 3;
    private const double Viewport = 500;
    // ViewModel はスクロール量の丸めに、表示領域へ上下の余白を足した高さを使う。
    private static readonly double ScrollViewport = Viewport + 2 * PdfPageLayout.Margin;
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"Fumilume-linknav-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, true);
        }
    }

    private static readonly Rect LinkBounds = new(10, 10, 50, 20);

    private string WritePdf()
    {
        var pages = Enumerable.Range(0, PageTotal).Select(_ => new FixturePage([new FixtureText("Page", 40, 220)])).ToArray();
        return Write(_directory, $"{Guid.NewGuid():N}.pdf", Build(pages));
    }

    private static async Task<PdfDocumentViewModel> OpenAsync(
        PdfDocumentViewModel document)
    {
        await document.UpdateViewportAsync(new Size(300, Viewport));
        ApplyPendingScroll(document);
        await document.WhenIdleAsync();
        ApplyPendingScroll(document);
        return document;
    }

    private async Task<PdfDocumentViewModel> OpenRealAsync(StubPdfRenderer renderer)
    {
        var service = new PdfTextService(WritePdf());
        var document = new PdfDocumentViewModel(@"C:\tmp\guide.pdf", renderer, _ => Task.CompletedTask, service);
        return await OpenAsync(document);
    }

    /// <summary>文書が実際に使う倍率のレイアウト。期待するスクロール量をここから求める。</summary>
    private static PdfPageLayout LayoutOf(PdfDocumentViewModel document, StubPdfRenderer renderer)
        => new(Enumerable.Range(0, renderer.PageCount).Select(renderer.GetPageSize).ToArray(), document.Zoom, 300, 1);

    // /XYZ の top 200 は、CropBox 0～280 のページでは上端から 80/280 の位置。
    private const double Fraction = 80.0 / 280.0;

    [Fact]
    public async Task XyzLinkScrollsToTheTopPositionEvenWhenTheTargetPageIsUnread()
    {
        fixture.Run(() => { });
        using var renderer = new StubPdfRenderer(PageTotal);
        using var document = await OpenRealAsync(renderer);
        Assert.Null(document.GetTextPage(TargetIndex));
        var layout = LayoutOf(document, renderer);

        await document.FollowLinkAsync(new PdfLink(LinkBounds, TargetIndex, 200));

        var expected = layout.OffsetToPagePosition(TargetIndex, Fraction, ScrollViewport);
        Assert.True(expected > layout.OffsetToPageTop(TargetIndex, ScrollViewport));
        Assert.Equal(expected, document.ScrollRequest!.OffsetY, precision: 6);
        Assert.Equal(TargetIndex + 1, document.CurrentPage);
        Assert.NotNull(document.GetTextPage(TargetIndex)?.Frame);
    }

    [Fact]
    public async Task LinkWithoutTopScrollsToThePageStart()
    {
        fixture.Run(() => { });
        using var renderer = new StubPdfRenderer(PageTotal);
        using var document = await OpenRealAsync(renderer);
        var layout = LayoutOf(document, renderer);

        await document.FollowLinkAsync(new PdfLink(LinkBounds, TargetIndex, null));

        Assert.Equal(layout.OffsetToPageTop(TargetIndex, ScrollViewport), document.ScrollRequest!.OffsetY, precision: 6);
    }

    [Fact]
    public async Task TheLastOfConsecutiveLinkClicksWins()
    {
        fixture.Run(() => { });
        using var renderer = new StubPdfRenderer(PageTotal);
        using var document = await OpenRealAsync(renderer);
        var layout = LayoutOf(document, renderer);

        var first = document.FollowLinkAsync(new PdfLink(LinkBounds, TargetIndex, 200));
        var second = document.FollowLinkAsync(new PdfLink(LinkBounds, 4, null));
        await Task.WhenAll(first, second);

        Assert.Equal(layout.OffsetToPageTop(4, ScrollViewport), document.ScrollRequest!.OffsetY, precision: 6);
        Assert.Equal(5, document.CurrentPage);
    }

    [Fact]
    public async Task FailedTargetReadFallsBackToThePageStart()
    {
        fixture.Run(() => { });
        using var renderer = new StubPdfRenderer(PageTotal);
        using var document = PdfDocumentViewModel.CreateWithTextReader(
            @"C:\tmp\guide.pdf",
            renderer,
            _ => Task.CompletedTask,
            (_, _) => throw new InvalidOperationException("読み取りに失敗しました"));
        await OpenAsync(document);
        var layout = LayoutOf(document, renderer);

        await document.FollowLinkAsync(new PdfLink(LinkBounds, TargetIndex, 200));

        Assert.Equal(layout.OffsetToPageTop(TargetIndex, ScrollViewport), document.ScrollRequest!.OffsetY, precision: 6);
    }

    private static PdfTextPage TextPageWithFrame()
        => new(new Size(320, 280), []) { Frame = new PdfDestinationFrame(0, 0, 320, 280, 0) };

    [Fact]
    public async Task OtherNavigationWhileTheTargetIsBeingReadDiscardsTheLink()
    {
        fixture.Run(() => { });
        using var renderer = new StubPdfRenderer(PageTotal);
        var gate = new TaskCompletionSource<PdfTextPage>();
        using var document = PdfDocumentViewModel.CreateWithTextReader(
            @"C:\tmp\guide.pdf",
            renderer,
            _ => Task.CompletedTask,
            (index, _) => index == TargetIndex ? gate.Task : Task.FromResult(TextPageWithFrame()));
        await OpenAsync(document);
        var layout = LayoutOf(document, renderer);

        var follow = document.FollowLinkAsync(new PdfLink(LinkBounds, TargetIndex, 200));
        var other = document.NavigateAsync(2);
        gate.SetResult(TextPageWithFrame());
        await Task.WhenAll(follow, other);

        Assert.Equal(2, document.CurrentPage);
        Assert.Equal(layout.OffsetToPageTop(1, ScrollViewport), document.ScrollRequest!.OffsetY, precision: 6);
    }

    [Fact]
    public async Task CopyDeniedPdfKeepsTextUnselectableButLinksStillWork()
    {
        fixture.Run(() => { });
        using var renderer = new StubPdfRenderer(PageTotal);
        var link = new PdfLink(LinkBounds, TargetIndex, 200);
        using var document = PdfDocumentViewModel.CreateWithTextReader(
            @"C:\tmp\guide.pdf",
            renderer,
            _ => Task.CompletedTask,
            (_, _) => Task.FromResult(new PdfTextPage(new Size(320, 280), [])
            {
                IsCopyDenied = true,
                Links = [link],
                Frame = new PdfDestinationFrame(0, 0, 320, 280, 0),
            }));
        await OpenAsync(document);
        var layout = LayoutOf(document, renderer);

        document.SelectAllOnPage(0);
        Assert.False(document.HasTextSelection);
        Assert.Equal(string.Empty, document.SelectedText);
        Assert.Equal("このPDFではテキストのコピーが許可されていません。", document.TextSelectionStatus);

        var stored = Assert.Single(document.GetTextPage(0)!.Links);
        await document.FollowLinkAsync(stored);

        Assert.Equal(layout.OffsetToPagePosition(TargetIndex, Fraction, ScrollViewport), document.ScrollRequest!.OffsetY, precision: 6);
    }
}
