using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Fumilume.Services;
using Fumilume.ViewModels;
using Fumilume.Views;

namespace Fumilume.Tests;

[Collection(HeadlessAppCollection.Name)]
public sealed class TabStripMotionTests(HeadlessAppFixture fixture)
{
    [Fact]
    public void NewTabGrowsFromZeroAndReleasesItsWidth() => fixture.Run(() =>
    {
        using var scope = new Scope();
        scope.ViewModel.NewDocumentCommand.Execute(null);
        var added = scope.Container(1);
        Assert.Equal(0, added.Width);
        scope.Settle();
        Assert.Equal(0, added.Bounds.Width, 0.5);

        scope.Tick(0);
        Assert.Equal(0, added.Width, 0.5);
        scope.Tick(83.5);
        Assert.InRange(added.Width, 92, 179.9);
        scope.Tick(167);
        scope.Settle();
        Assert.False(added.IsSet(Layoutable.WidthProperty) && added.Width != 180);
        Assert.Equal(180,added.Bounds.Width, 0.5);
        Assert.False(Content(added).ClipToBounds);
    });

    [Fact]
    public void FrameCallbacksFinishTheMotionWithoutAManualClock() => fixture.Run(() =>
    {
        using var scope = new Scope(manualClock: false);
        scope.ViewModel.NewDocumentCommand.Execute(null);
        var added = scope.Container(1);
        Assert.Equal(0, added.Width);

        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (added.Width != 180 && clock.Elapsed < TimeSpan.FromSeconds(5))
        {
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(10);
        }

        scope.Settle();
        Assert.Equal(180,added.Width);
        Assert.Equal(180,added.Bounds.Width, 0.5);
        Assert.False(Content(added).ClipToBounds);
    });

    /// <summary>連続するフレームの幅の差が 1px 未満になり、配置が変わらないフレームが続いても最後まで進むこと。</summary>
    [Fact]
    public void FrameCallbacksContinueWhenAFrameChangesNothingVisible() => fixture.Run(() =>
    {
        using var scope = new Scope(manualClock: false);
        scope.ViewModel.NewDocumentCommand.Execute(null);
        var added = scope.Container(1);
        Assert.Equal(0, added.Width);

        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (added.Width != 180 && clock.Elapsed < TimeSpan.FromSeconds(5))
        {
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
        }

        Assert.Equal(180,added.Width);
        Assert.False(Content(added).ClipToBounds);
    });

    [Fact]
    public void ClosingShrinksTheGapBesideTheClosedTab()=> fixture.Run(() =>
    {
        using var scope = new Scope(tabs: 3);
        var follower = scope.Container(1);
        scope.Close(0);
        Assert.Equal(180,follower.Margin.Left);
        scope.Tick(0);
        scope.Tick(75);
        Assert.InRange(follower.Margin.Left, 0.1, 88);
        scope.Tick(150);
        Assert.Equal(0, follower.Margin.Left);

        // 最後のタブを閉じるときは、残る最後のタブの右余白を詰める。直前の測定を挟まなくてもあふれ扱いにしない。
        var last = scope.Container(0);
        scope.Close(scope.ViewModel.Tabs.Count - 1);
        scope.Settle();
        Assert.Equal(180,last.Margin.Right);
        scope.Tick(1000);
        scope.Tick(1075);
        Assert.InRange(last.Margin.Right, 0.1, 88);
        scope.Tick(1150);
        Assert.Equal(default, last.Margin);
    });

    [Fact]
    public void SelectingAnotherTabMorphsItsShape() => fixture.Run(() =>
    {
        using var scope = new Scope(tabs: 3);
        var shape = Shape(scope.Container(0));
        scope.ViewModel.SelectedTab = scope.ViewModel.Tabs[0];
        Assert.Equal(0, shape.Morph);
        scope.Tick(0);
        scope.Tick(65);
        Assert.InRange(shape.Morph, 0.5, 0.999);
        scope.Tick(130);
        Assert.Equal(1, shape.Morph);

        scope.ViewModel.SelectedTab = scope.ViewModel.Tabs[1];
        scope.ViewModel.SelectedTab = scope.ViewModel.Tabs[2];
        Assert.Equal(1, Shape(scope.Container(1)).Morph);
        Assert.Equal(0, Shape(scope.Container(2)).Morph);
    });

