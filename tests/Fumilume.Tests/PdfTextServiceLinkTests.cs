using Avalonia;
using Fumilume.Models;
using Fumilume.Services;
using static Fumilume.Tests.PdfLinkFixture;

namespace Fumilume.Tests;

/// <summary>PdfTextServiceが文書内リンクを抽出する経路を、実PDFで確認する。</summary>
public sealed class PdfTextServiceLinkTests : IDisposable
{
    private const string LinkRect = "[30 205 200 250]";
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"Fumilume-link-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, true);
        }
    }

    private static FixturePage Target() => new([new FixtureText("Target", 40, 220)]);

    private static FixturePage Source(FixtureLink link, string? cropBox = null, int rotate = 0)
        => new([new FixtureText("Chapter", 40, 220)], [link], cropBox, rotate);

    private async Task<PdfTextPage> ReadAsync(byte[] pdf, int pageIndex = 0)
    {
        using var service = new PdfTextService(Write(_directory, $"{Guid.NewGuid():N}.pdf", pdf));
        return await service.ReadPageAsync(pageIndex, TestContext.Current.CancellationToken);
    }

    public static TheoryData<string, string?, string?, double?> Destinations() => new()
    {
        { "array XYZ", "[{page:2} /XYZ 0 200 null]", null, 200 },
        { "array Fit", "[{page:2} /Fit]", null, null },
        { "GoTo array", null, "<< /S /GoTo /D [{page:2} /XYZ 0 150 0] >>", 150 },
        { "Dest name via Names tree", "/Chapter1", null, 120 },
        { "Dest string via Names tree", "(Chapter1)", null, 120 },
        { "GoTo name via Names tree", null, "<< /S /GoTo /D /Chapter1 >>", 120 },
    };

    [Theory]
    [MemberData(nameof(Destinations))]
    public async Task ExtractsPageAndTopFromEveryDestinationForm(string _, string? dest, string? action, double? top)
    {
        var pdf = Build(
            [Source(new FixtureLink(LinkRect, dest, action)), Target()],
            namesTreeDests: new Dictionary<string, string> { ["Chapter1"] = "[{page:2} /XYZ 0 120 null]" });

        var page = await ReadAsync(pdf);

        var link = Assert.Single(page.Links);
        Assert.Equal(1, link.TargetPageIndex);
        Assert.Equal(top, link.TargetTop);
        Assert.False(page.IsCopyDenied);
        Assert.NotEmpty(page.Characters);
    }

    [Theory]
    [InlineData("[{page:2} /FitH 130]", 130.0)]
    [InlineData("[{page:2} /FitBH 130]", 130.0)]
    [InlineData("[{page:2} /FitR 10 20 100 150]", 150.0)]
    [InlineData("[{page:2} /FitV 10]", null)]
    [InlineData("[{page:2} /FitBV 10]", null)]
    public async Task TopOfFitDestinationsFollowsPdfPig(string dest, double? top)
    {
        var pdf = Build([Source(new FixtureLink(LinkRect, dest)), Target()]);

        var link = Assert.Single((await ReadAsync(pdf)).Links);

        Assert.Equal(1, link.TargetPageIndex);
        Assert.Equal(top, link.TargetTop);
    }

    [Theory]
    [InlineData("/Chapter1")]
    [InlineData("(Chapter1)")]
    public async Task ResolvesNamedDestinationFromCatalogDests(string dest)
    {
        var pdf = Build(
            [Source(new FixtureLink(LinkRect, dest)), Target()],
            catalogDests: new Dictionary<string, string> { ["Chapter1"] = "[{page:2} /XYZ 0 90 null]" });

        var link = Assert.Single((await ReadAsync(pdf)).Links);

        Assert.Equal(1, link.TargetPageIndex);
        Assert.Equal(90, link.TargetTop);
    }

    [Theory]
    [InlineData(null, 0)]
    [InlineData("[20 20 300 260]", 0)]
    [InlineData(null, 90)]
    [InlineData("[20 20 300 260]", 90)]
    [InlineData(null, 180)]
    [InlineData("[20 20 300 260]", 270)]
    public async Task LinkRectangleContainsTheLinkText(string? cropBox, int rotate)
    {
        var pdf = Build([Source(new FixtureLink(LinkRect, "[{page:2} /Fit]"), cropBox, rotate), Target()]);

        var page = await ReadAsync(pdf);

        var link = Assert.Single(page.Links);
        var text = page.Characters.Where(c => !string.IsNullOrWhiteSpace(c.Text)).Select(c => c.Bounds).ToArray();
        Assert.Equal(7, text.Length);
        Assert.All(text, bounds => Assert.True(link.Bounds.Contains(bounds.TopLeft) && link.Bounds.Contains(bounds.BottomRight),
            $"link {link.Bounds} does not contain {bounds}"));
        Assert.True(new Rect(page.Size).Contains(link.Bounds.TopLeft) && new Rect(page.Size).Contains(link.Bounds.BottomRight));
    }

    [Fact]
    public async Task FrameReflectsCropBoxAndRotation()
    {
        var pdf = Build([Source(new FixtureLink(LinkRect, "[{page:2} /Fit]"), "[20 30 300 260]", 180), Target()]);

        var frame = (await ReadAsync(pdf)).Frame;

        Assert.Equal(new PdfDestinationFrame(20, 30, 280, 230, 180), frame);
    }

    [Fact]
    public async Task IgnoresUnsupportedHiddenAndOutOfRangeLinksButKeepsText()
    {
        var pdf = Build(
        [
            new FixturePage(
                [new FixtureText("Chapter", 40, 220)],
                [
                    new FixtureLink(LinkRect, "[{page:2} /Fit]"),
                    new FixtureLink(LinkRect, null, "<< /S /URI /URI (https://example.com/) >>"),
                    new FixtureLink(LinkRect, "[{page:2} /Fit]", Flags: 2),
                    new FixtureLink(LinkRect, "[{page:2} /Fit]", Flags: 32),
                    new FixtureLink(LinkRect, "[99 0 R /Fit]"),
                    new FixtureLink(LinkRect, "[{page:2} /Fit]", Subtype: "Text"),
                ]),
            Target(),
        ]);

        var page = await ReadAsync(pdf);

        var link = Assert.Single(page.Links);
        Assert.Equal(1, link.TargetPageIndex);
        Assert.NotEmpty(page.Characters);
    }

    [Fact]
    public async Task MissingRectKeepsEarlierLinksAndText()
    {
        var pdf = Build(
        [
            new FixturePage(
                [new FixtureText("Chapter", 40, 220)],
                [new FixtureLink(LinkRect, "[{page:2} /Fit]"), new FixtureLink(null, "[{page:2} /Fit]")]),
            Target(),
        ]);

        var page = await ReadAsync(pdf);

        Assert.Single(page.Links);
        Assert.NotEmpty(page.Characters);
    }

    // FractionForTop(cognitive 4、正規表現なし)はテスト対象外。
}
