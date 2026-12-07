using System.Collections.Specialized;
using Avalonia;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Fumilume.Views;

/// <summary>
/// 横タブ列の短い動き（選択の形・新しいタブの幅・閉じた後の詰め）。ウィンドウごとに 1 つ持つ。
/// 値はローカル値で直接書き、終わったら消してスタイルの値へ戻す。時計は
/// <see cref="TopLevel.RequestAnimationFrame"/> の時刻で、各動きは最初のフレームを 0 とする。
/// <see cref="Enable"/> までは何も動かさない（セッション復元と起動引数のタブは静止で出す）。
/// </summary>
internal sealed class TabStripMotion
{
    internal static readonly TimeSpan SelectDuration = TimeSpan.FromMilliseconds(130);
    internal static readonly TimeSpan AddDuration = TimeSpan.FromMilliseconds(167);
    internal static readonly TimeSpan CloseDuration = TimeSpan.FromMilliseconds(150);

    /// <summary>テストアセンブリは false にして、既存のテストを静止した状態で動かす。</summary>
    internal static bool DefaultEnabled = true;

    // 静的にしない: SplineEasing は AvaloniaObject を持ち、作ったスレッドが UI スレッドとして扱われる。
    private readonly SplineEasing _decelerate = new(0, 0, 0.2, 1);
    private readonly TopLevel _host;
    private readonly ListBox _tabList;
    private readonly TabStripPanel _panel;
    private readonly Func<double> _tabWidth;

    private Motion? _selection;
    private Motion? _layout;
    private object? _selectedItem;
    private object? _pendingSelection;
    private (object Item, bool IsAdd)? _pendingLayout;
    private Control? _growing;
    private bool _disposed;
    private bool _manualClock;
    private bool _frameRequested;

    public TabStripMotion(TopLevel host, ListBox tabList, TabStripPanel panel, Func<double> tabWidth)
    {
        _host = host;
        _tabList = tabList;
        _panel = panel;
        _tabWidth = tabWidth;
        _selectedItem = tabList.SelectedItem;
        // 通知は測定の途中で来るので、値を書き戻すのは測定の後にする。
        panel.PropertyChanged += (_, args) =>
        {
            if (args.Property == TabStripPanel.IsOverflowingProperty)
            {
                Dispatcher.UIThread.Post(FinishAll);
            }
        };
    }

    internal bool IsEnabled { get; private set; }

    internal void Enable() => IsEnabled = !_disposed;

    /// <summary>ウィンドウを閉じた後。進行中の動きを終え、以後は動かさない。</summary>
    internal void Disable()
    {
        FinishAll();
        _disposed = true;
        IsEnabled = false;
    }

    internal void UseManualClock() => _manualClock = true;

    internal void FinishAll()
    {
        FinishSelection();
        FinishLayout();
    }

    internal void Tick(TimeSpan now)
    {
        Advance(ref _selection, now);
        Advance(ref _layout, now);
    }

    internal void OnTabsChanged(NotifyCollectionChangedEventArgs args, IReadOnlyList<object> tabs)
    {
        // 直前の追加の幅はまだ測定に入っていないことがあるので、あふれの予測へ足す。
        var unmeasured = _growing is null ? 0 : _tabWidth() - _growing.Bounds.Width;
        FinishLayout();
        if (!IsEnabled || _panel.IsOverflowing)
        {
            return;
        }

        if (args is { Action: NotifyCollectionChangedAction.Add, NewItems: [{ } added] })
        {
            if (_panel.FitsWith(_tabWidth() + Math.Max(0, unmeasured)))
            {
                StartOrDefer(added, isAdd: true);
            }
        }
        else if (args is { Action: NotifyCollectionChangedAction.Remove, OldItems.Count: 1 })
        {
            if (args.OldStartingIndex >= 0 && args.OldStartingIndex < tabs.Count)
            {
                StartOrDefer(tabs[args.OldStartingIndex], isAdd: false);
            }
            else if (tabs.Count > 0 && FindContainer(tabs[^1]) is { } last)
            {
                // ＋の余白にすると一覧の外が先に測り直され、古い一覧の幅と合算されて一瞬あふれる。
                // 残る最後のタブの右余白なら一覧の中で完結する。
                StartGap(last, trailing: true);
            }
        }
    }

    internal void OnContainerPrepared(Control container, object? item)
    {
        if (_pendingLayout is { } pending && ReferenceEquals(pending.Item, item))
        {
            _pendingLayout = null;
            StartLayout(container, pending.IsAdd);
        }

        if (_pendingSelection is not null && ReferenceEquals(_pendingSelection, item))
        {
            _pendingSelection = null;
            StartSelection(container);
        }
    }

