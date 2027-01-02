using Avalonia;
using Fumilume.Models;

namespace Fumilume.Tests;

public sealed class PdfPageLayoutTests
{
    private static PdfPageLayout WithAnInvalidPage() => new([new Size(double.NaN, 0), new Size(100, 100)], 1, 100);

    [Fact]
    public void ANonFinitePageSizeFallsBackToOneUnit()
    {
        var invalid = WithAnInvalidPage();

        Assert.Equal((1.0, 1.0), (invalid.Width(0), invalid.Height(0)));
    }

    [Fact]
    public void TheContentHeightStaysFiniteWhenAPageSizeIsInvalid()
    {
        var invalid = WithAnInvalidPage();

        Assert.Equal(1 + 24 + 12 + 100 + 24, invalid.ContentHeight);
    }
}