    [Fact]
    public void OutlineMatchesTheHoverRectAtZeroAndTheTabShapeAtOne()
    {
        // 幅 180・高さ 43 の容器に、裾 14 と下 1px を足した図形。
        Assert.Equal(new TabShape.Outline(16, 192, 4, 38, 7, -7), TabShape.ComputeOutline(208, 44, 14, 14, 0));
        Assert.Equal(new TabShape.Outline(14, 194, 0, 44, 14, 14), TabShape.ComputeOutline(208, 44, 14, 14, 1));
    }

    [Fact]
    public void ConsecutiveAddsFinishThePreviousMotion() => fixture.Run(() =>
    {
        using var scope = new Scope();
        scope.ViewModel.NewDocumentCommand.Execute(null);
        scope.Settle();
        scope.ViewModel.NewDocumentCommand.Execute(null);
        Assert.False(scope.Container(1).IsSet(Layoutable.WidthProperty) && scope.Container(1).Width != 180);
        Assert.Equal(0, scope.Container(2).Width);
    });

    [Fact]
    public void MovingAndOverflowingDoNotAnimate() => fixture.Run(() =>
    {
        using var scope = new Scope(tabs: 3);
        scope.ViewModel.MoveTabTo(scope.ViewModel.Tabs[0], 2);
        scope.Settle();
        AssertStill(scope);

        var panel = scope.Window.FindControl<TabStripPanel>("TabStripLayout")!;
        scope.Window.TabMotion.FinishAll();
        while (panel.FitsWith(180))
        {
            scope.ViewModel.NewDocumentCommand.Execute(null);
            scope.Settle();
            scope.Window.TabMotion.FinishAll();
            scope.Settle();
        }

        Assert.False(panel.IsOverflowing);
        scope.ViewModel.NewDocumentCommand.Execute(null);
        AssertStill(scope);
        scope.Settle();
        Assert.True(panel.IsOverflowing);

        scope.ViewModel.NewDocumentCommand.Execute(null);
        AssertStill(scope);
        scope.Close(0);
        AssertStill(scope);
    });

    [Fact]
    public void StartingATabDragFinishesEveryMotion() => fixture.Run(() =>
    {
        using var scope = new Scope();
        scope.ViewModel.NewDocumentCommand.Execute(null);
        scope.Settle();
        var added = scope.Container(1);
        var first = scope.Container(0);
        var start = first.TranslatePoint(new Point(40, first.Bounds.Height / 2), scope.Window)!.Value;
        scope.Window.MouseDown(start, MouseButton.Left);
        Assert.Equal(0, added.Width);
        scope.Window.MouseMove(start + new Point(10, 0), RawInputModifiers.LeftMouseButton);
        Assert.False(added.IsSet(Layoutable.WidthProperty) && added.Width != 180);
        Assert.Equal(1, Shape(first).Morph);
        scope.Window.MouseUp(start + new Point(10, 0), MouseButton.Left);
    });

    [Fact]
    public void CancellingTheSaveConfirmationMovesNothing() => fixture.Run(() =>
    {
        using var scope = new Scope(tabs: 2);
        var document = scope.ViewModel.Documents.First();
        document.Text = "未保存";
        scope.ViewModel.SelectedTab = document;
        scope.Window.TabMotion.FinishAll();

        var closing = document.CloseTabCommand.ExecuteAsync(null);
        Dispatcher.UIThread.RunJobs();
        Assert.Single(scope.Window.OwnedWindows).Close();
        MainWindowE2ETestHelper.Pump(closing);

        Assert.Equal(2, scope.ViewModel.Tabs.Count);
        AssertStill(scope);
        Assert.Equal(1, Shape(scope.Container(0)).Morph);
        document.Text = string.Empty;
    });

