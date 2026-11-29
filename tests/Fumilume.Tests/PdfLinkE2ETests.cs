using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Fumilume.Services;
using Fumilume.ViewModels;
using Fumilume.Views;
using static Fumilume.Tests.MainWindowE2ETestHelper;
using static Fumilume.Tests.PdfLinkFixture;

namespace Fumilume.Tests;

/// <summary>実PDFの文書内リンクを、ポインターの移動・クリック・ドラッグから確認する。</summary>
[Collection(HeadlessAppCollection.Name)]
public sealed class PdfLinkE2ETests(HeadlessAppFixture fixture)
{
    // 想定失敗: リンク上のカーソル、クリックでの移動位置(XYZ top)、リンク上からのドラッグ(選択になり移動しない)、
    // CropBox+Rotate 90のページのリンク、コピー禁止のページは別途ユニットテストで確認する。
    public static bool IsRealRendering => HeadlessAppFixture.UsesSkia;

    private const string LinkRect = "[30 205 200 250]";

    private static FixturePage Plain(IReadOnlyList<FixtureLink>? links = null) => new(
        [new FixtureText("Chapter", 40, 220)], links);

    private static readonly byte[] Pdf = Build(
    [
        Plain([new FixtureLink(LinkRect, "[{page:3} /XYZ 0 100 null]")]),
        new FixturePage([new FixtureText("Chapter", 40, 220)],
            [new FixtureLink(LinkRect, "[{page:4} /XYZ 0 100 null]")], CropBox: "[20 20 300 260]", Rotate: 90),
        Plain(),
        Plain(),
        Plain(),
        Plain(),
        Plain(),
    ]);

    [Fact(SkipUnless = nameof(IsRealRendering), Skip = "実ポインタ検証にはFUMILUME_E2E_RENDER=1を指定してください。")]
    public void HoverShowsHandOnlyOverLink() => fixture.Run(() =>
    {
        using var scope = new Scope();
        var pdf = scope.Open(Pdf);
        var layer = scope.LayerFor(1);
        var outside = scope.ToWindow(layer, new Point(250, 200), 320, 280);
        var inside = scope.ToWindow(layer, new Point(150, 50), 320, 280);
        scope.Window.MouseMove(outside);
        var ibeam = layer.Cursor;
        Assert.NotNull(ibeam);
        scope.Window.MouseMove(inside);
        var hand = layer.Cursor;
        Assert.NotSame(ibeam, hand);
        scope.Window.MouseMove(inside + new Vector(1, 0));
        Assert.Same(hand, layer.Cursor);
        scope.Window.MouseMove(outside);
        Assert.Same(ibeam, layer.Cursor);
        Assert.Equal(1, pdf.CurrentPage);
    });

    [Fact(SkipUnless = nameof(IsRealRendering), Skip = "実ポインタ検証にはFUMILUME_E2E_RENDER=1を指定してください。")]
    public void ClickMovesToDestinationTop() => fixture.Run(() =>
    {
        using var scope = new Scope();
        var pdf = scope.Open(Pdf);
        var layer = scope.LayerFor(1);
        var point = scope.ToWindow(layer, new Point(150, 50), 320, 280);
        scope.Window.MouseMove(point);
        scope.Window.MouseDown(point, MouseButton.Left);
        scope.Window.MouseUp(point, MouseButton.Left);
        scope.WaitUntil(() => pdf.CurrentPage == 3 && pdf.ScrollRequest is null && scope.TargetOffset(3) is not null);
        Assert.False(pdf.HasTextSelection);
        // top=100 は 280 の高さのページの上から 180/280 の位置。ページ間隔 12 を残して表示上端へ出る。
        Assert.InRange(scope.TargetOffset(3)!.Value, ExpectedOffset(scope, 3) - 3, ExpectedOffset(scope, 3) + 3);
    });

