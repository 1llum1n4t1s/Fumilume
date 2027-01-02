using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Fumilume.Views;

internal static class RoundedClip
{
    public static void Attach(Border? border)
    {
        if (border?.Child is not Control child)
        {
            return;
        }

        Apply(border, child);
        child.SizeChanged += (_, _) => Apply(border, child);
    }

    private static void Apply(Border border, Control child)
    {
        var size = child.Bounds.Size;
        if (size.Width <= 0 || size.Height <= 0)
        {
            child.Clip = null;
            return;
        }

        var inset = border.BorderThickness.Left;
        var radius = Math.Max(0, border.CornerRadius.TopLeft - inset);
        child.Clip = new RectangleGeometry(new Rect(size))
        {
            RadiusX = radius,
            RadiusY = radius,
        };
    }
}
