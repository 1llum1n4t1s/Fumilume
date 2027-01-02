using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Fumilume.ViewModels;

namespace Fumilume.Views;

public sealed partial class MainWindow
{
    internal const string NoSeparatorClass = "noseparator";
    internal const string SettingsTabClass = "settingstab";

    private const double WheelScrollStep = 60;

    private void InitializeTabStrip()
    {
        if (this.FindControl<ListBox>("TabList") is { } tabList)
        {
            tabList.AddHandler(ScrollViewer.ScrollChangedEvent, (_, _) => UpdateTabScrollButtons());
            tabList.AddHandler(PointerPressedEvent, TabList_PointerPressed, Avalonia.Interactivity.RoutingStrategies.Tunnel);
            tabList.AddHandler(PointerMovedEvent, TabList_PointerMoved, Avalonia.Interactivity.RoutingStrategies.Tunnel);
            tabList.AddHandler(PointerReleasedEvent, TabList_PointerReleased, Avalonia.Interactivity.RoutingStrategies.Tunnel);
            tabList.AddHandler(PointerCaptureLostEvent, (_, _) => EndTabDrag(), Avalonia.Interactivity.RoutingStrategies.Direct);

            if (this.FindControl<TabStripPanel>("TabStripLayout") is { } panel)
            {
                var motion = new TabStripMotion(this, tabList, panel, TabScrollStep);
                _tabMotion = motion;
                _viewModel.Tabs.CollectionChanged += (_, args) => motion.OnTabsChanged(args, _viewModel.Tabs);
            }
        }

        this.FindControl<Grid>("TabStrip")?.AddHandler(
            PointerWheelChangedEvent, TabStrip_PointerWheelChanged, Avalonia.Interactivity.RoutingStrategies.Tunnel);
    }

    private TabStripMotion? _tabMotion;

    internal TabStripMotion TabMotion => _tabMotion
        ?? throw new InvalidOperationException("タブ列を初期化できませんでした。");

    private async Task EnableTabMotionAfterAsync(Task initialization)
    {
        await initialization;
        if (TabStripMotion.DefaultEnabled)
        {
            _tabMotion?.Enable();
        }
    }

    private const double TabDragThreshold = 4;

    private WorkspaceTabViewModel? _dragTab;
    private Point _dragOrigin;
    private bool _tabDragging;