    [Fact]
    public void RestoredSessionTabsAreNotAnimated() => fixture.Run(() =>
    {
        using var storage = new TemporaryStorage();
        var tabs = new List<SessionTabState>();
        foreach (var name in new[] { "a.txt", "b.txt", "c.txt" })
        {
            var path = Path.Combine(storage.Path, name);
            File.WriteAllText(path, name);
            tabs.Add(new SessionTabState { FilePath = path });
        }

        Assert.True(SessionStateService.Save(new SessionState { Tabs = tabs }));
        var previous = TabStripMotion.DefaultEnabled;
        TabStripMotion.DefaultEnabled = true;
        MainWindow? window = null;
        try
        {
            window = new MainWindow(new AppSettings { CheckUpdatesOnStartup = false });
            window.TabMotion.UseManualClock();
            window.Show();
            var model = (MainWindowViewModel)window.DataContext!;
            MainWindowE2ETestHelper.Pump(model.OpenForwardedPathsAsync([]));
            for (var i = 0; i < 200 && !window.TabMotion.IsEnabled; i++)
            {
                Dispatcher.UIThread.RunJobs();
                Thread.Sleep(1);
            }

            Assert.True(window.TabMotion.IsEnabled);
            Assert.Equal(3, model.Tabs.Count);
            var list = window.FindControl<ListBox>("TabList")!;
            for (var index = 0; index < model.Tabs.Count; index++)
            {
                var container = list.ContainerFromIndex(index)!;
                Assert.Equal(180,container.Width);
                Assert.Equal(default, container.Margin);
                Assert.Equal(1, Shape(container).Morph);
            }
        }
        finally
        {
            TabStripMotion.DefaultEnabled = previous;
            window?.Close();
            Dispatcher.UIThread.RunJobs();
        }
    });

    private static void AssertStill(Scope scope)
    {
        var list = scope.Window.FindControl<ListBox>("TabList")!;
        for (var index = 0; index < list.ItemCount; index++)
        {
            if (list.ContainerFromIndex(index) is { } container)
            {
                Assert.True(double.IsNaN(container.Width) || container.Width == 180, $"タブ {index} の幅: {container.Width}");
                Assert.Equal(default, container.Margin);
            }
        }
    }

    private static TabShape Shape(Control container)
        => container.GetVisualDescendants().OfType<TabShape>().Single();

    private static Control Content(Control container)
        => container.GetVisualDescendants().OfType<Control>().First(control => control.Name == "PART_TabContent");

    private sealed class Scope : IDisposable
    {
        private readonly TemporaryStorage _storage = new();

        public Scope(int tabs = 1, bool manualClock = true)
        {
            Window = new MainWindow(new AppSettings { RestoreSession = false, CheckUpdatesOnStartup = false })
            {
                // 幅 180 のタブ 3 枚が、横スクロールにならず収まる幅。
                Width = 1400,
                Height = 560,
            };
            ViewModel = (MainWindowViewModel)Window.DataContext!;
            Window.Show();
            MainWindowE2ETestHelper.Pump(ViewModel.OpenForwardedPathsAsync([]));
            while (ViewModel.Tabs.Count < tabs)
            {
                ViewModel.NewDocumentCommand.Execute(null);
            }

            Settle();
            if (manualClock)
            {
                Window.TabMotion.UseManualClock();
            }

            Window.TabMotion.Enable();
        }

        public MainWindow Window { get; }

        public MainWindowViewModel ViewModel { get; }

        public Control Container(int index) => Window.FindControl<ListBox>("TabList")!.ContainerFromIndex(index)!;

        public void Close(int index)
        {
            MainWindowE2ETestHelper.Pump(ViewModel.Tabs[index].CloseTabCommand.ExecuteAsync(null));
        }

        public void Tick(double milliseconds) => Window.TabMotion.Tick(TimeSpan.FromMilliseconds(milliseconds));

        public void Settle()
        {
            for (var i = 0; i < 3; i++)
            {
                Dispatcher.UIThread.RunJobs();
                Window.UpdateLayout();
            }
        }

        public void Dispose()
        {
            Window.Close();
            Dispatcher.UIThread.RunJobs();
            _storage.Dispose();
        }
    }
}
