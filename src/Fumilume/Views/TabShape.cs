using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Fumilume.Views;

public sealed class TabShape : Control
{
    public static readonly StyledProperty<IBrush?> FillProperty =
        AvaloniaProperty.Register<TabShape, IBrush?>(nameof(Fill));

    public static readonly StyledProperty<IBrush?> StrokeProperty =
        AvaloniaProperty.Register<TabShape, IBrush?>(nameof(Stroke));

    public static readonly StyledProperty<double> TopRadiusProperty =
        AvaloniaProperty.Register<TabShape, double>(nameof(TopRadius), 14);

    public static readonly StyledProperty<double> FlareRadiusProperty =
        AvaloniaProperty.Register<TabShape, double>(nameof(FlareRadius), 9);

    public static readonly StyledProperty<double> MorphProperty =
        AvaloniaProperty.Register<TabShape, double>(nameof(Morph), 1);

    public static readonly StyledProperty<IBrush?> HoverFillProperty =
        AvaloniaProperty.Register<TabShape, IBrush?>(nameof(HoverFill));

    private const double HoverSide = 2;
    private const double HoverTop = 4;
    private const double HoverBottom = 5;
    private const double HoverRadius = 7;

    private const double Overlap = 1;

    static TabShape()
    {
        AffectsRender<TabShape>(
            FillProperty, StrokeProperty, TopRadiusProperty, FlareRadiusProperty, MorphProperty, HoverFillProperty);
    }

    public double Morph
    {
        get => GetValue(MorphProperty);
        set => SetValue(MorphProperty, value);
    }

    public IBrush? HoverFill
    {
        get => GetValue(HoverFillProperty);
        set => SetValue(HoverFillProperty, value);
    }

    internal readonly record struct Outline(
        double Left, double Right, double Top, double Bottom, double TopRadius, double Foot);

    internal static Outline ComputeOutline(double width, double height, double topRadius, double flareRadius, double morph)
    {
        var p = Math.Clamp(morph, 0, 1);
        var flare = Math.Max(0, flareRadius);
        var top = Math.Max(0, Math.Min(topRadius, Math.Min((width - 2 * flare) / 2, height - flare)));
        flare = Math.Min(flare, Math.Max(0, Math.Min(width / 2, height)));

        var side = flare + HoverSide * (1 - p);
        var upper = HoverTop * (1 - p);
        var lower = height - (Overlap + HoverBottom) * (1 - p);
        return new Outline(
            side,
            width - side,
            upper,
            lower,
            HoverRadius + (top - HoverRadius) * p,
            flare * p - HoverRadius * (1 - p));
    }

    public IBrush? Fill
    {
        get => GetValue(FillProperty);
        set => SetValue(FillProperty, value);
    }

    public IBrush? Stroke
    {
        get => GetValue(StrokeProperty);
        set => SetValue(StrokeProperty, value);
    }

    public double TopRadius
    {
        get => GetValue(TopRadiusProperty);
        set => SetValue(TopRadiusProperty, value);
    }

    public double FlareRadius
    {
        get => GetValue(FlareRadiusProperty);
        set => SetValue(FlareRadiusProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        var width = Bounds.Width;
        var height = Bounds.Height;
        if (width <= 0 || height <= 0)
        {
            return;
        }

        var morph = Math.Clamp(Morph, 0, 1);
        var outline = ComputeOutline(width, height, TopRadius, FlareRadius, morph);

        if (Blend(HoverFill, Fill, morph) is { } fill)
        {
            context.DrawGeometry(fill, null, BuildFill(outline));
        }

        if (Stroke is { } stroke && morph > 0)
        {
            if (morph < 1 && stroke is ISolidColorBrush solid)
            {
                stroke = new SolidColorBrush(solid.Color, solid.Opacity * morph);
            }

            context.DrawGeometry(null, new Pen(stroke, 1), BuildEdge(outline));
        }
    }

    private static IBrush? Blend(IBrush? from, IBrush? to, double progress)
    {
        if (progress >= 1 || from is not ISolidColorBrush start || to is not ISolidColorBrush end)
        {
            return to;
        }

        byte Mix(byte a, byte b) => (byte)Math.Round(a + (b - a) * progress);
        var color = Color.FromArgb(
            Mix(start.Color.A, end.Color.A),
            Mix(start.Color.R, end.Color.R),
            Mix(start.Color.G, end.Color.G),
            Mix(start.Color.B, end.Color.B));
        return new SolidColorBrush(color, start.Opacity + (end.Opacity - start.Opacity) * progress);
    }

    private static StreamGeometry BuildFill(Outline outline)
    {
        var (left, right, upper, lower, top, foot) = outline;
        var corner = Math.Abs(foot);
        var turn = foot >= 0 ? SweepDirection.CounterClockwise : SweepDirection.Clockwise;
        var geometry = new StreamGeometry();
        using (var ctx = geometry.Open())
        {
            ctx.BeginFigure(new Point(left - foot, lower), true);
            ctx.ArcTo(new Point(left, lower - corner), new Size(corner, corner), 0, false, turn);
            ctx.LineTo(new Point(left, upper + top));
            ctx.ArcTo(new Point(left + top, upper), new Size(top, top), 0, false, SweepDirection.Clockwise);
            ctx.LineTo(new Point(right - top, upper));
            ctx.ArcTo(new Point(right, upper + top), new Size(top, top), 0, false, SweepDirection.Clockwise);
            ctx.LineTo(new Point(right, lower - corner));
            ctx.ArcTo(new Point(right + foot, lower), new Size(corner, corner), 0, false, turn);
            ctx.EndFigure(true);
        }

        return geometry;
    }

    private static StreamGeometry BuildEdge(Outline outline)
    {
        const double half = 0.5;
        var (left, right, upper, lower, top, foot) = outline;
        var corner = Math.Abs(foot);
        var turn = foot >= 0 ? SweepDirection.CounterClockwise : SweepDirection.Clockwise;
        var footSize = new Size(corner + half, corner);
        var geometry = new StreamGeometry();
        using (var ctx = geometry.Open())
        {
            var bottom = lower - half;
            var arc = Math.Max(0, top - half);
            ctx.BeginFigure(new Point(left - foot, bottom), false);
            ctx.ArcTo(new Point(left + half, lower - corner - half), footSize, 0, false, turn);
            ctx.LineTo(new Point(left + half, upper + top));
            ctx.ArcTo(new Point(left + top, upper + half), new Size(arc, arc), 0, false, SweepDirection.Clockwise);
            ctx.LineTo(new Point(right - top, upper + half));
            ctx.ArcTo(new Point(right - half, upper + top), new Size(arc, arc), 0, false, SweepDirection.Clockwise);
            ctx.LineTo(new Point(right - half, lower - corner - half));
            ctx.ArcTo(new Point(right + foot, bottom), footSize, 0, false, turn);
            ctx.EndFigure(false);
        }

        return geometry;
    }
}
