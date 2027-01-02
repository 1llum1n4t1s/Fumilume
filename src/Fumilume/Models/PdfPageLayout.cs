using Avalonia;

namespace Fumilume.Models;

public readonly record struct PdfScrollAnchor(int PageIndex, double FractionY, double FractionX);

public sealed class PdfPageLayout
{
    public const double Margin = 24;

    public const double PageGap = 12;

    public const int MaximumRenderDimension = 8192;

    private readonly double[] _tops;
    private readonly double[] _lefts;
    private readonly double[] _widths;
    private readonly double[] _heights;

    public PdfPageLayout(
        IReadOnlyList<Size> pageSizes, double zoom, double availableWidth, double? renderScaling = null)
    {
        ArgumentNullException.ThrowIfNull(pageSizes);
        PageCount = pageSizes.Count;
        Zoom = zoom;
        _tops = new double[PageCount];
        _lefts = new double[PageCount];
        _widths = new double[PageCount];
        _heights = new double[PageCount];

        var widest = 0.0;
        for (var index = 0; index < PageCount; index++)
        {
            _widths[index] = Scale(pageSizes[index].Width, zoom, renderScaling);
            _heights[index] = Scale(pageSizes[index].Height, zoom, renderScaling);
            widest = Math.Max(widest, _widths[index]);
        }

        InnerWidth = Math.Max(widest, double.IsFinite(availableWidth) ? Math.Max(availableWidth, 0) : 0);
        ContentWidth = InnerWidth + 2 * Margin;
        var y = Margin;
        for (var index = 0; index < PageCount; index++)
        {
            _tops[index] = y;
            _lefts[index] = Margin + (InnerWidth - _widths[index]) / 2;
            y += _heights[index] + (index < PageCount - 1 ? PageGap : 0);
        }

        ContentHeight = y + Margin;
    }

    public int PageCount { get; }

    public double Zoom { get; }

    public double InnerWidth { get; }

    public double ContentWidth { get; }

    public double ContentHeight { get; }

    public double Top(int index) => _tops[index];

    public double Left(int index) => _lefts[index];

    public double Width(int index) => _widths[index];

    public double Height(int index) => _heights[index];

    public double MaxOffsetX(double viewportWidth) => Math.Max(0, ContentWidth - viewportWidth);

    public double MaxOffsetY(double viewportHeight) => Math.Max(0, ContentHeight - viewportHeight);

    public int IndexAt(double y)
    {
        if (PageCount == 0) return -1;
        var index = LastIndexWithTopAtOrBefore(y);
        if (index < 0) return 0;
        return y >= _tops[index] + _heights[index] && index < PageCount - 1 ? index + 1 : index;
    }

    public (int First, int Last) VisibleRange(double offset, double height)
    {
        if (PageCount == 0) return (0, -1);
        var first = IndexAt(offset);
        var last = Math.Max(first, LastIndexWithTopAtOrBefore(offset + height - 0.0001));
        return (first, last);
    }

    public PdfScrollAnchor AnchorAt(
        double offsetX, double offsetY, double viewportWidth, double viewportHeight, double reference)
    {
        if (PageCount == 0) return new PdfScrollAnchor(0, 0, 0);
        var y = offsetY + viewportHeight * reference;
        var x = offsetX + viewportWidth * reference;
        var index = IndexAt(y);
        return new PdfScrollAnchor(index, (y - _tops[index]) / _heights[index], (x - _lefts[index]) / _widths[index]);
    }

    public Vector OffsetFor(
        PdfScrollAnchor anchor, double viewportWidth, double viewportHeight, double reference)
    {
        if (PageCount == 0) return default;
        var index = Math.Clamp(anchor.PageIndex, 0, PageCount - 1);
        var y = _tops[index] + anchor.FractionY * _heights[index] - viewportHeight * reference;
        var x = _lefts[index] + anchor.FractionX * _widths[index] - viewportWidth * reference;
        return new Vector(
            Math.Clamp(x, 0, MaxOffsetX(viewportWidth)),
            Math.Clamp(y, 0, MaxOffsetY(viewportHeight)));
    }

    public double OffsetToPageTop(int index, double viewportHeight)
    {
        if (PageCount == 0) return 0;
        index = Math.Clamp(index, 0, PageCount - 1);
        if (index == 0) return 0;
        return Math.Clamp(_tops[index] - PageGap, 0, MaxOffsetY(viewportHeight));
    }

    public double OffsetToPagePosition(int index, double fraction, double viewportHeight)
    {
        if (PageCount == 0) return 0;
        if (!(fraction > 0)) return OffsetToPageTop(index, viewportHeight);
        index = Math.Clamp(index, 0, PageCount - 1);
        fraction = Math.Min(fraction, 1);
        return Math.Clamp(_tops[index] + fraction * _heights[index] - PageGap, 0, MaxOffsetY(viewportHeight));
    }

    private int LastIndexWithTopAtOrBefore(double y)
    {
        int low = 0, high = PageCount - 1, found = -1;
        while (low <= high)
        {
            var middle = low + (high - low) / 2;
            if (_tops[middle] <= y)
            {
                found = middle;
                low = middle + 1;
            }
            else
            {
                high = middle - 1;
            }
        }

        return found;
    }

    public static int DevicePixels(double length, double pixelsPerUnit)
    {
        var value = Math.Floor(length * pixelsPerUnit + 0.000001);
        return value >= 1 ? (int)Math.Min(value, int.MaxValue) : 1;
    }

    public static PixelSize RenderPixels(Size page, double pixelsPerUnit)
    {
        var longest = Math.Max(page.Width, page.Height) * pixelsPerUnit;
        if (longest > MaximumRenderDimension) pixelsPerUnit *= MaximumRenderDimension / longest;
        return new PixelSize(DevicePixels(page.Width, pixelsPerUnit), DevicePixels(page.Height, pixelsPerUnit));
    }

    private static double Scale(double size, double zoom, double? renderScaling)
    {
        if (renderScaling is { } scaling) return DevicePixels(size, zoom * scaling) / scaling;
        var value = size * zoom;
        return double.IsFinite(value) && value > 0 ? value : 1;
    }
}
