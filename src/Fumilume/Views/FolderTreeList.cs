using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Fumilume.ViewModels;

namespace Fumilume.Views;

public sealed class FolderTreeList : ItemsControl
{
    public static readonly StyledProperty<FolderTreeNode?> SelectedNodeProperty =
        AvaloniaProperty.Register<FolderTreeList, FolderTreeNode?>(
            nameof(SelectedNode), defaultBindingMode: BindingMode.TwoWay);

    private static readonly TimeSpan SearchTimeout = TimeSpan.FromSeconds(1);
    private FolderTreeRows? _rows;
    private string _searchTerm = "";
    private long _searchedAt;
    private NavigationMethod _method = NavigationMethod.Directional;
    private List<(FolderTreeNode Node, double Top)> _rowsShown = [];
    private double _offsetBefore;
    private FolderTreeNode[]? _rowsAboveBefore;
    private int? _lostIndex;
    private bool _changingRows;
    private bool _focusedRowLeft;
    private bool _selectionShownBefore;
    private bool _heldFocus;
    private Window? _window;

    static FolderTreeList()
        => KeyboardNavigation.TabNavigationProperty.OverrideDefaultValue<FolderTreeList>(KeyboardNavigationMode.Once);

    public FolderTreeList() => AddHandler(GettingFocusEvent, OnGettingRowFocus);

    private void OnGettingRowFocus(object? sender, FocusChangingEventArgs e)
    {
        if (e.NavigationMethod != NavigationMethod.Tab || SelectedNode is not { } node || IsInView(node)
            || IndexOf(node) is not (>= 0 and var index)
            || e.OldFocusedElement is Visual old && this.IsVisualAncestorOf(old)) return;
        ScrollIntoView(index);
        UpdateLayout();
        if (ContainerFromIndex(index) is { } row) e.TrySetNewFocusedElement(row);
    }

    public FolderTreeNode? SelectedNode
    {
        get => GetValue(SelectedNodeProperty);
        set => SetValue(SelectedNodeProperty, value);
    }

    internal event Action? UserSelected;

    internal FolderTreeRows? Rows => _rows;

    internal ScrollViewer? Scroller { get; private set; }

    private FolderTreeItem? FocusedItem
        => (TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Visual)
            ?.FindAncestorOfType<FolderTreeItem>(includeSelf: true) is { } item
            && IndexFromContainer(item) >= 0 ? item : null;

    protected override bool NeedsContainerOverride(object? item, int index, out object? recycleKey)
        => NeedsContainer<FolderTreeItem>(item, out recycleKey);

    protected override Control CreateContainerForItemOverride(object? item, int index, object? recycleKey)
        => new FolderTreeItem();

    protected override void PrepareContainerForItemOverride(Control container, object? item, int index)
    {
        base.PrepareContainerForItemOverride(container, item, index);
        if (container is not FolderTreeItem row || item is not FolderTreeNode node) return;
        row.Attach(node);
        row.IsSelected = ReferenceEquals(node, SelectedNode);
        if (row.IsSelected) KeyboardNavigation.SetTabOnceActiveElement(this, row);
        AutomationTreeChanged();
    }

    protected override void ClearContainerForItemOverride(Control container)
    {
        (container as FolderTreeItem)?.Detach();
        base.ClearContainerForItemOverride(container);
        AutomationTreeChanged();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        if (change.Property == ItemsSourceProperty) Observe(change.NewValue as FolderTreeRows);
        base.OnPropertyChanged(change);
        if (change.Property != SelectedNodeProperty) return;
        SetCurrentValue(IsTabStopProperty, change.NewValue is null);
        if (change.OldValue is FolderTreeNode old && ContainerFromItem(old) is FolderTreeItem previous)
        {
            previous.IsSelected = false;
        }

        if (change.NewValue is FolderTreeNode node) Follow(node);
        else if (IsKeyboardFocusWithin && !IsFocused) Focus();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _window = TopLevel.GetTopLevel(this) as Window;
        if (_window is null) return;
        _window.Activated += OnWindowActivated;
        _window.AddHandler(GotFocusEvent, OnWindowGotFocus, handledEventsToo: true);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_window is not null)
        {
            _window.Activated -= OnWindowActivated;
            _window.RemoveHandler(GotFocusEvent, OnWindowGotFocus);
            _window = null;
        }

