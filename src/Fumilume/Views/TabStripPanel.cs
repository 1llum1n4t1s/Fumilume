using Avalonia;
using Avalonia.Controls;

namespace Fumilume.Views;

/// <summary>
/// タブ列の並べ役。子は順に 前へ（‹）・タブ一覧・次へ（›）・新しいタブ（＋）の 4 つ。
/// タブが収まるときは「タブ一覧のすぐ右に＋」だけを並べ、収まらないときはタブ一覧を残り幅へ縮め、
/// 左端に ‹・右端（キャプションボタンの手前）に › と＋を固定する。
/// 収まるか否かはタブ一覧の本来の幅（無制限幅で測った値）で決め、結果を <see cref="IsOverflowing"/> へ出す
/// （‹ › の表示はこれへ結ぶ）。見えないボタンは幅を持たないので、ボタンの幅は <see cref="ScrollButtonWidth"/> で固定して予約する。
/// </summary>
public sealed class TabStripPanel : Panel
{
    public static readonly StyledProperty<bool> IsOverflowingProperty =
        AvaloniaProperty.Register<TabStripPanel, bool>(nameof(IsOverflowing));

    public static readonly StyledProperty<double> ScrollButtonWidthProperty =
        AvaloniaProperty.Register<TabStripPanel, double>(nameof(ScrollButtonWidth), 28);

    /// <summary>タブが列に収まらず、スクロールボタンが要る状態。</summary>
    public bool IsOverflowing
    {
        get => GetValue(IsOverflowingProperty);
        private set => SetValue(IsOverflowingProperty, value);
    }

    /// <summary>‹ と › 1 つ分の幅。</summary>
    public double ScrollButtonWidth
    {
        get => GetValue(ScrollButtonWidthProperty);
        set => SetValue(ScrollButtonWidthProperty, value);
    }

    /// <summary>あふれている間にタブ一覧の左余白を縮める量（MainWindowStyles の overflowing と揃える）。</summary>
    private const double OverflowPaddingTrim = 14;

    private double _measuredWidth;
    private double _availableWidth;

    /// <summary>前回の測定値で、タブ列が <paramref name="extraWidth"/> 広がっても収まるか。</summary>
    internal bool FitsWith(double extraWidth)
        => !IsOverflowing && _measuredWidth + extraWidth <= _availableWidth;

    protected override Size MeasureOverride(Size availableSize)
    {
        if (Children.Count < 4)
        {
            return base.MeasureOverride(availableSize);
        }

        var (previous, list, next, add) = (Children[0], Children[1], Children[2], Children[3]);
        add.Measure(new Size(double.PositiveInfinity, availableSize.Height));
        list.Measure(new Size(double.PositiveInfinity, availableSize.Height));
        // 縮めた余白は戻して比べる。戻さないと境目の幅で「あふれる／収まる」を往復する。
        var natural = list.DesiredSize.Width + (IsOverflowing ? OverflowPaddingTrim : 0);
        var addWidth = add.DesiredSize.Width;
        var overflow = !double.IsInfinity(availableSize.Width) && natural + addWidth > availableSize.Width;
        IsOverflowing = overflow;
        _measuredWidth = natural + addWidth;
        _availableWidth = availableSize.Width;

        var height = Math.Max(list.DesiredSize.Height, add.DesiredSize.Height);
        if (!overflow)
        {
            previous.Measure(default);
            next.Measure(default);
            return new Size(natural + addWidth, height);
        }

        var listWidth = Math.Max(0, availableSize.Width - ScrollButtonWidth * 2 - addWidth);
        previous.Measure(new Size(ScrollButtonWidth, availableSize.Height));
        next.Measure(new Size(ScrollButtonWidth, availableSize.Height));
        list.Measure(new Size(listWidth, availableSize.Height));
        return new Size(availableSize.Width, Math.Max(height, list.DesiredSize.Height));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (Children.Count < 4)
        {
            return base.ArrangeOverride(finalSize);
        }

        var (previous, list, next, add) = (Children[0], Children[1], Children[2], Children[3]);
        var addWidth = add.DesiredSize.Width;
        if (!IsOverflowing)
        {
            list.Arrange(new Rect(0, 0, list.DesiredSize.Width, finalSize.Height));
            add.Arrange(new Rect(list.DesiredSize.Width, 0, addWidth, finalSize.Height));
            previous.Arrange(default);
            next.Arrange(default);
            return finalSize;
        }

        var button = ScrollButtonWidth;
        var listWidth = Math.Max(0, finalSize.Width - button * 2 - addWidth);
        previous.Arrange(new Rect(0, 0, button, finalSize.Height));
        list.Arrange(new Rect(button, 0, listWidth, finalSize.Height));
        next.Arrange(new Rect(button + listWidth, 0, button, finalSize.Height));
        add.Arrange(new Rect(button * 2 + listWidth, 0, addWidth, finalSize.Height));
        return finalSize;
    }
}