    [Fact(SkipUnless = nameof(IsRealRendering), Skip = "実ポインタ検証にはFUMILUME_E2E_RENDER=1を指定してください。")]
    public void DragStartingOnLinkSelectsTextAndDoesNotNavigate() => fixture.Run(() =>
    {
        using var scope = new Scope();
        var pdf = scope.Open(Pdf);
        var layer = scope.LayerFor(1);
        var start = scope.ToWindow(layer, new Point(45, 55), 320, 280);
        var end = scope.ToWindow(layer, new Point(90, 55), 320, 280);
        scope.Window.MouseDown(start, MouseButton.Left);
        scope.Window.MouseMove(end);
        scope.Window.MouseUp(end, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        Pump(pdf.WhenIdleAsync());
        Assert.True(pdf.HasTextSelection);
        Assert.StartsWith("Cha", pdf.SelectedText, StringComparison.Ordinal);
        Assert.Equal(1, pdf.CurrentPage);
    });

    [Fact(SkipUnless = nameof(IsRealRendering), Skip = "実ポインタ検証にはFUMILUME_E2E_RENDER=1を指定してください。")]
    public void ClickToUnreadFarPageArrivesAtDestinationTop() => fixture.Run(() =>
    {
        using var scope = new Scope();
        var pages = new List<FixturePage> { Plain([new FixtureLink(LinkRect, "[{page:35} /XYZ 0 100 null]")]) };
        pages.AddRange(Enumerable.Range(1, 44).Select(_ => Plain()));
        var pdf = scope.Open(Build(pages));
        Assert.Null(pdf.GetTextPage(34));
        var layer = scope.LayerFor(1);
        var point = scope.ToWindow(layer, new Point(150, 50), 320, 280);
        scope.Window.MouseMove(point);
        scope.Window.MouseDown(point, MouseButton.Left);
        scope.Window.MouseUp(point, MouseButton.Left);
        scope.WaitUntil(() => pdf.CurrentPage == 35 && pdf.ScrollRequest is null && scope.TargetOffset(35) is not null);
        Assert.InRange(scope.TargetOffset(35)!.Value, ExpectedOffset(scope, 35) - 3, ExpectedOffset(scope, 35) + 3);
    });

    [Fact(SkipUnless = nameof(IsRealRendering), Skip = "実ポインタ検証にはFUMILUME_E2E_RENDER=1を指定してください。")]
    public void CursorIsIbeamWhileDraggingFromLinkAndReflectsPositionAfterRelease() => fixture.Run(() =>
    {
        using var scope = new Scope();
        var pdf = scope.Open(Pdf);
        var layer = scope.LayerFor(1);
        var start = scope.ToWindow(layer, new Point(45, 55), 320, 280);
        var end = scope.ToWindow(layer, new Point(90, 55), 320, 280);
        var outside = scope.ToWindow(layer, new Point(250, 200), 320, 280);
        scope.Window.MouseMove(start);
        var hand = layer.Cursor;
        scope.Window.MouseDown(start, MouseButton.Left);
        scope.Window.MouseMove(end);
        Assert.NotSame(hand, layer.Cursor);
        var ibeam = layer.Cursor;
        scope.Window.MouseUp(outside, MouseButton.Left);
        Assert.Same(ibeam, layer.Cursor);
        scope.Window.MouseMove(start);
        Assert.Same(hand, layer.Cursor);
        Assert.Equal(1, pdf.CurrentPage);
    });

    [Fact(SkipUnless = nameof(IsRealRendering), Skip = "実ポインタ検証にはFUMILUME_E2E_RENDER=1を指定してください。")]
    public void DragStartingOnTextlessLinkClearsExistingSelection() => fixture.Run(() =>
    {
        using var scope = new Scope();
        var pdf = scope.Open(Pdf);
        var layer = scope.LayerFor(1);
        var textStart = scope.ToWindow(layer, new Point(45, 55), 320, 280);
        var textEnd = scope.ToWindow(layer, new Point(90, 55), 320, 280);
        scope.Window.MouseDown(textStart, MouseButton.Left);
        scope.Window.MouseMove(textEnd);
        scope.Window.MouseUp(textEnd, MouseButton.Left);
        Assert.True(pdf.HasTextSelection);
        // 文字のないリンク部分で押して 4 DIP 以上動かして離す。リンクはたどらず、既存の選択は解除される。
        var linkOnly = scope.ToWindow(layer, new Point(180, 50), 320, 280);
        var away = scope.ToWindow(layer, new Point(250, 200), 320, 280);
        scope.Window.MouseDown(linkOnly, MouseButton.Left);
        scope.Window.MouseMove(away);
        scope.Window.MouseUp(away, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        Pump(pdf.WhenIdleAsync());
        Assert.False(pdf.HasTextSelection);
        Assert.Equal(1, pdf.CurrentPage);
    });

    [Fact(SkipUnless = nameof(IsRealRendering), Skip = "実ポインタ検証にはFUMILUME_E2E_RENDER=1を指定してください。")]
    public void CropBoxRotatedPageLinkIsFollowed() => fixture.Run(() =>
    {
        using var scope = new Scope();
        var pdf = scope.Open(Pdf);
        Pump(pdf.NavigateAsync(2));
        scope.Settle(2);
        var layer = scope.LayerFor(2);
        // CropBox [20 20 300 260] と Rotate 90 の表示は 240x280。PDF 座標 (50,230) は (x-20, y-20) から (y, x) へ写る。
        var point = scope.ToWindow(layer, new Point(230 - 20, 50 - 20), 240, 280);
        scope.Window.MouseMove(point);
        scope.Window.MouseDown(point, MouseButton.Left);
        scope.Window.MouseUp(point, MouseButton.Left);
        scope.WaitUntil(() => pdf.CurrentPage == 4 && pdf.ScrollRequest is null && scope.TargetOffset(4) is not null);
        Assert.InRange(scope.TargetOffset(4)!.Value, ExpectedOffset(scope, 4) - 3, ExpectedOffset(scope, 4) + 3);
    });

    private static double ExpectedOffset(Scope scope, int pageNumber)
        => 12 - 180.0 / 280 * scope.LayerFor(pageNumber).Bounds.Height;

    private sealed class Scope : IDisposable
    {
        private readonly string _storage = Path.Combine(Path.GetTempPath(), "Codex", "Fumilume",
            "pdf-link-e2e", $"e2e-{Guid.NewGuid():N}");

        public MainWindow Window { get; }
        public MainWindowViewModel ViewModel { get; }

        public Scope()
        {
            Directory.CreateDirectory(_storage);
            AppStoragePaths.OverrideDirectory(_storage);
            Window = new MainWindow(new AppSettings { RestoreSession = false, CheckUpdatesOnStartup = false });
            ViewModel = (MainWindowViewModel)Window.DataContext!;
            Window.Show();
            Dispatcher.UIThread.RunJobs();
        }

        public PdfDocumentViewModel Open(byte[] bytes)
        {
            Pump(ViewModel.OpenPathsAsync([PdfLinkFixture.Write(_storage, "link.pdf", bytes)]));
            var pdf = ViewModel.SelectedPdf!;
            Pump(pdf.ActualSizeCommand.ExecuteAsync(null));
            Settle(1);
            return pdf;
        }

        public PdfTextSelectionLayer LayerFor(int pageNumber)
            => Window.GetVisualDescendants().OfType<PdfTextSelectionLayer>()
                .First(layer => layer.Page is { } page && page.Number == pageNumber
                    && ReferenceEquals(page.Owner, ViewModel.SelectedPdf));

        public Point ToWindow(PdfTextSelectionLayer layer, Point displayPoint, double pageWidth, double pageHeight)
            => layer.TranslatePoint(new Point(displayPoint.X * layer.Bounds.Width / pageWidth,
                displayPoint.Y * layer.Bounds.Height / pageHeight), Window)!.Value;

        /// <summary>移動先ページの上端のスクロール表示領域内での縦位置。ページがまだ表示されていなければ null。</summary>
        public double? TargetOffset(int pageNumber)
        {
            var layer = Window.GetVisualDescendants().OfType<PdfTextSelectionLayer>().FirstOrDefault(candidate =>
                candidate.Page is { } page && page.Number == pageNumber && ReferenceEquals(page.Owner, ViewModel.SelectedPdf));
            var scroll = layer?.GetVisualAncestors().OfType<ScrollViewer>().FirstOrDefault();
            return layer is null || scroll is null ? null : layer.TranslatePoint(default, scroll)?.Y;
        }

        public void Settle(int pageNumber)
            => WaitUntil(() => ViewModel.SelectedPdf is { IsLoading: false, ScrollRequest: null } pdf
                && pdf.GetPage(pageNumber) is { Image: not null, TextPage: not null } page
                && Window.GetVisualDescendants().OfType<PdfTextSelectionLayer>().Any(layer =>
                    ReferenceEquals(layer.Page, page) && Math.Abs(layer.Bounds.Width - page.Width) <= 1
                    && Math.Abs(layer.Bounds.Height - page.Height) <= 1));

        public void WaitUntil(Func<bool> condition)
        {
            var timer = Stopwatch.StartNew();
            while (timer.Elapsed < TimeSpan.FromSeconds(30))
            {
                Dispatcher.UIThread.RunJobs();
                Window.UpdateLayout();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick(3);
                Dispatcher.UIThread.RunJobs();
                if (condition() && ViewModel.SelectedPdf!.WhenIdleAsync().IsCompleted)
                {
                    Window.UpdateLayout();
                    return;
                }
                Thread.Yield();
            }
            Assert.Fail("PDFの描画とスクロールが30秒以内に安定しませんでした。");
        }

        public void Dispose()
        {
            ViewModel.Options.RestoreSession = true;
            Window.Close();
            Dispatcher.UIThread.RunJobs();
            AppStoragePaths.OverrideDirectory(null);
            // 清掃は実行担当が対象を確認してPrunletで行う。
        }
    }
}