    private void TabList_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        EndTabDrag();
        if (sender is ListBox tabList
            && e.GetCurrentPoint(tabList).Properties.IsLeftButtonPressed
            && (e.Source as Visual)?.FindAncestorOfType<Button>(includeSelf: true) is null
            && (e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true) is { DataContext: WorkspaceTabViewModel { IsSettingsTab: false } tab })
        {
            _dragTab = tab;
            _dragOrigin = e.GetPosition(tabList);
        }
    }

    private void TabList_PointerMoved(object? sender, PointerEventArgs e)
    {
        if (_dragTab is not { } tab || sender is not ListBox tabList)
        {
            return;
        }

        if (!e.GetCurrentPoint(tabList).Properties.IsLeftButtonPressed)
        {
            EndTabDrag();
            return;
        }

        var position = e.GetPosition(tabList);
        if (!_tabDragging)
        {
            if (Math.Abs(position.X - _dragOrigin.X) <= TabDragThreshold)
            {
                return;
            }

            _tabDragging = true;
            _tabMotion?.FinishAll();
            e.Pointer.Capture(tabList);
        }

        e.Handled = true;
        var panel = (Visual?)tabList.ItemsPanelRoot ?? tabList;
        var width = tabList.ContainerFromIndex(0)?.Bounds.Width is > 0 and var measured ? measured : TabScrollStep();
        var target = Math.Clamp((int)Math.Floor(e.GetPosition(panel).X / width), 0, Math.Max(0, tabList.ItemCount - 1));
        _viewModel.MoveTabTo(tab, target);
    }

    private void TabList_PointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        var wasDragging = _tabDragging;
        EndTabDrag();
        if (wasDragging)
        {
            e.Handled = true;
        }
    }

    private void EndTabDrag()
    {
        var wasDragging = _tabDragging;
        _dragTab = null;
        _tabDragging = false;
        if (wasDragging && this.FindControl<ListBox>("TabList") is { } tabList)
        {
            Dispatcher.UIThread.Post(() => EnsureSelectedTabShapeVisible(tabList), DispatcherPriority.Background);
        }
    }

    private void TabScrollLeft_Click(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
        => ScrollTabsBy(-TabScrollStep());

    private void TabScrollRight_Click(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
        => ScrollTabsBy(TabScrollStep());

    private double TabScrollStep()
        => this.TryFindResource("TabItemWidth", ActualThemeVariant, out var width) && width is double step
            ? step
            : 180;

    private void TabStrip_PointerWheelChanged(object? sender, PointerWheelEventArgs e)
    {
        if (TabScrollViewer() is not { } viewer || viewer.Extent.Width <= viewer.Viewport.Width)
        {
            return;
        }

        var delta = Math.Abs(e.Delta.X) > Math.Abs(e.Delta.Y) ? e.Delta.X : e.Delta.Y;
        ScrollTabsBy(-delta * WheelScrollStep);
        e.Handled = true;
    }

    private ScrollViewer? TabScrollViewer()
        => this.FindControl<ListBox>("TabList")?.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();

    private void ScrollTabsBy(double delta)
    {
        if (TabScrollViewer() is not { } viewer)
        {
            return;
        }

        var max = Math.Max(0, viewer.Extent.Width - viewer.Viewport.Width);
        viewer.Offset = new Vector(Math.Clamp(viewer.Offset.X + delta, 0, max), viewer.Offset.Y);
        UpdateTabScrollButtons();
    }

    private void UpdateTabScrollButtons()
    {
        UpdateTabEdgeCut();
        if (TabScrollViewer() is not { } viewer)
        {
            return;
        }

        var max = viewer.Extent.Width - viewer.Viewport.Width;
        if (this.FindControl<Button>("TabScrollLeftButton") is { } left)
        {
            left.IsEnabled = viewer.Offset.X > 0.5;
        }

        if (this.FindControl<Button>("TabScrollRightButton") is { } right)
        {
            right.IsEnabled = viewer.Offset.X < max - 0.5;
        }
    }

    internal const string EdgeCutClass = "edgecut";

    private void UpdateTabEdgeCut()
    {
        if (this.FindControl<ListBox>("TabList") is not { } tabList
            || TabScrollViewer() is not { Content: Visual content } viewer)
        {
            return;
        }

        for (var index = 0; index < tabList.ItemCount; index++)
        {
            if (tabList.ContainerFromIndex(index) is not Control container
                || container.TranslatePoint(new Point(0, 0), content) is not { } origin)
            {
                continue;
            }

            var cut = origin.X < viewer.Offset.X - 0.5
                || origin.X + container.Bounds.Width > viewer.Offset.X + viewer.Viewport.Width + 0.5;
            SetClass(container, EdgeCutClass, cut);
        }
    }

    private void TabList_ContainerPrepared(object? sender, ContainerPreparedEventArgs e)
    {
        if (e.Container is ListBoxItem item && sender is ListBox tabList)
        {
            ApplyTabClasses(tabList, item, e.Index);
            _tabMotion?.OnContainerPrepared(item, tabList.Items[e.Index]);
            if (_tabEdgeCutPending)
            {
                return;
            }

            _tabEdgeCutPending = true;
            Dispatcher.UIThread.Post(() =>
            {
                _tabEdgeCutPending = false;
                UpdateTabEdgeCut();
            }, DispatcherPriority.Background);
        }
    }

    private bool _tabEdgeCutPending;

    private void TabList_ContainerIndexChanged(object? sender, ContainerIndexChangedEventArgs e)
    {
        if (sender is ListBox tabList)
        {
            RefreshTabClasses(tabList);
        }
    }

    private void TabList_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (sender is ListBox tabList)
        {
            RefreshTabClasses(tabList);
            _tabMotion?.OnSelectionChanged();
            Dispatcher.UIThread.Post(() => EnsureSelectedTabShapeVisible(tabList), DispatcherPriority.Background);
        }
    }

    internal static void EnsureSelectedTabShapeVisible(ListBox tabList)
    {
        var index = tabList.SelectedIndex;
        if (index < 0 || tabList.ContainerFromIndex(index) is not Control container
            || tabList.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault() is not { Content: Visual content } viewer
            || container.TranslatePoint(new Point(0, 0), content) is not { } origin)
        {
            return;
        }

        var flare = tabList.TryFindResource("TabCornerRadius", out var radius) && radius is double value ? value : 14;
        var offset = viewer.Offset.X;
        var viewport = viewer.Viewport.Width;
        if (index == 0)
        {
            offset = 0;
        }
        else if (index == tabList.ItemCount - 1)
        {
            offset = viewer.Extent.Width - viewport;
        }
        else if (origin.X - flare < offset)
        {
            offset = origin.X - flare;
        }
        else if (origin.X + container.Bounds.Width + flare > offset + viewport)
        {
            offset = origin.X + container.Bounds.Width + flare - viewport;
        }

        viewer.Offset = new Vector(Math.Max(0, offset), viewer.Offset.Y);
    }

    private static void RefreshTabClasses(ListBox tabList)
    {
        for (var index = 0; index < tabList.ItemCount; index++)
        {
            if (tabList.ContainerFromIndex(index) is ListBoxItem item)
            {
                ApplyTabClasses(tabList, item, index);
            }
        }
    }

    private static void ApplyTabClasses(ListBox tabList, ListBoxItem item, int index)
    {
        var selected = tabList.SelectedIndex;
        SetClass(item, NoSeparatorClass, index == 0 || index == selected || (selected >= 0 && index == selected + 1));
        SetClass(item, SettingsTabClass, tabList.Items[index] is WorkspaceTabViewModel { IsSettingsTab: true });
    }

    private static void SetClass(Control control, string name, bool on)
    {
        if (on == control.Classes.Contains(name))
        {
            return;
        }

        if (on)
        {
            control.Classes.Add(name);
        }
        else
        {
            control.Classes.Remove(name);
        }
    }
}
