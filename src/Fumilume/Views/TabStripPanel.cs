using Avalonia;
using Avalonia.Controls;

namespace Fumilume.Views;

public sealed class TabStripPanel : Panel
{
    public static readonly StyledProperty<bool> IsOverflowingProperty =
        AvaloniaProperty.Register<TabStripPanel, bool>(nameof(IsOverflowing));

    public static readonly StyledProperty<double> ScrollButtonWidthProperty =
        AvaloniaProperty.Register<TabStripPanel, double>(nameof(ScrollButtonWidth), 28);

    public bool IsOverflowing
    {
        get => GetValue(IsOverflowingProperty);
        private set => SetValue(IsOverflowingProperty, value);
    }

    public double ScrollButtonWidth
    {
        get => GetValue(ScrollButtonWidthProperty);
        set => SetValue(ScrollButtonWidthProperty, value);
    }

    private const double OverflowPaddingTrim = 14;

    private double _measuredWidth;
    private double _availableWidth;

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
