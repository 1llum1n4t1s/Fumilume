using Avalonia;
using Fumilume.Models;

namespace Fumilume.Tests;

/// <summary>
/// PdfPageLayout は入力だけから位置を計算する純粋関数の集まり。1 テスト 1 例で、期待値はすべて書き下す。
/// 600×800・800×600・800×600 の 3 ページを 0.5 倍すると 300×400・400×300・400×300 になり、
/// 各ページの上端は 24・436・748、下端は 424・736・1048、内容の高さは 1072。
/// </summary>
public sealed class PdfPageLayoutTests
{
    private static readonly Size[] Sizes = [new(600, 800), new(800, 600), new(800, 600)];

    private static PdfPageLayout HalfZoom(double availableWidth = 300) => new(Sizes, 0.5, availableWidth);

    // ---- ページの配置（コンストラクタ） ----

    [Fact]
    public void APortraitPageIsScaledByTheZoom()
    {
        var layout = HalfZoom();

        Assert.Equal((300.0, 400.0), (layout.Width(0), layout.Height(0)));
    }

    [Fact]
    public void ALandscapePageIsScaledByTheZoom()
    {
        var layout = HalfZoom();

        Assert.Equal((400.0, 300.0), (layout.Width(1), layout.Height(1)));
    }

    [Fact]
    public void TheFirstPageStartsAtTheOuterMargin()
    {
        var layout = HalfZoom();

        Assert.Equal(24, layout.Top(0));
    }

    [Fact]
    public void ThePageGapSeparatesTheSecondPageFromTheFirst()
    {
        var layout = HalfZoom();

        Assert.Equal(24 + 400 + 12, layout.Top(1));
    }

    [Fact]
    public void ThePageGapSeparatesTheThirdPageFromTheSecond()
    {
        var layout = HalfZoom();

        Assert.Equal(24 + 400 + 12 + 300 + 12, layout.Top(2));
    }

    [Fact]
    public void TheContentHeightEndsWithTheBottomMargin()
    {
        var layout = HalfZoom();

        Assert.Equal(1072, layout.ContentHeight);
    }

    [Fact]
    public void TheContentWidthIsTheWidestPageWithMarginsOnBothSides()
    {
        // 最も幅の広いページ（400）が表示領域（300）より広いので、400 に両側の余白を足す。
        var layout = HalfZoom();

        Assert.Equal(400 + 48, layout.ContentWidth);
    }

    [Fact]
    public void TheWidestPageStartsAtTheLeftMargin()
    {
        var layout = HalfZoom();

        Assert.Equal(24, layout.Left(1));
    }

    [Fact]
    public void ANarrowerPageIsCenteredAmongTheWidestOne()
    {
        var layout = HalfZoom();

        Assert.Equal(24 + 50, layout.Left(0));
    }

    [Fact]
    public void AViewportWiderThanEveryPageSetsTheContentWidth()
    {
        var layout = new PdfPageLayout(Sizes, 0.25, availableWidth: 1000);

        Assert.Equal(1000 + 48, layout.ContentWidth);
    }

    [Fact]
    public void APageNarrowerThanTheViewportIsCenteredInIt()
    {
        var layout = new PdfPageLayout(Sizes, 0.25, availableWidth: 1000);

        Assert.Equal(24 + (1000 - 150) / 2, layout.Left(0));
    }

    [Fact]
    public void EmptyDocumentsHaveOnlyTheMargins()
    {
        var empty = new PdfPageLayout([], 1, 300);

        Assert.Equal(48, empty.ContentHeight);
    }

    [Fact]
    public void ANonFinitePageSizeFallsBackToOneUnit()
    {
        var invalid = new PdfPageLayout([new Size(double.NaN, 0), new Size(100, 100)], 1, 100);

        Assert.Equal((1.0, 1.0), (invalid.Width(0), invalid.Height(0)));
    }

    [Fact]
    public void TheContentHeightStaysFiniteWhenAPageSizeIsInvalid()
    {
        var invalid = new PdfPageLayout([new Size(double.NaN, 0), new Size(100, 100)], 1, 100);

        Assert.Equal(1 + 24 + 12 + 100 + 24, invalid.ContentHeight);
    }

    // ---- IndexAt ----

    [Theory]
    [InlineData(-50, 0)]
    [InlineData(0, 0)]
    [InlineData(100, 0)]
    [InlineData(423, 0)]
    // ページ間隔は次のページに含める。
    [InlineData(425, 1)]
    [InlineData(437, 1)]
    [InlineData(740, 2)]
    [InlineData(750, 2)]
    [InlineData(99999, 2)]
    public void IndexAtResolvesGapsAndOutOfRangePositions(double y, int expected)
    {
        // 0 ページ目は 24..424、1 ページ目は 436..736、2 ページ目は 748..1048。
        var layout = HalfZoom();

        Assert.Equal(expected, layout.IndexAt(y));
    }

    [Fact]
    public void IndexAtOfAnEmptyDocumentIsMinusOne()
    {
        var empty = new PdfPageLayout([], 1, 300);

        Assert.Equal(-1, empty.IndexAt(10));
    }

    // ---- VisibleRange ----

    [Fact]
    public void AViewportInsideTheFirstPageSeesOnlyIt()
    {
        var layout = HalfZoom();

        Assert.Equal((0, 0), layout.VisibleRange(0, 300));
    }

    [Fact]
    public void AViewportCrossingTheGapSeesBothPages()
    {
        var layout = HalfZoom();

        Assert.Equal((0, 1), layout.VisibleRange(0, 500));
    }