        base.OnDetachedFromVisualTree(e);
    }

    internal void ReturnFocusAfter(FlyoutBase flyout)
    {
        if (!IsKeyboardFocusWithin) return;
        flyout.Closed += OnClosed;

        void OnClosed(object? sender, EventArgs args)
        {
            flyout.Closed -= OnClosed;
            _heldFocus = true;
            Dispatcher.UIThread.Post(RestoreLostFocus);
        }
    }

    private void OnWindowGotFocus(object? sender, FocusChangedEventArgs e)
        => _heldFocus = e.Source is Visual source && (ReferenceEquals(source, this) || this.IsVisualAncestorOf(source));

    private void OnWindowActivated(object? sender, EventArgs e) => Dispatcher.UIThread.Post(RestoreLostFocus);

    private void RestoreLostFocus()
    {
        if (!_heldFocus || !IsEffectivelyVisible || _window is not { IsActive: true } window
            || window.FocusManager?.GetFocusedElement() is not null) return;
        if (SelectedNode is { } node && IndexOf(node) >= 0) FocusSelection();
        else Focus();
    }

    protected override void OnGotFocus(FocusChangedEventArgs e)
    {
        base.OnGotFocus(e);
        if (_changingRows) return;
        if (ReferenceEquals(e.Source, this))
        {
            if (e.NavigationMethod != NavigationMethod.Pointer) Dispatcher.UIThread.Post(ReturnFocusToSelection);
            return;
        }

        if ((e.Source as Visual)?.FindAncestorOfType<FolderTreeItem>(includeSelf: true)?.Node is not { } node) return;
        if (e.NavigationMethod != NavigationMethod.Unspecified) _method = e.NavigationMethod;
        if (!ReferenceEquals(node, SelectedNode)) Dispatcher.UIThread.Post(ReturnFocusToSelection);
    }

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        base.OnApplyTemplate(e);
        Scroller = e.NameScope.Find<ScrollViewer>("PART_ScrollViewer");
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (!e.Handled && HandleKey(e))
        {
            e.Handled = true;
            ShowSelection();
        }

        base.OnKeyDown(e);
    }

    protected override void OnTextInput(TextInputEventArgs e)
    {
        if (!e.Handled && e.Text is { Length: > 0 } text && !char.IsControl(text[0])) e.Handled = Search(text);
        base.OnTextInput(e);
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new FolderTreeListPeer(this);

    internal void Select(FolderTreeNode node, NavigationMethod method)
    {
        if (IndexOf(node) < 0) return;
        _method = method;
        Choose(node);
        FocusSelection();
    }

    internal void Choose(FolderTreeNode? node)
    {
        UserSelected?.Invoke();
        SetCurrentValue(SelectedNodeProperty, node);
    }

    internal void ShowSelection()
    {
        UpdateLayout();
        if (SelectedNode is { } node && IndexOf(node) is >= 0 and var index && !IsInView(node)) ScrollIntoView(index);
    }

    private int IndexOf(FolderTreeNode node) => _rows?.IndexOf(node) ?? -1;

    private bool HandleKey(KeyEventArgs e)
    {
        if (_rows is not { Count: > 0 } rows) return false;
        var index = SelectedNode is { } selected ? rows.IndexOf(selected) : -1;
        if (index < 0) return SelectNear(e.Key);
        var node = rows[index];
        var control = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        switch (e.Key)
        {
            case Key.Up: MoveTo(index - 1); return true;
            case Key.Down: MoveTo(index + 1); return true;
            case Key.Home: MoveTo(0); return true;
            case Key.End: MoveTo(rows.Count - 1); return true;
            case Key.Multiply: return SetNearestSubtree(node, true);
            case Key.Divide: return SetNearestSubtree(node, false);
            case Key.Right when control:
                if (!SetNearestSubtree(node, true)) MoveTo(index + 1);
                return true;
            case Key.Left when control:
                if (!SetSubtreeAtOnce(node, false)) MoveToParent();
                return true;
            case Key.Add: return SetExpanded(node, true);
            case Key.Left or Key.Subtract:
                if (!SetExpanded(node, false)) MoveToParent();
                return true;
            case Key.Right:
                if (!SetExpanded(node, true)) MoveTo(index + 1);
                return true;
            default: return false;
        }

        bool MoveTo(int target)
        {
            if (target < 0 || target >= rows.Count) return false;
            Select(rows[target], NavigationMethod.Directional);
            return true;
        }

        void MoveToParent()
        {
            if (node.Parent is { } parent) Select(parent, NavigationMethod.Directional);
        }
    }

    private bool SelectNear(Key key)
    {
        var rows = _rows!;
        if (key is Key.PageUp or Key.PageDown && Scroller is { } scroller)
        {
            if (key == Key.PageUp) scroller.PageUp();
            else scroller.PageDown();
            return true;
        }

        var near = Math.Min(_lostIndex ?? 0, rows.Count - 1);
        int? target = key switch
        {
            Key.Home => 0,
            Key.End => rows.Count - 1,
            Key.Up => Math.Max(0, Math.Min((_lostIndex ?? 0) - 1, rows.Count - 1)),
            Key.Down or Key.Left or Key.Right => near,
            _ => null,
        };
        if (target is not { } row) return false;
        Select(rows[row], NavigationMethod.Directional);
        return true;
    }

    private bool SetNearestSubtree(FolderTreeNode node, bool expanded)
    {
        for (var target = node; target is not null; target = target.Parent)
        {
            if (SetSubtreeAtOnce(target, expanded)) return true;
        }

        return false;
    }

    private bool SetSubtreeAtOnce(FolderTreeNode node, bool expanded)
    {
        var changed = false;
        _rows!.RunBatch(() => changed = SetSubtree(node, expanded));
        return changed;
    }

    private static bool SetExpanded(FolderTreeNode node, bool expanded)
    {
        if (!node.HasChildren || node.IsExpanded == expanded) return false;
        node.IsExpanded = expanded;
        return true;
    }

    private static bool SetSubtree(FolderTreeNode node, bool expanded)
    {
        var changed = false;
        var children = node.Children.ToArray();
        if (expanded) changed = SetExpanded(node, true);
        foreach (var child in children.Where(child => child.HasChildren)) changed |= SetSubtree(child, expanded);
        if (!expanded) changed |= SetExpanded(node, false);
        return changed;
    }

    private bool Search(string text)
    {
        if (_rows is not { Count: > 0 } rows) return false;
        var now = Environment.TickCount64;
        if (now - _searchedAt > SearchTimeout.TotalMilliseconds) _searchTerm = "";
        _searchedAt = now;
        if (_searchTerm.Length == 0 && text == " ") return false;
        _searchTerm += text;
        var current = SelectedNode is { } node ? rows.IndexOf(node) : (_lostIndex ?? 0) - 1;
        var start = Math.Max(0, _searchTerm.Length == text.Length || SelectedNode is null ? current + 1 : current);
        for (var offset = 0; offset < rows.Count; offset++)
        {
            var candidate = rows[(start + offset) % rows.Count];
            if (candidate.IsPlaceholder
                || !candidate.Name.StartsWith(_searchTerm, StringComparison.CurrentCultureIgnoreCase)) continue;
            Select(candidate, NavigationMethod.Directional);
            break;
        }

        return true;
    }

    private void Observe(FolderTreeRows? rows)
    {
        if (_rows is not null)
        {
            _rows.Changing -= OnRowsChanging;
            _rows.CollectionChanged -= OnRowsRemoved;
            _rows.Changed -= OnRowsChanged;
            _rows.Pinned = null;
        }

        _rows = rows;
        if (_rows is null) return;
        _rows.Changing += OnRowsChanging;
        _rows.CollectionChanged += OnRowsRemoved;
        _rows.Changed += OnRowsChanged;
        _rows.Pinned = () => SelectedNode;
    }

    private void OnRowsChanging()
    {
        _changingRows = true;
        _focusedRowLeft = false;
        var position = SelectedNode is { } selected ? IndexOf(selected) : _lostIndex ?? -1;
        _rowsAboveBefore = position >= 0 ? [.. _rows!.Take(position)] : null;
        _selectionShownBefore = SelectedNode is { } shown && IsEffectivelyVisible && IsInView(shown);
        _offsetBefore = Scroller?.Offset.Y ?? 0;
        _rowsShown = RowsInView();
    }

    private void OnRowsRemoved(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action is not (NotifyCollectionChangedAction.Remove or NotifyCollectionChangedAction.Reset)
            || FocusedItem?.Node is not { } focused
            || (e.Action == NotifyCollectionChangedAction.Remove && IndexOf(focused) >= 0)) return;
        _focusedRowLeft = true;
        Focus();
    }

    private void OnRowsChanged()
    {
        _changingRows = false;
        var reveal = SettleSelection();
        if (_rows is not { Count: > 0 }) _lostIndex = null;
        else if (SelectedNode is null && _rowsAboveBefore is not null) _lostIndex = IndexAfterLast(_rowsAboveBefore);
        _rowsAboveBefore = null;
        if (_focusedRowLeft) FocusSelection();
        RestorePosition();
        if (reveal) ShowSelection();
    }

    private int IndexAfterLast(FolderTreeNode[] nodes)
    {
        var above = new HashSet<FolderTreeNode>(nodes, ReferenceEqualityComparer.Instance);
        var index = _rows!.Count;
        while (index > 0 && !above.Contains(_rows[index - 1])) index--;
        return index;
    }

    private bool SettleSelection()
    {
        if (_rows is null || SelectedNode is not { } node || IndexOf(node) >= 0) return false;
        var current = _rows.Current(node);
        var hidden = current is not null && IndexOf(current) < 0;
        if (hidden) current = VisibleAncestor(current!);
        SetCurrentValue(SelectedNodeProperty, current);
        return hidden || _selectionShownBefore;
    }

    private void Follow(FolderTreeNode node)
    {
        _lostIndex = null;
        if (IndexOf(node) is not (>= 0 and var index))
        {
            if (!_changingRows) Dispatcher.UIThread.Post(() => SettleSelection());
            return;
        }

        var hadFocus = IsKeyboardFocusWithin;
        ScrollIntoView(index);
        if (ContainerFromIndex(index) is not FolderTreeItem row) return;
        row.IsSelected = true;
        KeyboardNavigation.SetTabOnceActiveElement(this, row);
        if (hadFocus) row.Focus(_method);
    }

    private void FocusSelection()
    {
        if (SelectedNode is not { } node || IndexOf(node) is not (>= 0 and var index)) return;
        ScrollIntoView(index);
        if (ContainerFromIndex(index) is null)
        {
            UpdateLayout();
            ScrollIntoView(index);
        }

        ContainerFromIndex(index)?.Focus(_method);
    }

    private void ReturnFocusToSelection()
    {
        if (!IsKeyboardFocusWithin) return;
        if (SelectedNode is { } node && IndexOf(node) >= 0) FocusSelection();
        else if (!IsFocused) Focus();
    }

    private bool IsInView(FolderTreeNode node)
        => ContainerFromItem(node) is { IsVisible: true } row && row.TranslatePoint(default, this) is { } origin
            && origin.Y >= -1 && origin.Y + row.Bounds.Height <= Bounds.Height + 1;

    private List<(FolderTreeNode, double)> RowsInView()
    {
        var shown = new List<(FolderTreeNode Node, double Top)>();
        if (!IsEffectivelyVisible) return shown;
        foreach (var row in GetRealizedContainers().OfType<FolderTreeItem>())
        {
            if (!row.IsVisible || row.Node is not { } node || row.TranslatePoint(default, this) is not { } origin
                || origin.Y + row.Bounds.Height <= 0 || origin.Y >= Bounds.Height) continue;
            shown.Add((node, origin.Y));
        }

        var selected = SelectedNode;
        var preferred = selected is not null && IsInView(selected) ? selected : null;
        return [.. shown.OrderBy(row => !ReferenceEquals(row.Node, preferred)).ThenBy(row => row.Top)];
    }

    private void RestorePosition()
    {
        if (Scroller is not { } scroller || !IsEffectivelyVisible) return;
        UpdateLayout();
        foreach (var (node, top) in _rowsShown)
        {
            if (IndexOf(node) is not (>= 0 and var index)) continue;
            Align(scroller, node, index, top);
            return;
        }

        var maximum = Math.Max(0, scroller.Extent.Height - scroller.Viewport.Height);
        scroller.Offset = new Vector(scroller.Offset.X, Math.Min(_offsetBefore, maximum));
        UpdateLayout();
    }

    private void Align(ScrollViewer scroller, FolderTreeNode node, int index, double top)
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            if (ContainerFromItem(node) is { IsVisible: true } row && row.TranslatePoint(default, this) is { } origin)
            {
                if (Math.Abs(origin.Y - top) < 0.5) return;
                scroller.Offset = new Vector(scroller.Offset.X, Math.Max(0, scroller.Offset.Y + origin.Y - top));
            }
            else
            {
                ScrollIntoView(index);
            }

            UpdateLayout();
        }
    }

    private FolderTreeNode? VisibleAncestor(FolderTreeNode node)
    {
        var ancestor = node.Parent;
        while (ancestor is not null && IndexOf(ancestor) < 0) ancestor = ancestor.Parent;
        return ancestor;
    }

    private void AutomationTreeChanged()
        => (Avalonia.Automation.Peers.ControlAutomationPeer.FromElement(this) as FolderTreeListPeer)
            ?.QueueChildrenChanged();
}

