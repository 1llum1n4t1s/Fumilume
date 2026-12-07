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

    public static readonly StyledProperty<double> MorphProperty =
        AvaloniaProperty.Register<TabShape, double>(nameof(Morph), 1);

    public static readonly StyledProperty<IBrush?> HoverFillProperty =
        AvaloniaProperty.Register<TabShape, IBrush?>(nameof(HoverFill));

    // ホバー面（MainWindowStyles の PART_Hover: Margin 2,4,2,5・CornerRadius 7）と揃える。
    private const double HoverSide = 2;
    private const double HoverTop = 4;
    private const double HoverBottom = 5;
    private const double HoverRadius = 7;

    /// <summary>下端は図形が容器より 1px 下へはみ出す分（TabShapeMargin）。</summary>
    private const double Overlap = 1;

    static TabShape()
    {
        AffectsRender<TabShape>(
            FillProperty, StrokeProperty, TopRadiusProperty, FlareRadiusProperty, MorphProperty, HoverFillProperty);
    }

    /// <summary>0 はホバー面の矩形、1 は選択タブの形。選択の切り替えの間だけ 1 未満になる。</summary>
    public double Morph
    {
        get => GetValue(MorphProperty);
        set => SetValue(MorphProperty, value);
    }

    /// <summary><see cref="Morph"/> が 0 のときの塗り。</summary>
    public IBrush? HoverFill
    {
        get => GetValue(HoverFillProperty);
        set => SetValue(HoverFillProperty, value);
    }

    /// <summary>
    /// 輪郭の寸法。<c>Left</c>・<c>Right</c> は側辺の位置、<c>Foot</c> は下角の張り出しで、
    /// 正なら外向きの逆角丸（裾）、負ならその絶対値を半径とする内向きの角丸。
    /// </summary>
    internal readonly record struct Outline(
        double Left, double Right, double Top, double Bottom, double TopRadius, double Foot);

    internal static Outline ComputeOutline(double width, double height, double topRadius, double flareRadius, double morph)
    {
        var p = Math.Clamp(morph, 0, 1);
        var flare = Math.Max(0, flareRadius);
        // 角が収まる大きさに丸め半径を抑える（極端に小さい Bounds でも図形が裏返らない）。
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

    /// <summary>塗り: 左下の角 → 左辺 → 上の角丸 → 上辺 → 右の角丸 → 右辺 → 右下の角 → 底辺。</summary>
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

    /// <summary>縁: 底辺を含まない開いた線。1px の線の中心が本文パネルの上枠（高さの下端から 0.5px 内側）に乗るよう 0.5px ずらす。</summary>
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
