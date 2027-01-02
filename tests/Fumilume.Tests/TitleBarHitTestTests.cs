using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Fumilume.Views;
using static Fumilume.Tests.MainWindowTestKit;

namespace Fumilume.Tests;

[Collection(HeadlessAppCollection.Name)]
public sealed class TitleBarHitTestTests(HeadlessAppFixture fixture)
{
    [Fact]
    public void MainWindowTitleBarIsHitTestable() => fixture.Run(() =>
    {
        using var scope = new WindowScope(1000, 700);
        var titleBar = scope.Window.FindControl<Grid>("TitleBar")!;

        Assert.Same(titleBar, HitTestEmptyArea(scope.Window, titleBar));
    });

    [Fact]
    public void DialogTitleBarIsHitTestable() => fixture.Run(() =>
    {
        var dialog = new AppDialogWindow(useAcrylic: false) { Width = 400, Height = 300 };
        dialog.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            var titleBar = dialog.FindControl<Grid>("TitleBar")!;

            Assert.Same(titleBar, HitTestEmptyArea(dialog, titleBar));
        }
        finally
        {
            dialog.Close();
        }
    });

    [Fact]
    public void MainWindowTabStripIsHitTestableInItsEmptyArea() => fixture.Run(() =>
    {
        using var scope = new WindowScope(1000, 700);
        var tabStrip = scope.Window.FindControl<Grid>("TabStrip")!;
        scope.Window.UpdateLayout();
        var point = tabStrip.TranslatePoint(
            new Point(tabStrip.Bounds.Width - 20, tabStrip.Bounds.Height / 2), scope.Window)!.Value;

        Assert.Same(tabStrip, HitTestRendered(scope.Window, point));
    });

    private static IInputElement? HitTestEmptyArea(Window window, Control titleBar)
    {
        window.UpdateLayout();
        var point = titleBar.TranslatePoint(new Point(40, titleBar.Bounds.Height / 2), window)!.Value;
        return HitTestRendered(window, point);
    }

    private static IInputElement? HitTestRendered(Window window, Point point)
    {
        IInputElement? hit = null;
        for (var tick = 0; tick < 100 && hit is null; tick++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick(3);
            hit = window.InputHitTest(point);
        }

        return hit;
    }
}