    [Fact]
    public void AViewportStartingInTheGapStartsAtTheNextPage()
    {
        var layout = HalfZoom();

        Assert.Equal((1, 1), layout.VisibleRange(430, 300));
    }

    [Fact]
    public void ATallViewportSeesEveryPage()
    {
        var layout = HalfZoom();

        Assert.Equal((0, 2), layout.VisibleRange(0, 2000));
    }

    [Fact]
    public void AViewportEndingExactlyAtTheNextPageTopDoesNotIncludeIt()
    {
        var layout = HalfZoom();

        Assert.Equal((0, 0), layout.VisibleRange(0, 436));
    }

    [Fact]
    public void TheVisibleRangeOfAnEmptyDocumentIsEmpty()
    {
        var empty = new PdfPageLayout([], 1, 300);

        Assert.Equal((0, -1), empty.VisibleRange(0, 100));
    }

    // ---- AnchorAt / OffsetFor ----

    [Theory]
    [InlineData(0.5)]
    [InlineData(0)]
    public void AnAnchorGivesBackTheSameHorizontalOffsetAtTheSameZoom(double reference)
    {
        var layout = HalfZoom();

        var anchor = layout.AnchorAt(30, 500, 200, 300, reference);

        Assert.Equal(30, layout.OffsetFor(anchor, 200, 300, reference).X, precision: 6);
    }

    [Theory]
    [InlineData(0.5)]
    [InlineData(0)]
    public void AnAnchorGivesBackTheSameVerticalOffsetAtTheSameZoom(double reference)
    {
        var layout = HalfZoom();

        var anchor = layout.AnchorAt(30, 500, 200, 300, reference);

        Assert.Equal(500, layout.OffsetFor(anchor, 200, 300, reference).Y, precision: 6);
    }

    [Fact]
    public void AnAnchorAtTheViewportCenterNamesThePageUnderIt()
    {
        var layout = HalfZoom();
        // 1 ページ目の中央が表示中心（基準 0.5、高さ 300）にある位置。
        var offsetY = layout.Top(1) + layout.Height(1) / 2 - 150;

        var anchor = layout.AnchorAt(0, offsetY, 200, 300, 0.5);

        Assert.Equal(1, anchor.PageIndex);
    }

    [Fact]
    public void AnAnchorAtThePageCenterIsHalfWayDownThePage()
    {
        var layout = HalfZoom();
        var offsetY = layout.Top(1) + layout.Height(1) / 2 - 150;

        var anchor = layout.AnchorAt(0, offsetY, 200, 300, 0.5);

        Assert.Equal(0.5, anchor.FractionY, precision: 6);
    }

    [Fact]
    public void AnAnchorKeepsTheSamePagePositionWhenTheZoomChanges()
    {
        // 0.5 倍で 1 ページ目の中央にあった基準点は、1 倍でも 1 ページ目の中央（上端 24+800+12、高さ 600）に来る。
        var after = new PdfPageLayout(Sizes, 1.0, 300);
        var anchor = new PdfScrollAnchor(1, 0.5, 0);

        var offset = after.OffsetFor(anchor, 200, 300, 0.5);

        Assert.Equal(836 + 300 - 150, offset.Y, precision: 6);
    }

    [Fact]
    public void AnchorAtOfAnEmptyDocumentIsThePageOrigin()
    {
        var empty = new PdfPageLayout([], 1, 300);

        Assert.Equal(new PdfScrollAnchor(0, 0, 0), empty.AnchorAt(10, 10, 100, 100, 0.5));
    }

    [Fact]
    public void OffsetForOfAnEmptyDocumentIsZero()
    {
        var empty = new PdfPageLayout([], 1, 300);

        Assert.Equal(default, empty.OffsetFor(new PdfScrollAnchor(0, 0, 0), 100, 100, 0));
    }

    [Fact]
    public void OffsetForPastTheLastPageIsClampedToTheScrollLimit()
    {
        var layout = HalfZoom();

        var offset = layout.OffsetFor(new PdfScrollAnchor(2, 1, 0), 300, 300, 0);

        Assert.Equal(layout.MaxOffsetY(300), offset.Y);
    }

    [Fact]
    public void OffsetForBeforeTheFirstPageIsClampedToZero()
    {
        var layout = HalfZoom();

        var offset = layout.OffsetFor(new PdfScrollAnchor(0, -5, -5), 300, 300, 0);

        Assert.Equal(0, offset.Y);
    }

    // ---- MaxOffsetY / OffsetToPageTop ----

    [Fact]
    public void TheVerticalScrollLimitIsTheContentHeightMinusTheViewport()
    {
        var layout = HalfZoom();

        Assert.Equal(1072 - 300, layout.MaxOffsetY(300));
    }

    [Fact]
    public void AViewportTallerThanTheContentCannotScroll()
    {
        var layout = HalfZoom();

        Assert.Equal(0, layout.MaxOffsetY(100000));
    }

    [Fact]
    public void TheFirstPageTopIsTheScrollOrigin()
    {
        var layout = HalfZoom();

        Assert.Equal(0, layout.OffsetToPageTop(0, 300));
    }

    [Fact]
    public void ALaterPageTopLeavesTheGapAsAMargin()
    {
        var layout = HalfZoom();

        Assert.Equal(436 - 12, layout.OffsetToPageTop(1, 300));
    }

    [Fact]
    public void ThePageTopOfTheLastPageIsRoundedToTheScrollLimit()
    {
        var layout = HalfZoom();

        Assert.Equal(736, layout.OffsetToPageTop(2, 300));
    }
}