    internal void OnSelectionChanged()
    {
        // 並べ替えや削除の途中の「選択なし」と、同じ項目の選び直しは数えない。
        if (_tabList.SelectedItem is not { } item || ReferenceEquals(item, _selectedItem))
        {
            return;
        }

        _selectedItem = item;
        FinishSelection();
        if (!IsEnabled)
        {
            return;
        }

        if (FindContainer(item) is { } container)
        {
            StartSelection(container);
        }
        else
        {
            _pendingSelection = item;
        }
    }

    private Control? FindContainer(object item)
        => _tabList.GetRealizedContainers().FirstOrDefault(container => ReferenceEquals(container.DataContext, item));

    private void StartOrDefer(object item, bool isAdd)
    {
        if (FindContainer(item) is { } container)
        {
            StartLayout(container, isAdd);
        }
        else
        {
            _pendingLayout = (item, isAdd);
        }
    }

    private void StartLayout(Control container, bool isAdd)
    {
        if (isAdd)
        {
            StartGrow(container);
        }
        else
        {
            StartGap(container, trailing: false);
        }
    }

    private void StartGrow(Control container)
    {
        var width = _tabWidth();
        Prepare(container);
        var content = container.GetVisualDescendants().OfType<ContentPresenter>()
            .FirstOrDefault(presenter => presenter.Name == "PART_TabContent");
        container.Width = 0;
        if (content is not null)
        {
            content.ClipToBounds = true;
        }

        _growing = container;
        _layout = new Motion(AddDuration, progress => container.Width = width * progress, () =>
        {
            container.ClearValue(Layoutable.WidthProperty);
            content?.ClearValue(Visual.ClipToBoundsProperty);
        });
        RequestFrame();
    }

    /// <summary>閉じたタブの幅を、後ろのタブの左余白（無ければ前のタブの右余白）に残してから詰める。</summary>
    private void StartGap(Control neighbor, bool trailing)
    {
        var width = _tabWidth();
        Thickness Gap(double size) => trailing ? new Thickness(0, 0, size, 0) : new Thickness(size, 0, 0, 0);
        neighbor.Margin = Gap(width);
        _layout = new Motion(
            CloseDuration,
            progress => neighbor.Margin = Gap(width * (1 - progress)),
            () => neighbor.ClearValue(Layoutable.MarginProperty));
        RequestFrame();
    }

    private void StartSelection(Control container)
    {
        // テンプレート未適用のままだと、完成した形が 1 フレーム出てしまう。
        Prepare(container);
        if (container.GetVisualDescendants().OfType<TabShape>().FirstOrDefault() is not { } shape)
        {
            return;
        }

        shape.Morph = 0;
        _selection = new Motion(
            SelectDuration,
            progress => shape.Morph = progress,
            () => shape.ClearValue(TabShape.MorphProperty));
        RequestFrame();
    }

    private static void Prepare(Control container)
    {
        container.ApplyStyling();
        container.ApplyTemplate();
    }

    private void FinishSelection()
    {
        _pendingSelection = null;
        _selection?.Finish();
        _selection = null;
    }

    private void FinishLayout()
    {
        _pendingLayout = null;
        _growing = null;
        _layout?.Finish();
        _layout = null;
    }

    private void Advance(ref Motion? motion, TimeSpan now)
    {
        if (motion is not { } current)
        {
            return;
        }

        current.Start ??= now;
        var progress = (now - current.Start.Value) / current.Duration;
        if (progress < 1)
        {
            current.Apply(_decelerate.Ease(Math.Max(0, progress)));
            return;
        }

        if (ReferenceEquals(motion, _layout))
        {
            _growing = null;
        }

        motion = null;
        current.Finish();
    }

    private void RequestFrame()
    {
        if (_manualClock || _frameRequested)
        {
            return;
        }

        _frameRequested = true;
        _host.RequestAnimationFrame(OnFrame);
    }

    private void OnFrame(TimeSpan now)
    {
        _frameRequested = false;
        Tick(now);
        if (_selection is not null || _layout is not null)
        {
            // 画面に変化の無いフレームの後は次の描画が予約されず、呼び戻しが来ない
            // （レイアウトの丸めで幅が変わらないときに起きる）。動いている間は毎フレーム再描画させる。
            _panel.InvalidateVisual();
            RequestFrame();
        }
    }

    private sealed class Motion(TimeSpan duration, Action<double> apply, Action finish)
    {
        public TimeSpan Duration { get; } = duration;

        public Action<double> Apply { get; } = apply;

        public Action Finish { get; } = finish;

        public TimeSpan? Start { get; set; }
    }
}
