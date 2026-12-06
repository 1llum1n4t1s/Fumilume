using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Fumilume.Views;

/// <summary>
/// 選択中の横タブの輪郭。長方形の上の左右角を <see cref="TopRadius"/> で丸め、下の左右は外向きの逆角丸
/// （<see cref="FlareRadius"/>）で本文パネルの上枠へ S 字に繋ぐ。
/// 自分の Bounds いっぱいに描くので、置く側が左右へ <see cref="FlareRadius"/>、下へ 1px はみ出させる。
/// 縁は底辺を含まない開いた線で、本文パネルの上枠（1px）と一続きに見せる。
/// リフレクションを使わない（Native AOT 安全）。
/// </summary>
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

    static TabShape()
    {
        AffectsRender<TabShape>(FillProperty, StrokeProperty, TopRadiusProperty, FlareRadiusProperty);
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
        var flare = Math.Max(0, FlareRadius);
        if (width <= 0 || height <= 0)
        {
            return;
        }

        // 角が収まる大きさに丸め半径を抑える（極端に小さい Bounds でも図形が裏返らない）。
        var top = Math.Max(0, Math.Min(TopRadius, Math.Min((width - 2 * flare) / 2, height - flare)));
        flare = Math.Min(flare, Math.Max(0, Math.Min(width / 2, height)));

        if (Fill is { } fill)
        {
            context.DrawGeometry(fill, null, BuildFill(width, height, top, flare));
        }

        if (Stroke is { } stroke)
        {
            context.DrawGeometry(null, new Pen(stroke, 1), BuildEdge(width, height, top, flare));
        }
    }

    /// <summary>塗り: 左下の逆角丸 → 左辺 → 上の角丸 → 上辺 → 右の角丸 → 右辺 → 右下の逆角丸 → 底辺。</summary>
    private static StreamGeometry BuildFill(double width, double height, double top, double flare)
    {
        var geometry = new StreamGeometry();
        using (var ctx = geometry.Open())
        {
            ctx.BeginFigure(new Point(0, height), true);
            ctx.ArcTo(new Point(flare, height - flare), new Size(flare, flare), 0, false, SweepDirection.CounterClockwise);
            ctx.LineTo(new Point(flare, top));
            ctx.ArcTo(new Point(flare + top, 0), new Size(top, top), 0, false, SweepDirection.Clockwise);
            ctx.LineTo(new Point(width - flare - top, 0));
            ctx.ArcTo(new Point(width - flare, top), new Size(top, top), 0, false, SweepDirection.Clockwise);
            ctx.LineTo(new Point(width - flare, height - flare));
            ctx.ArcTo(new Point(width, height), new Size(flare, flare), 0, false, SweepDirection.CounterClockwise);
            ctx.EndFigure(true);
        }

        return geometry;
    }

    /// <summary>縁: 底辺を含まない開いた線。1px の線の中心が本文パネルの上枠（高さの下端から 0.5px 内側）に乗るよう 0.5px ずらす。</summary>
    private static StreamGeometry BuildEdge(double width, double height, double top, double flare)
    {
        const double half = 0.5;
        var geometry = new StreamGeometry();
        using (var ctx = geometry.Open())
        {
            var bottom = height - half;
            var arc = Math.Max(0, top - half);
            ctx.BeginFigure(new Point(0, bottom), false);
            ctx.ArcTo(new Point(flare + half, height - flare - half), new Size(flare + half, flare), 0, false, SweepDirection.CounterClockwise);
            ctx.LineTo(new Point(flare + half, top));
            ctx.ArcTo(new Point(flare + top, half), new Size(arc, arc), 0, false, SweepDirection.Clockwise);
            ctx.LineTo(new Point(width - flare - top, half));
            ctx.ArcTo(new Point(width - flare - half, top), new Size(arc, arc), 0, false, SweepDirection.Clockwise);
            ctx.LineTo(new Point(width - flare - half, height - flare - half));
            ctx.ArcTo(new Point(width, bottom), new Size(flare + half, flare), 0, false, SweepDirection.CounterClockwise);
            ctx.EndFigure(false);
        }

        return geometry;
    }
}