public sealed class FolderTreeItem : ListBoxItem
{
    public static readonly StyledProperty<Thickness> IndentProperty =
        AvaloniaProperty.Register<FolderTreeItem, Thickness>(nameof(Indent));

    private const double IndentWidth = 16;
    private Control? _header;

    public Thickness Indent
    {
        get => GetValue(IndentProperty);
        private set => SetValue(IndentProperty, value);
    }

    internal FolderTreeNode? Node { get; private set; }

    internal FolderTreeList? List => this.FindAncestorOfType<FolderTreeList>();

    protected override Type StyleKeyOverride => typeof(FolderTreeItem);

    internal void Attach(FolderTreeNode node)
    {
        Node = node;
        Indent = new Thickness(node.Level * IndentWidth, 0, 0, 0);
        node.PropertyChanged += OnNodeChanged;
        (Avalonia.Automation.Peers.ControlAutomationPeer.FromElement(this) as FolderTreeItemPeer)?.AdoptState();
    }

    internal void Detach()
    {
        if (Node is { } node) node.PropertyChanged -= OnNodeChanged;
        Node = null;
        IsSelected = false;
    }

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        base.OnApplyTemplate(e);
        if (_header is not null) _header.DoubleTapped -= OnHeaderDoubleTapped;
        _header = e.NameScope.Find<Control>("PART_HeaderPresenter");
        if (_header is not null) _header.DoubleTapped += OnHeaderDoubleTapped;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        var button = e.GetCurrentPoint(this).Properties;
        if (!e.Handled && (button.IsLeftButtonPressed || button.IsRightButtonPressed)
            && Node is { } node && List is { } list)
        {
            list.Select(node, NavigationMethod.Pointer);
            e.Handled = true;
        }

        base.OnPointerPressed(e);
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new FolderTreeItemPeer(this);

    private void OnHeaderDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (Node is not { HasChildren: true } node) return;
        node.IsExpanded = !node.IsExpanded;
        e.Handled = true;
    }

    private void OnNodeChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(FolderTreeNode.IsExpanded) or nameof(FolderTreeNode.HasChildren))
        {
            (Avalonia.Automation.Peers.ControlAutomationPeer.FromElement(this) as FolderTreeItemPeer)
                ?.RaiseExpansionChanged();
        }
    }
}
