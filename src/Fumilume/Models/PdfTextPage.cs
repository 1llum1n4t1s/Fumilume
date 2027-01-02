using Avalonia;

namespace Fumilume.Models;

public sealed record PdfTextCharacter(string Text, Rect Bounds, string SeparatorBefore = "");

public sealed record PdfLink(Rect Bounds, int TargetPageIndex, double? TargetTop);

public sealed record PdfDestinationFrame(double Left, double Bottom, double Width, double Height, int Rotation)
{
    public double? FractionForTop(double top)
    {
        if (!double.IsFinite(top) || !double.IsFinite(Bottom) || !double.IsFinite(Height) || Height <= 0)
        {
            return null;
        }

        var fraction = (((Rotation % 360) + 360) % 360) switch
        {
            0 => (Bottom + Height - top) / Height,
            180 => (top - Bottom) / Height,
            _ => double.NaN,
        };
        return double.IsFinite(fraction) ? Math.Clamp(fraction, 0, 1) : null;
    }
}

public sealed record PdfTextPage(Size Size, IReadOnlyList<PdfTextCharacter> Characters)
{
    public static PdfTextPage Empty { get; } = new(default, Array.Empty<PdfTextCharacter>());

    public IReadOnlyList<PdfLink> Links { get; init; } = Array.Empty<PdfLink>();

    public bool IsCopyDenied { get; init; }

    public PdfDestinationFrame? Frame { get; init; }
}
