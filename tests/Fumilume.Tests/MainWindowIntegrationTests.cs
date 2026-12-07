using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.TextInput;
using Avalonia.Input.Platform;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using AvaloniaEdit.Indentation.CSharp;
using AvaloniaEdit.Search;
using Fumilume.Models;
using Fumilume.Services;
using Fumilume.ViewModels;
using Fumilume.Views;

namespace Fumilume.Tests;

/// <summary>
/// メインウィンドウを実際に組み立てて動かす検証。
///
/// XAML の読み込み失敗、テンプレートの取り違え、設定タブとエディタの出し分けは
/// ビューモデル単体のテストでは捕まらないため、ここで実ツリーを作って確かめる。
/// </summary>
[Collection(HeadlessAppCollection.Name)]
public sealed class MainWindowIntegrationTests(HeadlessAppFixture fixture)
{
    [Fact(Skip = "実描画E2E: FUMILUME_E2E_RENDER=1 で個別実行",
        SkipType = typeof(HeadlessAppFixture), SkipUnless = nameof(HeadlessAppFixture.UsesSkia))]
    public void SearchPanelCloseButtonClosesSearchAndReplacement() => fixture.Run(() =>
    {
        using var scope = new WindowScope();
        var editor = scope.Window.FindControl<TextEditor>("Editor")!;
        editor.Text = "検索対象の本文";
        foreach (var replace in new[] { false, true })
        foreach (var (pattern, regex, focusEditor) in new[] { ("検索", false, false), ("", false, false),
            ("見つからない", false, false), ("[", true, false), ("検索", false, true) })
        {
            scope.Window.RequestedThemeVariant = focusEditor ? ThemeVariant.Dark : ThemeVariant.Light;
            scope.ViewModel.Options.SearchUseRegex = regex;
            scope.Window.KeyPress(replace ? Key.H : Key.F, RawInputModifiers.Control, default, null);
            Dispatcher.UIThread.RunJobs();
            scope.Window.UpdateLayout();
            if (focusEditor) editor.TextArea.Focus();
            var panel = Assert.Single(editor.GetVisualDescendants().OfType<SearchPanel>());
            Assert.True(panel.IsOpened);
            Assert.Equal(replace, panel.IsReplaceMode);
            panel.SearchPattern = pattern;
            Dispatcher.UIThread.RunJobs();
            scope.Window.UpdateLayout();
            var close = Assert.Single(panel.GetVisualDescendants().OfType<Button>(),
                button => Avalonia.Automation.AutomationProperties.GetAutomationId(button) == "CloseSearchPanelButton");
            Assert.True(close.IsEffectivelyEnabled, "閉じるボタンが無効になっています");
            var point = close.TranslatePoint(new Point(close.Bounds.Width / 2, close.Bounds.Height / 2), scope.Window)!.Value;
            AvaloniaHeadlessPlatform.ForceRenderTimerTick(3);
            var artifact = $"search-{replace}-{regex}-{pattern.Length}{(focusEditor ? "-dark-editor-focus" : "")}";
            CaptureSearchPanel(scope.Window, $"{artifact}-open.png");
            scope.Window.MouseDown(point, MouseButton.Left);
            scope.Window.MouseUp(point, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            CaptureSearchPanel(scope.Window, $"{artifact}-closed.png");
            Assert.True(panel.IsClosed, $"閉じるボタンで閉じません: replace={replace}, pattern={pattern}");
            Assert.DoesNotContain(panel, editor.GetVisualDescendants());
            Assert.True(editor.TextArea.IsKeyboardFocusWithin);
            Assert.Equal("検索対象の本文", editor.Text);
            scope.Window.KeyPress(Key.F, RawInputModifiers.Control, default, null);
            Dispatcher.UIThread.RunJobs();
            Assert.Contains(panel, editor.GetVisualDescendants());
            Assert.True(panel.IsOpened);
            scope.Window.KeyPress(Key.Escape, RawInputModifiers.None, default, null);
            Dispatcher.UIThread.RunJobs();
            Assert.True(panel.IsClosed);
        }

        static void CaptureSearchPanel(Window window, string filename)
        {
            var directory = Environment.GetEnvironmentVariable("FUMILUME_E2E_ARTIFACTS");
            if (string.IsNullOrEmpty(directory)) return;
            Directory.CreateDirectory(directory);
            AvaloniaHeadlessPlatform.ForceRenderTimerTick(3);
            using var frame = window.CaptureRenderedFrame();
            Assert.NotNull(frame);
            frame.Save(Path.Combine(directory, filename), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
        }
    });
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FileDropOpensUnknownAndExtensionlessFilesWithoutInsertingText(bool enableTextDragDrop) => fixture.Run(() =>
    {
        using var scope = new WindowScope();
        var editor = scope.Window.FindControl<TextEditor>("Editor")!;
        scope.ViewModel.Options.EnableTextDragDrop = enableTextDragDrop;
        Assert.True(DragDrop.GetAllowDrop(editor.TextArea));
        var original = scope.ViewModel.SelectedDocument!;
        using var data = new DataTransfer();
        foreach (var name in new[] { "sample.unlisted-format", "no-extension" })
        {
            var path = Path.Combine(scope.StoragePath, name);
            File.WriteAllText(path, "ドロップした文書");
            var file = scope.Window.StorageProvider.TryGetFileFromPathAsync(new Uri(path)).GetAwaiter().GetResult();
            data.Add(DataTransferItem.CreateFile(Assert.IsAssignableFrom<Avalonia.Platform.Storage.IStorageFile>(file)));
        }
        data.Add(DataTransferItem.CreateText("挿入しない文字列"));

        Assert.True(DragDrop.GetAllowDrop(scope.Window));
        var over = new DragEventArgs(DragDrop.DragOverEvent, data, editor.TextArea, default, KeyModifiers.None)
        {
            DragEffects = DragDropEffects.Copy | DragDropEffects.Move,
        };
        editor.TextArea.RaiseEvent(over);
        Assert.True(over.Handled);
        Assert.Equal(DragDropEffects.Copy, over.DragEffects);

        void DropFiles()
        {
            var drop = new DragEventArgs(DragDrop.DropEvent, data, editor.TextArea, default, KeyModifiers.None)
            {
                DragEffects = DragDropEffects.Copy,
            };
            editor.TextArea.RaiseEvent(drop);
            Assert.True(drop.Handled);
            var timeout = System.Diagnostics.Stopwatch.StartNew();
            while (scope.ViewModel.SelectedDocument?.FilePath != Path.Combine(scope.StoragePath, "no-extension")
                && timeout.Elapsed < TimeSpan.FromSeconds(10))
            {
                Dispatcher.UIThread.RunJobs();
                Thread.Yield();
            }
        }

        DropFiles();
        Assert.Equal(2, scope.ViewModel.Documents.Count(document => document.FilePath is not null));
        Assert.All(scope.ViewModel.Documents.Where(document => document.FilePath is not null),
            document => Assert.Equal("ドロップした文書", document.Text));
        Assert.Equal(string.Empty, original.Text);
        var opened = scope.ViewModel.SelectedDocument;
        scope.ViewModel.SelectedTab = original;
        DropFiles();
        Assert.Same(opened, scope.ViewModel.SelectedDocument);
        Assert.Equal(2, scope.ViewModel.Documents.Count(document => document.FilePath is not null));
    });

    [Fact]
    public void FileDropRejectsFoldersAndLeavesPlainTextToTheEditor() => fixture.Run(() =>
    {
        using var scope = new WindowScope();
        using var folders = new DataTransfer();
        var folder = scope.Window.StorageProvider.TryGetFolderFromPathAsync(new Uri(scope.StoragePath)).GetAwaiter().GetResult();
        folders.Add(DataTransferItem.CreateFile(Assert.IsAssignableFrom<Avalonia.Platform.Storage.IStorageFolder>(folder)));
        foreach (var routedEvent in new[] { DragDrop.DragEnterEvent, DragDrop.DragOverEvent, DragDrop.DropEvent })
        {
            var args = new DragEventArgs(routedEvent, folders, scope.Window, default, KeyModifiers.None)
            {
                DragEffects = DragDropEffects.Copy,
            };
            scope.Window.RaiseEvent(args);
            Assert.True(args.Handled);
            Assert.Equal(DragDropEffects.None, args.DragEffects);
        }

        using var text = new DataTransfer();
        text.Add(DataTransferItem.CreateText("文字列"));
        var textDrop = new DragEventArgs(DragDrop.DropEvent, text, scope.Window, default, KeyModifiers.None);
        scope.Window.RaiseEvent(textDrop);
        Assert.False(textDrop.Handled);
        Assert.Single(scope.ViewModel.Documents);
    });

    [Fact]
    public void WindowLoadsWithADocumentTabAndAnEditor() => fixture.Run(() =>
    {
        using var scope = new WindowScope();

        Assert.NotNull(scope.Window.FindControl<TextEditor>("Editor"));
        Assert.Single(scope.ViewModel.Documents);
        Assert.True(scope.ViewModel.IsDocumentSelected);
        Assert.False(scope.ViewModel.IsSettingsSelected);
    });

    [Fact]
    public void NewOpenAndSettingsActionsAreInTheDocumentToolbar() => fixture.Run(() =>
    {
        using var scope = new WindowScope();

        var toolbar = scope.Window.FindControl<Grid>("DocumentToolbar");
        var sidePanel = scope.Window.FindControl<Grid>("SidePanelRoot");
        var open = scope.Window.FindControl<Button>("OpenToolbarButton");
        var create = scope.Window.FindControl<Button>("NewDocumentToolbarButton");
        var settings = scope.Window.FindControl<Button>("SettingsToolbarButton");

        Assert.NotNull(toolbar);
        Assert.NotNull(sidePanel);
        Assert.NotNull(open);
        Assert.NotNull(create);
        Assert.Contains(create, toolbar.GetVisualDescendants());
        Assert.DoesNotContain(create, sidePanel.GetVisualDescendants());
        Assert.Same(scope.ViewModel.NewDocumentCommand, create.Command);
        Assert.Same(create.Parent, open.Parent);
        Assert.True(create.Bounds.X < open.Bounds.X);
        Assert.NotNull(settings);
        Assert.Contains(open, toolbar.GetVisualDescendants());
        Assert.Contains(settings, toolbar.GetVisualDescendants());
        Assert.DoesNotContain(open, sidePanel.GetVisualDescendants());
        Assert.DoesNotContain(settings, sidePanel.GetVisualDescendants());
        Assert.Same(scope.ViewModel.OpenCommand, open.Command);
        Assert.Same(scope.ViewModel.OpenSettingsCommand, settings.Command);
    });

    /// <summary>連続表示の中の、指定ページの画像（そのページを描く Image）。</summary>
    private static Image? PageImage(MainWindow window, PdfDocumentViewModel pdf, int number)
        => window.GetVisualDescendants().OfType<Image>().FirstOrDefault(image =>
            image.DataContext is PdfPageViewModel page && ReferenceEquals(page.Owner, pdf) && page.Number == number);

    /// <summary>
    /// ビューポートの通知・位置の要求・描画の連鎖が落ち着くまで、レイアウトとジョブを繰り返す。
    /// </summary>
    private static void SettleLayout(MainWindow window)
    {
        for (var round = 0; round < 8; round++)
        {
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [Fact]
    public void PdfFitsTheViewportAndExposesFitButtonsBesideZoom() => fixture.Run(() =>
    {
        using var scope = new WindowScope(width: 1100, height: 750);
        using var pdf = new PdfDocumentViewModel(@"C:\tmp\guide.pdf",
            new PdfDocumentViewModelTests.StubPdfRenderer(2), _ => Task.CompletedTask);
        scope.ViewModel.Tabs.Add(pdf);
        scope.ViewModel.SelectedTab = pdf;
        SettleLayout(scope.Window);

        var viewer = scope.Window.FindControl<ScrollViewer>("PdfScrollViewer")!;
        // 全ページ共通の倍率なので、最も幅の広いページ（2 ページ目）が表示幅に収まる。
        var image = PageImage(scope.Window, pdf, 2)!;
        var zoom = scope.Window.FindControl<Button>("PdfZoomButton")!;
        var height = scope.Window.FindControl<Button>("PdfFitHeightButton")!;
        var width = scope.Window.FindControl<Button>("PdfFitWidthButton")!;
        Assert.True(viewer.IsEffectivelyVisible);
        Assert.Same(pdf.FitHeightCommand, height.Command);
        Assert.Same(pdf.FitWidthCommand, width.Command);
        Assert.Same(zoom.Parent, height.Parent);
        Assert.Same(zoom.Parent, width.Parent);
        Assert.True(height.Bounds.X > zoom.Bounds.X);
        Assert.True(width.Bounds.X > height.Bounds.X);
        Assert.Equal(PdfZoomMode.FitWidth, pdf.ZoomMode);
        Assert.InRange(Math.Abs(image.Bounds.Width + 48 - viewer.Viewport.Width), 0, 1);
        Assert.InRange(viewer.Extent.Width - viewer.Viewport.Width, 0, 1);
        // 縦のスクロールバーは常に表示し、フィットの表示幅が出入りで振動しないようにする。
        Assert.Equal(Avalonia.Controls.Primitives.ScrollBarVisibility.Visible, viewer.VerticalScrollBarVisibility);

        var originalWidth = image.Bounds.Width;
        scope.Window.Width = 950;
        SettleLayout(scope.Window);
        Assert.True(image.Bounds.Width < originalWidth);
        Assert.InRange(Math.Abs(image.Bounds.Width + 48 - viewer.Viewport.Width), 0, 1);

        height.Command!.Execute(null);
        SettleLayout(scope.Window);
        Assert.Equal(PdfZoomMode.FitHeight, pdf.ZoomMode);
        // 高さに合わせると、最も高いページ（1 ページ目）が表示高さに収まる。
        var tallest = PageImage(scope.Window, pdf, 1)!;
        Assert.InRange(Math.Abs(tallest.Bounds.Height + 48 - viewer.Viewport.Height), 0, 1);
        scope.Window.Height = 650;
        SettleLayout(scope.Window);
        Assert.InRange(Math.Abs(tallest.Bounds.Height + 48 - viewer.Viewport.Height), 0, 1);

        var state = scope.ViewModel.CaptureSession().Tabs.Single(tab => tab.Kind == SessionTabKinds.Pdf);
        Assert.Equal("FitHeight", state.PdfZoomMode);
        Assert.Equal(1, state.PdfPage);
        Assert.True(SessionStateService.Save(new SessionState { Tabs = [new SessionTabState { Kind = state.Kind, FilePath = state.FilePath, PdfZoomMode = state.PdfZoomMode, PdfZoom = state.PdfZoom, PdfPage = 2, PdfPageOffset = 0.25 }] }));
        var saved = Assert.Single(SessionStateService.Load().Tabs);
        Assert.Equal("FitHeight", saved.PdfZoomMode);
        Assert.Equal(2, saved.PdfPage);
        Assert.Equal(0.25, saved.PdfPageOffset);
        scope.ViewModel.OpenCommandPaletteCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        Assert.Contains(scope.ViewModel.CommandPaletteResults, entry => entry.Title == "PDF を幅に合わせる");
        Assert.Contains(scope.ViewModel.CommandPaletteResults, entry => entry.Title == "PDF の指定ページへ移動");
    });

    [Fact]
    public void SwitchingPdfTabsRecalculatesFitWithoutAWindowResize() => fixture.Run(() =>
    {
        using var scope = new WindowScope();
        using var first = new PdfDocumentViewModel(@"C:\tmp\first.pdf",
            new PdfDocumentViewModelTests.StubPdfRenderer(2), _ => Task.CompletedTask);
        using var second = new PdfDocumentViewModel(@"C:\tmp\second.pdf",
            new PdfDocumentViewModelTests.StubPdfRenderer(2), _ => Task.CompletedTask);
        MainWindowE2ETestHelper.Pump(second.RestoreViewAsync(PdfZoomMode.FitWidth, null, 1, 0));
        scope.ViewModel.Tabs.Add(first);
        scope.ViewModel.Tabs.Add(second);
        scope.ViewModel.SelectedTab = first;
        SettleLayout(scope.Window);
        scope.ViewModel.SelectedTab = second;
        SettleLayout(scope.Window);

        var viewer = scope.Window.FindControl<ScrollViewer>("PdfScrollViewer")!;
        var image = PageImage(scope.Window, second, 2)!;
        Assert.Same(second.GetPage(2)!.Image, image.Source);
        Assert.InRange(Math.Abs(image.Bounds.Width + 48 - viewer.Viewport.Width), 0, 1);
        Assert.Equal(0.75, second.GetPage(2)!.Height / second.GetPage(2)!.Width, precision: 10);
        Assert.Equal(2, second.CurrentPage);
    });

    /// <summary>ScrollViewer は全 PDF タブで共有する。タブを往復しても、それぞれの位置を ViewModel の位置から戻す。</summary>
    [Fact]
    public void EachPdfTabKeepsItsOwnScrollPositionOnTheSharedScrollViewer() => fixture.Run(() =>
    {
        using var scope = new WindowScope();
        // 短い PDF と長い PDF。長い方の位置は、短い方の限界より先へ送る。
        using var first = new PdfDocumentViewModel(@"C:\tmp\first.pdf",
            new PdfDocumentViewModelTests.StubPdfRenderer(3), _ => Task.CompletedTask);
        using var second = new PdfDocumentViewModel(@"C:\tmp\second.pdf",
            new PdfDocumentViewModelTests.StubPdfRenderer(30), _ => Task.CompletedTask);
        scope.ViewModel.Tabs.Add(first);
        scope.ViewModel.Tabs.Add(second);
        scope.ViewModel.SelectedTab = first;
        SettleLayout(scope.Window);
        var viewer = scope.Window.FindControl<ScrollViewer>("PdfScrollViewer")!;
        viewer.Offset = new Vector(0, 120);
        SettleLayout(scope.Window);
        var firstPage = first.CurrentPage;
        Assert.Equal(120, viewer.Offset.Y, precision: 3);
        var shortExtent = viewer.Extent.Height;

        scope.ViewModel.SelectedTab = second;
        SettleLayout(scope.Window);
        Assert.Equal(0, viewer.Offset.Y, precision: 3);
        Assert.True(viewer.Extent.Height > shortExtent);
        viewer.Offset = new Vector(0, shortExtent + 600);
        SettleLayout(scope.Window);
        var secondOffset = viewer.Offset.Y;
        var secondPage = second.CurrentPage;
        Assert.True(secondOffset > shortExtent);

        scope.ViewModel.SelectedTab = first;
        SettleLayout(scope.Window);
        Assert.Equal(120, viewer.Offset.Y, precision: 3);
        Assert.Equal(firstPage, first.CurrentPage);
        scope.ViewModel.SelectedTab = second;
        SettleLayout(scope.Window);
        Assert.Equal(secondOffset, viewer.Offset.Y, precision: 3);
        Assert.Equal(secondPage, second.CurrentPage);
    });

    [Fact]
    public void PdfKeysPageInputAndToolbarMoveThroughThePages() => fixture.Run(() =>
    {
        using var scope = new WindowScope();
        using var pdf = new PdfDocumentViewModel(@"C:\tmp\keys.pdf",
            new PdfDocumentViewModelTests.StubPdfRenderer(10), _ => Task.CompletedTask);
        scope.ViewModel.Tabs.Add(pdf);
        scope.ViewModel.SelectedTab = pdf;
        SettleLayout(scope.Window);
        var viewer = scope.Window.FindControl<ScrollViewer>("PdfScrollViewer")!;
        var input = scope.Window.FindControl<TextBox>("PdfPageInput")!;
        Assert.Equal("1", input.Text);
        // PDF タブを選ぶと表示部分へフォーカスが移り、キー操作をそのまま受けられる。
        Assert.True(viewer.Focusable);
        Assert.True(viewer.IsFocused);

        scope.Window.KeyPress(Key.PageDown, RawInputModifiers.None, default, null);
        SettleLayout(scope.Window);
        Assert.InRange(viewer.Offset.Y, viewer.Viewport.Height * 0.85, viewer.Viewport.Height * 0.95);
        scope.Window.KeyPress(Key.PageUp, RawInputModifiers.None, default, null);
        SettleLayout(scope.Window);
        Assert.Equal(0, viewer.Offset.Y, precision: 3);

        scope.Window.KeyPress(Key.End, RawInputModifiers.None, default, null);
        SettleLayout(scope.Window);
        Assert.Equal(10, pdf.CurrentPage);
        Assert.Equal("10", input.Text);
        scope.Window.KeyPress(Key.Home, RawInputModifiers.None, default, null);
        SettleLayout(scope.Window);
        Assert.Equal(1, pdf.CurrentPage);

        input.Focus();
        input.Text = "5";
        scope.Window.KeyPress(Key.Enter, RawInputModifiers.None, default, null);
        SettleLayout(scope.Window);
        Assert.Equal(5, pdf.CurrentPage);
        Assert.Equal("5", input.Text);
        Assert.True(viewer.Offset.Y > 0);
        // Enter の後は入力欄からフォーカスを戻す（次の Space が番号欄へ入らないように）。
        Assert.False(input.IsFocused);
        Assert.True(viewer.IsFocused);

        // 範囲外は端へ丸める。数字でない入力は、現在のページへ戻す。
        input.Focus();
        input.Text = "99";
        scope.Window.KeyPress(Key.Enter, RawInputModifiers.None, default, null);
        SettleLayout(scope.Window);
        Assert.Equal(10, pdf.CurrentPage);
        input.Focus();
        input.Text = "abc";
        scope.Window.KeyPress(Key.Enter, RawInputModifiers.None, default, null);
        SettleLayout(scope.Window);
        Assert.Equal(10, pdf.CurrentPage);
        Assert.Equal("10", input.Text);

        // 入力欄にフォーカスがあるあいだは、Home などをスクロールに使わない。
        input.Focus();
        var before = viewer.Offset.Y;
        scope.Window.KeyPress(Key.Home, RawInputModifiers.None, default, null);
        SettleLayout(scope.Window);
        Assert.Equal(before, viewer.Offset.Y, precision: 3);

        // 前後のボタンは、そのページの先頭へスクロールする。
        pdf.PreviousPageCommand.Execute(null);
        SettleLayout(scope.Window);
        Assert.Equal(9, pdf.CurrentPage);
    });

    [Fact]
    public void PdfSelectionKeepsTextEditingAndSavingCommandsDisabled() => fixture.Run(() =>
    {
        using var scope = new WindowScope();
        using var pdf = new PdfDocumentViewModel(@"C:\tmp\readonly.pdf",
            new PdfDocumentViewModelTests.StubPdfRenderer(2), _ => Task.CompletedTask);
        scope.ViewModel.Tabs.Add(pdf);
        scope.ViewModel.SelectedTab = pdf;
        SettleLayout(scope.Window);

        Assert.True(scope.ViewModel.IsPdfSelected);
        Assert.Null(scope.ViewModel.SelectedDocument);
        Assert.False(scope.ViewModel.SaveCommand.CanExecute(null));
        Assert.False(scope.ViewModel.GoToLineCommand.CanExecute(null));
        Assert.False(scope.ViewModel.CopyPdfSelectionCommand.CanExecute(null));
    });

    [Fact]
    public void OpeningSettingsShowsTheSettingsViewAndHidesTheEditor() => fixture.Run(() =>
    {
        using var scope = new WindowScope();

        scope.ViewModel.OpenSettingsCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();

        var settingsView = scope.Window.GetVisualDescendants().OfType<SettingsView>().SingleOrDefault();
        Assert.NotNull(settingsView);
        Assert.True(settingsView.IsEffectivelyVisible);
        Assert.IsType<SettingsTabViewModel>(settingsView.DataContext);

        // エディタ側は行ごと隠れる（設定タブの裏で編集領域が生きていると誤操作の元になる）。
        var editor = scope.Window.FindControl<TextEditor>("Editor");
        Assert.NotNull(editor);
        Assert.False(editor.IsEffectivelyVisible);
    });

    [Fact]
    public void SwitchingBackToADocumentRestoresTheEditor() => fixture.Run(() =>
    {
        using var scope = new WindowScope();
        var document = scope.ViewModel.Documents.Single();

        scope.ViewModel.OpenSettingsCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        scope.ViewModel.SelectedTab = document;
        Dispatcher.UIThread.RunJobs();

        var editor = scope.Window.FindControl<TextEditor>("Editor");
        Assert.NotNull(editor);
        Assert.True(editor.IsEffectivelyVisible);
        Assert.Same(document.EditorDocument, editor.Document);
    });

    [Fact]
    public void TabListShowsBothDocumentAndSettingsEntries() => fixture.Run(() =>
    {
        using var scope = new WindowScope();

        scope.ViewModel.OpenSettingsCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();

        var tabList = scope.Window.GetVisualDescendants()
            .OfType<ListBox>()
            .Single(list => list.Classes.Contains("workspacetabs"));

        Assert.Equal(2, tabList.ItemCount);
    });

    /// <summary>
    /// 横タブ 1 枚の「ピン留め」「閉じる」の入口と、固定中の見た目。
    ///
    /// ピン留めは常時表示のボタンではなく、行の右クリックメニュー（姉妹アプリ Kiriha と同じ作り）から行う。
    /// 固定タブは末尾が閉じるボタンの代わりにピンの目印（Path）になるので、
    /// 「未固定は閉じるボタン、固定はピンの目印」の切り替えまで実ツリーで確かめる。
    /// 右クリックは実際のマウス入力で起こし、表示された MenuFlyout の項目を検査する。
    /// </summary>
    [Fact]
    public void TabRowsOfferPinAndCloseInTheContextMenuAndShowPinnedState() => fixture.Run(() =>
    {
        using var scope = new WindowScope();
        Dispatcher.UIThread.RunJobs();

        var document = scope.ViewModel.SelectedDocument!;
        var row = FindTabRow(scope.Window, document);
        var flyout = RightClick(scope.Window, row);

        // 右クリックメニュー: 先頭が新しいタブ、続いて状態で文言が変わるピン留め、閉じる。
        // 項目の順序・有効条件の全体は ContextMenuTests が確かめる。
        var pinItem = MenuItemOf(flyout, "タブをピン留め");
        var closeItem = MenuItemOf(flyout, "タブを閉じる");
        Assert.Equal("新しいタブを右に開く", FlyoutLayout(flyout.Items)[0]);
        Assert.Equal("-", FlyoutLayout(flyout.Items)[1]);
        Assert.Equal("タブをピン留め", FlyoutLayout(flyout.Items)[2]);
        Assert.True(pinItem.IsEnabled);
        Assert.Equal(new KeyGesture(Key.W, KeyModifiers.Control), closeItem.InputGesture);
        flyout.Hide();

        // 常時表示のピンボタンは持たない。未固定では閉じるボタンが出て、ピンの目印は出ない。
        Assert.DoesNotContain(scope.Window.GetVisualDescendants().OfType<Button>(),
            button => button.Classes.Contains("tabpin"));
        var close = row.GetVisualDescendants().OfType<Button>().Single(button => button.Classes.Contains("tabclose"));
        var mark = row.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Path>()
            .Single(path => path.Classes.Contains("pinmark"));
        Assert.Same(document.CloseTabCommand, close.Command);
        Assert.True(close.IsEffectivelyVisible);
        Assert.False(mark.IsEffectivelyVisible);

        // メニューの項目で固定する。固定中は閉じるボタンが隠れ、ピンの目印が出る。
        ClickMenuItem(pinItem);

        Assert.True(document.IsPinned);
        Assert.False(close.IsEffectivelyVisible);
        Assert.True(mark.IsEffectivelyVisible);
        Assert.Equal("ピン留めを解除", ToolTip.GetTip(mark));
        // 横タブではベールと左端のバーを持たず、ピンの印だけで固定を示す。
        Assert.DoesNotContain(row.Children.OfType<Border>(), border => border.IsVisible);

        // もう一度右クリックすると文言が「ピン留めを解除」になり、選ぶと解除。閉じるボタンが戻る。
        var pinnedFlyout = RightClick(scope.Window, row);
        var unpinItem = MenuItemOf(pinnedFlyout, "ピン留めを解除");
        ClickMenuItem(unpinItem);

        Assert.False(document.IsPinned);
        Assert.True(close.IsEffectivelyVisible);
        Assert.False(mark.IsEffectivelyVisible);
        Assert.DoesNotContain(row.Children.OfType<Border>(), border => border.IsVisible);
    });

    [Fact]
    public void SettingsTabRowHasNoPinMenuItemAndStaysClosable() => fixture.Run(() =>
    {
        using var scope = new WindowScope();
        scope.ViewModel.OpenSettingsCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();

        var settings = scope.ViewModel.Tabs.Single(tab => tab.IsSettingsTab);
        var row = FindTabRow(scope.Window, settings);
        var flyout = RightClick(scope.Window, row);

        // 設定タブはピン留めできない（CanPin=false）。項目ごと出さず、閉じる手段は残る。
        Assert.False(settings.CanPin);
        Assert.DoesNotContain(flyout.Items.OfType<MenuItem>(), item => item.Header as string is "タブをピン留め" or "ピン留めを解除");
        Assert.Contains(flyout.Items.OfType<MenuItem>(), item => item.Header as string == "タブを閉じる");
        var close = row.GetVisualDescendants().OfType<Button>().Single(button => button.Classes.Contains("tabclose"));
        Assert.True(close.IsEffectivelyVisible);
    });

    /// <summary>
    /// 行と余白の右クリック（実際のマウス入力）が、それぞれのメニューを出す。タブ一覧の余白は新しいタブと閉じたタブを開く。
    /// </summary>
    [Fact]
    public void RightClickOnTabRowsAndBlankSpaceShowsTheirOwnMenus() => fixture.Run(() =>
    {
        using var scope = new WindowScope(shell: new FakeShellFileService(Path.Combine(Path.GetTempPath(), "unused")));
        var paths = WriteFiles(scope, "b.txt", "a.txt");
        MainWindowE2ETestHelper.Pump(scope.ViewModel.OpenPathsAsync(paths));
        scope.Window.UpdateLayout();
        var tabList = TabList(scope.Window);

        // 余白（タブの右）。
        var blank = RightClick(scope.Window, tabList, new Point(tabList.Bounds.Width - 6, tabList.Bounds.Height / 2));
        Assert.Equal(["新しいタブ", "閉じたタブを開く"], FlyoutLayout(blank.Items));
        Assert.Equal(new KeyGesture(Key.N, KeyModifiers.Control), MenuItemOf(blank, "新しいタブ").InputGesture);
        Assert.Equal(
            new KeyGesture(Key.T, KeyModifiers.Control | KeyModifiers.Shift), MenuItemOf(blank, "閉じたタブを開く").InputGesture);
        var tabCount = scope.ViewModel.Tabs.Count;
        ClickMenuItem(MenuItemOf(blank, "新しいタブ"));
        Assert.Equal(tabCount + 1, scope.ViewModel.Tabs.Count);
        blank.Hide();

        // 行。ファイルのあるタブにはファイル操作が付く。
        scope.Window.UpdateLayout();
        var fileTab = scope.ViewModel.Documents.Single(document => document.FilePath == paths[0]);
        var rowMenu = RightClick(scope.Window, FindTabRow(scope.Window, fileTab));
        var layout = FlyoutLayout(rowMenu.Items);
        Assert.Contains("切り取り", layout);
        Assert.Contains("エクスプローラーで表示", layout);
        var detail = MenuItemOf(rowMenu, "タブの詳細操作");
        Assert.Equal(19, detail.Items.Count);
        var recent = MenuItemOf(rowMenu, "最近閉じたタブ");
        var none = Assert.IsType<MenuItem>(Assert.Single(recent.Items));
        Assert.Equal("(なし)", none.Header);
        Assert.False(none.IsEnabled);
        rowMenu.Hide();
    });

    /// <summary>キーボード（メニューキー・Shift+F10）で起動したメニューは選択中のタブが対象。並べ替えても選択は保たれる。</summary>
    [Fact]
    public void KeyboardContextRequestTargetsTheSelectedTabAndSortingKeepsIt() => fixture.Run(() =>
    {
        using var scope = new WindowScope(shell: new FakeShellFileService(Path.Combine(Path.GetTempPath(), "unused")));
        var paths = WriteFiles(scope, "z.txt", "a.txt", "m.txt");
        MainWindowE2ETestHelper.Pump(scope.ViewModel.OpenPathsAsync(paths));
        scope.Window.UpdateLayout();
        var tabList = TabList(scope.Window);
        var last = scope.ViewModel.Documents.Single(document => document.FilePath == paths[2]);
        scope.ViewModel.SelectedTab = last;
        Dispatcher.UIThread.RunJobs();

        var before = scope.Window.ShownContextFlyout;
        tabList.RaiseEvent(new ContextRequestedEventArgs());
        PumpUntilNew(scope.Window, before);
        var flyout = scope.Window.ShownContextFlyout!;
        // 最後のタブなので右側のタブを閉じる対象が無い。
        Assert.False(MenuItemOf(flyout, "右側のタブを閉じる").IsEnabled);
        Assert.True(MenuItemOf(flyout, "他のタブを閉じる").IsEnabled);

        var sort = MenuItemOf(flyout, "タブの詳細操作").Items.OfType<MenuItem>().Single(item => item.Header as string == "名前順に並べ替え");
        ClickMenuItem(sort);

        Assert.Same(last, scope.ViewModel.SelectedTab);
        Assert.Same(last, tabList.SelectedItem);
        Assert.Equal(
            [paths[1], paths[2], paths[0]],
            scope.ViewModel.Documents.Select(document => document.FilePath));
        flyout.Hide();
    });

    [Fact]
    public void CtrlShiftTReopensTheLastClosedTab() => fixture.Run(() =>
    {
        using var scope = new WindowScope();
        var paths = WriteFiles(scope, "a.txt", "b.txt");
        MainWindowE2ETestHelper.Pump(scope.ViewModel.OpenPathsAsync(paths));
        var closed = scope.ViewModel.Documents.Single(document => document.FilePath == paths[1]);
        MainWindowE2ETestHelper.Pump(closed.CloseTabCommand.ExecuteAsync(null));
        Assert.DoesNotContain(scope.ViewModel.Documents, document => document.FilePath == paths[1]);

        scope.Window.KeyPress(Key.T, RawInputModifiers.Control | RawInputModifiers.Shift, default, null);
        PumpUntil(() => scope.ViewModel.Documents.Any(document => document.FilePath == paths[1]));

        Assert.Equal(paths[1], scope.ViewModel.SelectedDocument!.FilePath);
        Assert.Empty(scope.ViewModel.RecentClosedTabPaths);
    });

    /// <summary>フォルダツリーの右クリックはそのノードを選ぶが、ファイルは開かない（一時タブも作らない）。</summary>
    [Fact]
    public void RightClickInTheFolderTreeSelectsTheNodeWithoutOpeningFilesAndShowsItsMenu() => fixture.Run(() =>
    {
        var shell = new FakeShellFileService(Path.Combine(Path.GetTempPath(), "unused"));
        using var scope = new WindowScope(shell: shell);
        var paths = WriteFiles(scope, "a.txt");
        Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(paths[0])!, "sub"));
        MainWindowE2ETestHelper.Pump(scope.ViewModel.OpenFolderPathAsync(Path.GetDirectoryName(paths[0])!));
        scope.Window.UpdateLayout();
        var tree = scope.Window.FindControl<TreeView>("FolderTree")!;
        var file = scope.ViewModel.FolderRoots[0].Children.Single(node => !node.IsDirectory);
        var tabsBefore = scope.ViewModel.Tabs.ToArray();

        var item = tree.GetVisualDescendants().OfType<TreeViewItem>().First(candidate => ReferenceEquals(candidate.DataContext, file));
        var flyout = RightClick(scope.Window, item.GetVisualDescendants().OfType<Grid>().First());

        Assert.Same(file, scope.ViewModel.SelectedFolderNode);
        Assert.Equal(tabsBefore, scope.ViewModel.Tabs.ToArray());
        Assert.DoesNotContain(scope.ViewModel.Tabs, tab => tab.IsPreview);
        Assert.Contains("開く", FlyoutLayout(flyout.Items));
        Assert.Equal(new KeyGesture(Key.Enter), MenuItemOf(flyout, "開く").InputGesture);
        flyout.Hide();

        // 貼り付けは、クリップボードにファイルがあるときだけ有効（フォルダのノード）。
        var sub = scope.ViewModel.FolderRoots[0].Children.Single(node => node.IsDirectory);
        var subItem = tree.GetVisualDescendants().OfType<TreeViewItem>().First(candidate => ReferenceEquals(candidate.DataContext, sub));
        var withoutClipboard = RightClick(scope.Window, subItem.GetVisualDescendants().OfType<Grid>().First());
        Assert.False(MenuItemOf(withoutClipboard, "貼り付け").IsEnabled);
        withoutClipboard.Hide();
        MainWindowE2ETestHelper.Pump(shell.SetFileClipboardAsync([paths[0]], isCut: false));
        var withClipboard = RightClick(scope.Window, subItem.GetVisualDescendants().OfType<Grid>().First());
        Assert.True(MenuItemOf(withClipboard, "貼り付け").IsEnabled);
        withClipboard.Hide();

        // 余白は更新と折りたたみだけ。
        var blank = RightClick(scope.Window, tree, new Point(tree.Bounds.Width / 2, tree.Bounds.Height - 6));
        Assert.Equal(["最新の情報に更新", "すべて折りたたむ"], FlyoutLayout(blank.Items));
        blank.Hide();
        Assert.DoesNotContain(scope.ViewModel.Documents, document => document.FilePath is not null);
    });

    private static Button TabAction(Window window, string name) => window.FindControl<Button>(name)!;

    private static ScrollViewer TabScroller(Window window)
        => TabList(window).GetVisualDescendants().OfType<ScrollViewer>().First();

    private static void SettleTabStrip(Window window)
    {
        for (var i = 0; i < 3; i++)
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }
    }

    private static string[] OpenManyTabs(WindowScope scope, int count)
    {
        var paths = WriteFiles(scope, [.. Enumerable.Range(0, count).Select(index => $"tab{index}.txt")]);
        MainWindowE2ETestHelper.Pump(scope.ViewModel.OpenPathsAsync(paths));
        SettleTabStrip(scope.Window);
        return paths;
    }

    /// <summary>
    /// タブが収まるときは ‹ › が出ず、はみ出すと出る。押すと 1 タブ幅ずつ横へ送られ、端では無効になる。
    /// ＋は収まるときはタブのすぐ右、はみ出すときは列の右端（キャプションボタンの手前）に収まる。
    /// </summary>
    [Fact]
    public void TabStripShowsScrollButtonsOnlyWhenTabsOverflowAndScrollsByOneTab() => fixture.Run(() =>
    {
        using var scope = new WindowScope(720, 560);
        SettleTabStrip(scope.Window);
        var (previous, next, add) = (TabAction(scope.Window, "TabScrollLeftButton"), TabAction(scope.Window, "TabScrollRightButton"), TabAction(scope.Window, "NewTabButton"));
        var tabList = TabList(scope.Window);
        Assert.False(previous.IsEffectivelyVisible);
        Assert.False(next.IsEffectivelyVisible);
        Assert.True(add.IsEffectivelyVisible);
        Assert.Equal(tabList.Bounds.Right, add.Bounds.Left, 0.5);

        OpenManyTabs(scope, 8);
        scope.ViewModel.SelectedTab = scope.ViewModel.Tabs[0];
        SettleTabStrip(scope.Window);
        var strip = scope.Window.FindControl<Grid>("TabStrip")!;
        var viewer = TabScroller(scope.Window);
        Assert.True(previous.IsEffectivelyVisible);
        Assert.True(next.IsEffectivelyVisible);
        Assert.Equal(0, viewer.Offset.X, 0.5);
        Assert.False(previous.IsEnabled);
        Assert.True(next.IsEnabled);
        Assert.True(previous.Bounds.Left >= 0 && add.Bounds.Right <= strip.Bounds.Width + 0.5);
        Assert.True(next.Bounds.Right <= add.Bounds.Left + 0.5 && tabList.Bounds.Right <= next.Bounds.Left + 0.5);

        next.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        SettleTabStrip(scope.Window);
        Assert.Equal(110, viewer.Offset.X, 0.5);
        Assert.True(previous.IsEnabled);

        for (var i = 0; i < 20 && next.IsEnabled; i++)
        {
            next.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            SettleTabStrip(scope.Window);
        }

        Assert.False(next.IsEnabled);
        Assert.Equal(viewer.Extent.Width - viewer.Viewport.Width, viewer.Offset.X, 0.5);
        previous.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        SettleTabStrip(scope.Window);
        Assert.True(next.IsEnabled);

        // 縦ホイールも横スクロールに効く。
        var before = viewer.Offset.X;
        var center = tabList.TranslatePoint(new Point(tabList.Bounds.Width / 2, tabList.Bounds.Height / 2), scope.Window)!.Value;
        scope.Window.MouseWheel(center, new Vector(0, -1));
        SettleTabStrip(scope.Window);
        Assert.NotEqual(before, viewer.Offset.X);
    });

    /// <summary>選択したタブは、スクロール位置にかかわらず見える位置へ送られる。</summary>
    [Fact]
    public void SelectingATabScrollsItIntoViewWhenTabsOverflow() => fixture.Run(() =>
    {
        using var scope = new WindowScope(720, 560);
        OpenManyTabs(scope, 8);
        var viewer = TabScroller(scope.Window);
        foreach (var index in new[] { 0, scope.ViewModel.Tabs.Count - 1, 3, 1, 5 })
        {
            scope.ViewModel.SelectedTab = scope.ViewModel.Tabs[index];
            SettleTabStrip(scope.Window);
            var container = (Control)TabList(scope.Window).ContainerFromIndex(index)!;
            var left = container.TranslatePoint(new Point(0, 0), viewer)!.Value.X;
            Assert.True(left >= -0.5 && left + container.Bounds.Width <= viewer.Viewport.Width + 0.5, $"タブ {index} が表示範囲外: {left}");
        }
    });

    /// <summary>＋は新しい文書タブを 1 つ足して選ぶ。窓の移動はこの 3 つのボタンの上では始めず、余白では始める。</summary>
    [Fact]
    public void NewTabButtonAddsAndSelectsADocumentAndTabButtonsDoNotMoveTheWindow() => fixture.Run(() =>
    {
        using var scope = new WindowScope(1400, 560, shell: new FakeShellFileService(Path.Combine(Path.GetTempPath(), "unused")));
        OpenManyTabs(scope, 2);
        var before = scope.ViewModel.Tabs.ToArray();
        var add = TabAction(scope.Window, "NewTabButton");
        // Command は実クリックでだけ実行される（Click イベントを直接起こしても呼ばれない）。
        var point = add.TranslatePoint(new Point(add.Bounds.Width / 2, add.Bounds.Height / 2), scope.Window)!.Value;
        scope.Window.MouseDown(point, MouseButton.Left);
        scope.Window.MouseUp(point, MouseButton.Left);
        SettleTabStrip(scope.Window);

        Assert.Equal(before.Length + 1, scope.ViewModel.Tabs.Count);
        var created = Assert.Single(scope.ViewModel.Tabs.Except(before));
        Assert.Same(created, scope.ViewModel.SelectedTab);
        Assert.Contains(created, scope.ViewModel.Tabs);
        Assert.Equal(before.Length + 1, scope.ViewModel.Tabs.Count);

        foreach (var name in new[] { "TabScrollLeftButton", "TabScrollRightButton", "NewTabButton" })
        {
            Assert.True(MainWindow.IsOnWindowControl(TabAction(scope.Window, name)), name);
        }

        var strip = scope.Window.FindControl<Grid>("TabStrip")!;
        Assert.False(MainWindow.IsOnWindowControl(strip));

        // ＋の右の余白（タブ一覧の外）の右クリックも、タブ一覧の余白と同じメニュー。
        SettleTabStrip(scope.Window);
        var blank = RightClick(scope.Window, strip, new Point(strip.Bounds.Width - 4, strip.Bounds.Height / 2));
        Assert.Equal(["新しいタブ", "閉じたタブを開く"], FlyoutLayout(blank.Items));
        blank.Hide();
    });

    private static Point TabCenter(MainWindow window, int index)
    {
        var container = (Control)TabList(window).ContainerFromIndex(index)!;
        return container.TranslatePoint(new Point(container.Bounds.Width / 2, container.Bounds.Height / 2), window)!.Value;
    }

    /// <summary>from のタブ中央を押し、dx だけ横へ 3 段階で動かして離す。</summary>
    private static void DragTab(WindowScope scope, int from, double dx)
    {
        var start = TabCenter(scope.Window, from);
        scope.Window.MouseDown(start, MouseButton.Left);
        foreach (var step in new[] { 1.0 / 3, 2.0 / 3, 1.0 })
        {
            scope.Window.MouseMove(new Point(start.X + dx * step, start.Y), RawInputModifiers.LeftMouseButton);
            SettleTabStrip(scope.Window);
        }

        scope.Window.MouseUp(new Point(start.X + dx, start.Y), MouseButton.Left);
        SettleTabStrip(scope.Window);
    }

    /// <summary>
    /// タブのドラッグ並べ替え（実マウス）。4px 以内の動きは選択クリックだけで並びを変えず、超えると指の位置へ並びが動き、
    /// 選択はドラッグしたタブへ移る。ピン留め群と設定タブの境界は越えず、設定タブは掴めない。
    /// </summary>
    [Fact]
    public void DraggingATabReordersWithinItsGroupAndNeverPastSettings() => fixture.Run(() =>
    {
        using var scope = new WindowScope(1400, 560);
        var paths = WriteFiles(scope, "a.txt", "b.txt", "c.txt", "d.txt");
        MainWindowE2ETestHelper.Pump(scope.ViewModel.OpenPathsAsync(paths));
        SettleTabStrip(scope.Window);
        string[] Names() => [.. scope.ViewModel.Tabs.Select(tab => tab.TabTitle)];
        var vm = scope.ViewModel;

        // 4px 以内: 選択だけ。並びも窓ドラッグの開始もなし。
        var first = vm.Tabs[0];
        vm.SelectedTab = vm.Tabs[3];
        DragTab(scope, 0, 3);
        Assert.Equal(paths.Select(Path.GetFileName), Names());
        Assert.Same(first, vm.SelectedTab);
        Assert.True(MainWindow.IsOnWindowControl(((Control)TabList(scope.Window).ContainerFromIndex(0)!)));

        // 超えたら指のタブの位置へ。先頭を 2 枚右へ。
        DragTab(scope, 0, 110 * 2);
        Assert.Equal(["b.txt", "c.txt", "a.txt", "d.txt"], Names());
        Assert.Same(first, vm.SelectedTab);

        // 左の外まで引いても先頭で止まる。
        DragTab(scope, 2, -2000);
        Assert.Equal(["a.txt", "b.txt", "c.txt", "d.txt"], Names());

        // ピン留め群は通常群へ出ず、通常群はピン留め群へ入らない。
        vm.Tabs[0].IsPinned = true;
        SettleTabStrip(scope.Window);
        DragTab(scope, 0, 110 * 3);
        Assert.Equal(["a.txt", "b.txt", "c.txt", "d.txt"], Names());
        DragTab(scope, 2, -110 * 2);
        Assert.Equal(["a.txt", "c.txt", "b.txt", "d.txt"], Names());

        // 設定タブは掴めず、他のタブも設定タブの後ろへ行かない。
        vm.OpenSettingsCommand.Execute(null);
        SettleTabStrip(scope.Window);
        var settingsIndex = vm.Tabs.Count - 1;
        DragTab(scope, settingsIndex, -110 * 2);
        Assert.True(vm.Tabs[^1].IsSettingsTab);
        DragTab(scope, 3, 110 * 3);
        Assert.True(vm.Tabs[^1].IsSettingsTab);
        Assert.Equal(["a.txt", "c.txt", "b.txt", "d.txt"], Names().Take(4));
    });

    /// <summary>タブの閉じる「×」の上の押下はドラッグにならず、並びが変わらない。通常のクリックでは閉じる。</summary>
    [Fact]
    public void PressingTheCloseButtonNeverStartsATabDrag() => fixture.Run(() =>
    {
        using var scope = new WindowScope(1400, 560);
        var paths = WriteFiles(scope, "a.txt", "b.txt", "c.txt");
        MainWindowE2ETestHelper.Pump(scope.ViewModel.OpenPathsAsync(paths));
        SettleTabStrip(scope.Window);
        var vm = scope.ViewModel;
        string[] Names() => [.. vm.Tabs.Select(tab => tab.TabTitle)];

        Point CloseCenter(int index)
        {
            var close = ((Control)TabList(scope.Window).ContainerFromIndex(index)!)
                .GetVisualDescendants().OfType<Button>().Single(button => button.Classes.Contains("tabclose"));
            return close.TranslatePoint(new Point(close.Bounds.Width / 2, close.Bounds.Height / 2), scope.Window)!.Value;
        }

        var start = CloseCenter(0);
        scope.Window.MouseDown(start, MouseButton.Left);
        foreach (var step in new[] { 1.0 / 3, 2.0 / 3, 1.0 })
        {
            scope.Window.MouseMove(new Point(start.X + 400 * step, start.Y), RawInputModifiers.LeftMouseButton);
            SettleTabStrip(scope.Window);
        }

        scope.Window.MouseUp(new Point(start.X + 400, start.Y), MouseButton.Left);
        SettleTabStrip(scope.Window);
        Assert.Equal(["a.txt", "b.txt", "c.txt"], Names());

        var click = CloseCenter(0);
        scope.Window.MouseDown(click, MouseButton.Left);
        scope.Window.MouseUp(click, MouseButton.Left);
        SettleTabStrip(scope.Window);
        Assert.DoesNotContain("a.txt", Names());
    });

    private static string[] WriteFiles(WindowScope scope, params string[] names)
    {
        var paths = names.Select(name => Path.Combine(scope.StoragePath, "docs", name)).ToArray();
        Directory.CreateDirectory(Path.Combine(scope.StoragePath, "docs"));
        foreach (var path in paths)
        {
            File.WriteAllText(path, "x");
        }

        return paths;
    }

    private static ListBox TabList(Window window)
        => window.GetVisualDescendants().OfType<ListBox>().Single(list => list.Classes.Contains("workspacetabs"));

    /// <summary>実際のマウスの右クリックを起こし、表示された右クリックメニューを返す。</summary>
    private static MenuFlyout RightClick(MainWindow window, Control target, Point? at = null)
    {
        window.UpdateLayout();
        var before = window.ShownContextFlyout;
        var local = at ?? new Point(target.Bounds.Width / 2, target.Bounds.Height / 2);
        var point = target.TranslatePoint(local, window)!.Value;
        window.MouseDown(point, MouseButton.Right);
        window.MouseUp(point, MouseButton.Right);
        PumpUntilNew(window, before);
        return window.ShownContextFlyout!;
    }

    private static void PumpUntilNew(MainWindow window, MenuFlyout? before)
        => PumpUntil(() => window.ShownContextFlyout is { IsOpen: true } shown && !ReferenceEquals(shown, before));

    private static void PumpUntil(Func<bool> condition)
    {
        var timeout = System.Diagnostics.Stopwatch.StartNew();
        while (!condition() && timeout.Elapsed < TimeSpan.FromSeconds(10))
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(1);
        }

        Assert.True(condition(), "条件が10秒以内に満たされませんでした。");
    }

    private static MenuItem MenuItemOf(MenuFlyout flyout, string header)
        => flyout.Items.OfType<MenuItem>().Single(item => item.Header as string == header);

    private static string[] FlyoutLayout(ItemCollection items)
        => [.. items.Select(item => item is MenuItem menuItem ? menuItem.Header as string ?? string.Empty : "-")];

    /// <summary>メニュー項目を選ぶ（押された後の非同期処理まで流す）。</summary>
    private static void ClickMenuItem(MenuItem item)
    {
        item.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
        for (var i = 0; i < 50; i++)
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(2);
        }
    }

    /// <summary>
    /// 実描画で横タブの形（先頭・中央・固定・設定・検索結果の選択）を Light / Dark で PNG に保存する目視用の E2E。
    /// 各状態を、ホバーなし（<c>-plain</c>）と非選択タブへホバーの擬似クラスを付けた（<c>-hover</c>）で撮る。
    /// </summary>
    [Fact(Skip = "実描画E2E: FUMILUME_E2E_RENDER=1 で個別実行",
        SkipType = typeof(HeadlessAppFixture), SkipUnless = nameof(HeadlessAppFixture.UsesSkia))]
    public void WorkspaceTabsRenderForLightAndDark() => fixture.Run(() =>
    {
        var directory = Environment.GetEnvironmentVariable("FUMILUME_E2E_ARTIFACTS");
        Assert.False(string.IsNullOrEmpty(directory), "FUMILUME_E2E_ARTIFACTS に保存先を指定してください。");
        Directory.CreateDirectory(directory);

        // 7 枚のタブ（各 110）が横スクロールなしで全部収まる幅。スクロールがあると先頭タブの x が選択で変わり、
        // 形・ホバー・余白の見比べができなくなる（タブ列の横スクロールは別単位）。
        using var scope = new WindowScope(1800, 560);
        var paths = WriteFiles(scope, "alpha.txt", "beta.txt", "gamma.txt", "delta.txt", "pinned-notes.md");
        MainWindowE2ETestHelper.Pump(scope.ViewModel.OpenPathsAsync(paths));
        scope.ViewModel.OpenSettingsCommand.Execute(null);
        var search = new GrepResultTabViewModel(
            new GrepQuery("探す語", @"C:\tmp", "*.txt", true, false, false),
            new EmptyGrepService(),
            _ => Task.CompletedTask,
            _ => Task.CompletedTask);
        scope.ViewModel.Tabs.Add(search);
        Dispatcher.UIThread.RunJobs();

        var documents = paths.Select(path => scope.ViewModel.Documents.Single(doc => doc.FilePath == path)).ToArray();
        documents[4].IsPinned = true;
        // IsModified を直接立てると、遅れて届くファイル監視の通知で再計算されて戻る。実際に本文を編集する。
        documents[1].Text += "未保存の編集";
        Dispatcher.UIThread.RunJobs();

        var settings = scope.ViewModel.Tabs.Single(tab => tab.IsSettingsTab);
        var tabs = scope.ViewModel.Tabs;
        var states = new (string Label, WorkspaceTabViewModel Tab)[]
        {
            ("first-document", tabs[0]),
            ("middle-document", documents[2]),
            ("pinned", documents[4]),
            ("settings", settings),
            ("search-result", search),
        };

        foreach (var theme in new[] { ThemeVariant.Light, ThemeVariant.Dark })
        {
            scope.Window.RequestedThemeVariant = theme;
            foreach (var (label, tab) in states)
            {
                scope.ViewModel.SelectedTab = tab;
                Dispatcher.UIThread.RunJobs();
                scope.Window.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                scope.Window.UpdateLayout();

                var hover = TabList(scope.Window).GetVisualDescendants().OfType<ListBoxItem>()
                    .Where(item => !item.IsSelected && item.Bounds.Width > 0)
                    .OrderBy(item => item.TranslatePoint(new Point(0, 0), scope.Window)!.Value.X)
                    .ElementAt(1);
                foreach (var hovered in new[] { false, true })
                {
                    // ホバー相当: 実ポインタは使えないので、擬似クラスを直接立てて Style を当てる。
                    ((IPseudoClasses)hover.Classes).Set(":pointerover", hovered);
                    for (var i = 0; i < 6; i++)
                    {
                        Dispatcher.UIThread.RunJobs();
                        AvaloniaHeadlessPlatform.ForceRenderTimerTick(3);
                        Thread.Sleep(40);
                    }

                    // 未保存の印が撮影の時点で出ていること。
                    Assert.True(documents[1].IsModified, $"撮影前に未保存の状態が戻った（{theme.Key}-{label}）");
                    var unsavedTab = TabContainers(scope.Window).Single(item => ReferenceEquals(item.DataContext, documents[1]));
                    var mark = unsavedTab.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Text == "●");
                    Assert.True(mark.IsEffectivelyVisible, $"未保存の印が非表示（{theme.Key}-{label}）");
                    Assert.True(mark.Bounds.Width > 0, $"未保存の印の幅が無い（{theme.Key}-{label}）");
                    var markRight = mark.TranslatePoint(new Point(mark.Bounds.Width, 0), unsavedTab)!.Value.X;
                    Assert.InRange(markRight, mark.Bounds.Width, unsavedTab.Bounds.Width);

                    using var frame = scope.Window.CaptureRenderedFrame();
                    Assert.NotNull(frame);
                    frame.Save(
                        Path.Combine(directory, $"workspace-tabs-{theme.Key.ToString()!.ToLowerInvariant()}-{label}-{(hovered ? "hover" : "plain")}.png"),
                        Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
                    if (!hovered)
                    {
                        AssertSelectedTabPixels(scope.Window, frame, tab.IsSettingsTab ? "SettingsPageBg" : "ContentBg");
                    }

                    // 先頭タブは選択に関係なく、タブ列の左端＋ListBox の左 Padding（28）から始まる。
                    var list = TabList(scope.Window);
                    var firstLeft = TabContainers(scope.Window).Min(item => item.TranslatePoint(new Point(0, 0), scope.Window)!.Value.X);
                    var listLeft = list.TranslatePoint(new Point(0, 0), scope.Window)!.Value.X;
                    Assert.Equal(listLeft + 28, firstLeft, 0.5);

                    // ホバー面（TabHoverBg）は、ホバー中だけ非選択タブの左寄り（アイコンより左の余白の内側）に出る。
                    Assert.True(Application.Current!.TryGetResource("TabHoverBg", scope.Window.ActualThemeVariant, out var hoverBrush));
                    var hoverColor = Assert.IsAssignableFrom<ISolidColorBrush>(hoverBrush).Color;
                    var hoverOrigin = hover.TranslatePoint(new Point(0, 0), scope.Window)!.Value;
                    var probe = FramePixel(frame, (int)hoverOrigin.X + 6, (int)hoverOrigin.Y + (int)hover.Bounds.Height / 2);
                    if (hovered)
                    {
                        AssertSameColor(hoverColor, probe, $"ホバー面（{label}）");
                        // 左右に余白があり、タブ境界いっぱいには伸びない。
                        Assert.False(
                            Math.Abs(hoverColor.R - FramePixel(frame, (int)hoverOrigin.X + 1, (int)hoverOrigin.Y + (int)hover.Bounds.Height / 2).R) <= 2,
                            "ホバー面が左端いっぱいまで伸びている");
                    }
                    else
                    {
                        Assert.False(
                            Math.Abs(hoverColor.R - probe.R) <= 2 && Math.Abs(hoverColor.G - probe.G) <= 2 && Math.Abs(hoverColor.B - probe.B) <= 2,
                            $"ホバーしていないのにホバー面の色（{label}）");
                    }
                }

                ((IPseudoClasses)hover.Classes).Set(":pointerover", false);
            }
        }
    });

    /// <summary>
    /// タブがはみ出した状態（窓幅 700・タブ 10 枚）の実描画を PNG に保存する。先頭（スクロールなし）・
    /// 中ほどの選択（両側が切れる）・末尾の選択（右端までスクロール）を Light / Dark で撮り、
    /// ‹ › ＋が列に収まりキャプションボタンと重ならないことと、切れた状態でも選択形が欠けないことを画素で確かめる。
    /// </summary>
    [Fact(Skip = "実描画E2E: FUMILUME_E2E_RENDER=1 で個別実行",
        SkipType = typeof(HeadlessAppFixture), SkipUnless = nameof(HeadlessAppFixture.UsesSkia))]
    public void WorkspaceTabsRenderWhenOverflowing() => fixture.Run(() =>
    {
        var directory = Environment.GetEnvironmentVariable("FUMILUME_E2E_ARTIFACTS");
        Assert.False(string.IsNullOrEmpty(directory), "FUMILUME_E2E_ARTIFACTS に保存先を指定してください。");
        Directory.CreateDirectory(directory);

        using var scope = new WindowScope(700, 560);
        OpenManyTabs(scope, 10);
        var tabs = scope.ViewModel.Tabs;
        scope.ViewModel.Documents.First(doc => doc.FilePath?.EndsWith("tab1.txt", StringComparison.Ordinal) == true).IsPinned = true;
        // 直接 IsModified を立てると監視通知で戻るので、本文を編集する。
        scope.ViewModel.Documents.First(doc => doc.FilePath?.EndsWith("tab6.txt", StringComparison.Ordinal) == true).Text += "未保存の編集";
        var states = new (string Label, int Index)[] { ("first", 0), ("middle", 5), ("last", tabs.Count - 1) };
        foreach (var theme in new[] { ThemeVariant.Light, ThemeVariant.Dark })
        {
            scope.Window.RequestedThemeVariant = theme;
            foreach (var (label, index) in states)
            {
                scope.ViewModel.SelectedTab = tabs[index];
                for (var i = 0; i < 6; i++)
                {
                    Dispatcher.UIThread.RunJobs();
                    scope.Window.UpdateLayout();
                    AvaloniaHeadlessPlatform.ForceRenderTimerTick(3);
                    Thread.Sleep(40);
                }

                using var frame = scope.Window.CaptureRenderedFrame();
                Assert.NotNull(frame);
                frame.Save(
                    Path.Combine(directory, $"workspace-tabs-overflow-{theme.Key.ToString()!.ToLowerInvariant()}-{label}.png"),
                    Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);

                var strip = scope.Window.FindControl<Grid>("TabStrip")!;
                var stripLeft = strip.TranslatePoint(new Point(0, 0), scope.Window)!.Value.X;
                var stripRight = stripLeft + strip.Bounds.Width;
                var maximize = scope.Window.GetVisualDescendants().OfType<Button>().First(button => button.Classes.Contains("caption"));
                var captionLeft = maximize.TranslatePoint(new Point(0, 0), scope.Window)!.Value.X;
                var previous = TabAction(scope.Window, "TabScrollLeftButton");
                var add = TabAction(scope.Window, "NewTabButton");
                var previousLeft = previous.TranslatePoint(new Point(0, 0), scope.Window)!.Value.X;
                var addRight = add.TranslatePoint(new Point(add.Bounds.Width, 0), scope.Window)!.Value.X;
                Assert.True(previous.IsEffectivelyVisible && add.IsEffectivelyVisible);
                Assert.True(previousLeft >= stripLeft - 0.5, $"‹ が列の左外: {previousLeft} < {stripLeft}");
                Assert.True(addRight <= stripRight + 0.5, $"＋が列の右外: {addRight} > {stripRight}");
                Assert.True(addRight <= captionLeft + 0.5, $"＋がキャプションボタンと重なる: {addRight} >= {captionLeft}");
                AssertSelectedTabPixels(scope.Window, frame, "ContentBg");
            }
        }
    });

    private static Color FramePixel(Avalonia.Media.Imaging.WriteableBitmap frame, int x, int y)
    {
        using var buffer = frame.Lock();
        var offset = y * buffer.RowBytes + x * 4;
        var bytes = new byte[4];
        System.Runtime.InteropServices.Marshal.Copy(buffer.Address + offset, bytes, 0, 4);
        // Skia の既定は BGRA（Rgba8888 のときは R と B が入れ替わる）。
        return buffer.Format == Avalonia.Platform.PixelFormat.Rgba8888
            ? Color.FromRgb(bytes[0], bytes[1], bytes[2])
            : Color.FromRgb(bytes[2], bytes[1], bytes[0]);
    }

    private static void AssertSameColor(Color expected, Color actual, string what)
        => Assert.True(
            Math.Abs(expected.R - actual.R) <= 2 && Math.Abs(expected.G - actual.G) <= 2 && Math.Abs(expected.B - actual.B) <= 2,
            $"{what}: 期待 {expected} / 実際 {actual}");

    /// <summary>
    /// 実描画の画素で選択形を確かめる: 面が本文パネル上端の色（アクセントの青ではない）、外側の角は抜けている、
    /// 足元（本文パネルの上枠の行）も面の色で一続きになっている。
    /// </summary>
    private static void AssertSelectedTabPixels(Window window, Avalonia.Media.Imaging.WriteableBitmap frame, string surfaceKey)
    {
        Assert.True(Application.Current!.TryGetResource(surfaceKey, window.ActualThemeVariant, out var brush));
        var surface = Assert.IsAssignableFrom<ISolidColorBrush>(brush).Color;
        var item = TabContainers(window).Single(candidate => candidate.IsSelected);
        var origin = item.TranslatePoint(new Point(0, 0), window)!.Value;
        var left = (int)origin.X;
        var top = (int)origin.Y;
        var bottom = top + (int)item.Bounds.Height;

        AssertSameColor(surface, FramePixel(frame, left + 3, top + (int)item.Bounds.Height / 2), "選択タブの面");
        AssertSameColor(surface, FramePixel(frame, left + 90, bottom), "足元（本文パネルの上枠の行）");
        var corner = FramePixel(frame, left + 1, top + 1);
        // タブ列の地の色は暗いテーマでは本文面と同じ色になるので、「面と違う」ではなく「タブの外の地と同じ」で見る。
        AssertSameColor(FramePixel(frame, left - 15, top + 1), corner, "左上の外側の角が地の色（角丸で抜けている）");
        var flare = FramePixel(frame, left - 1, bottom - 1);
        AssertSameColor(surface, flare, "左足元の逆角丸の付け根");
    }

    private static IReadOnlyList<ListBoxItem> TabContainers(Window window)
        => [.. TabList(window).GetVisualDescendants().OfType<ListBoxItem>()];

    private static Border Separator(ListBoxItem item)
        => item.GetVisualDescendants().OfType<Border>().First(border => border.Name == "PART_Separator");

    /// <summary>既定のタブは 110x43 で、アイコンを持たず、題名は左端から 16、×の中心は右端から 21。</summary>
    [Fact]
    public void DefaultTabsHaveTheFixedSizeAndLayout() => fixture.Run(() =>
    {
        using var scope = new WindowScope(1400, 560);
        MainWindowE2ETestHelper.Pump(scope.ViewModel.OpenPathsAsync(WriteFiles(scope, "a.txt", "b.txt")));
        var documents = scope.ViewModel.Documents.Where(doc => doc.FilePath is not null).ToArray();
        documents[0].IsPinned = true;
        documents[1].IsModified = true;
        SettleTabStrip(scope.Window);

        foreach (var item in TabContainers(scope.Window))
        {
            var tab = (WorkspaceTabViewModel)item.DataContext!;
            Assert.Equal(new Size(110, 43), item.Bounds.Size);
            var texts = item.GetVisualDescendants().OfType<TextBlock>().ToArray();
            Assert.DoesNotContain(texts, text => text.Classes.Contains("icon"));
            var title = texts.Single(text => text.Text == tab.TabLabel);
            Assert.Equal(16, title.TranslatePoint(new Point(0, 0), item)!.Value.X, 0.5);
            var close = item.GetVisualDescendants().OfType<Button>().Single(button => button.Classes.Contains("tabclose"));
            if (close.IsEffectivelyVisible)
            {
                Assert.Equal(110 - 21, close.TranslatePoint(new Point(close.Bounds.Width / 2, 0), item)!.Value.X, 0.5);
            }

            var pin = item.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Path>().Single(path => path.Classes.Contains("pinmark"));
            Assert.Equal(tab.IsPinned, pin.IsEffectivelyVisible);
            Assert.Equal(tab.IsUnsaved, texts.Single(text => text.Text == "●").IsEffectivelyVisible);
        }

        Assert.Contains(TabContainers(scope.Window), item => ((WorkspaceTabViewModel)item.DataContext!).IsUnsaved);
    });

    /// <summary>選択形（TabShape）は選択中の容器だけに見え、当たり判定を持たない（クリックは矩形の容器が受ける）。</summary>
    [Fact]
    public void OnlyTheSelectedTabShowsAnInertTabShape() => fixture.Run(() =>
    {
        using var scope = new WindowScope();
        MainWindowE2ETestHelper.Pump(scope.ViewModel.OpenPathsAsync(WriteFiles(scope, "a.txt", "b.txt", "c.txt")));
        scope.ViewModel.SelectedTab = scope.ViewModel.Tabs[2];
        Dispatcher.UIThread.RunJobs();
        scope.Window.UpdateLayout();

        var items = TabContainers(scope.Window);
        Assert.True(items.Count >= 3);
        foreach (var item in items)
        {
            var shape = item.GetVisualDescendants().OfType<TabShape>().Single();
            Assert.Equal(item.IsSelected, shape.IsVisible);
            Assert.False(shape.IsHitTestVisible);
            Assert.Equal(item.IsSelected ? 1 : 0, item.ZIndex);
        }

        Assert.Equal(1, items.Count(item => item.IsSelected));
    });

    /// <summary>区切り線は、先頭・選択中・選択の右隣のタブで消え、選択が動けば付け直される。</summary>
    [Fact]
    public void SeparatorsDisappearAtTheFirstSelectedAndRightNeighbourTabs() => fixture.Run(() =>
    {
        using var scope = new WindowScope();
        MainWindowE2ETestHelper.Pump(scope.ViewModel.OpenPathsAsync(WriteFiles(scope, "a.txt", "b.txt", "c.txt", "d.txt")));
        Dispatcher.UIThread.RunJobs();

        foreach (var selected in new[] { 2, 0, scope.ViewModel.Tabs.Count - 1 })
        {
            scope.ViewModel.SelectedTab = scope.ViewModel.Tabs[selected];
            Dispatcher.UIThread.RunJobs();
            scope.Window.UpdateLayout();

            var items = TabContainers(scope.Window);
            for (var index = 0; index < items.Count; index++)
            {
                var hidden = index == 0 || index == selected || index == selected + 1;
                Assert.Equal(hidden, items[index].Classes.Contains("noseparator"));
                Assert.Equal(!hidden, Separator(items[index]).IsEffectivelyVisible);
            }
        }
    });

    /// <summary>タブ列は本文パネルの上枠を覆うよう 1px 下へ伸び、先頭タブは本文パネルの角丸の分だけ右から始まる。</summary>
    [Fact]
    public void TabStripOverlapsTheContentTopBorderAndLeavesRoomForTheFirstCorner() => fixture.Run(() =>
    {
        using var scope = new WindowScope();
        scope.Window.UpdateLayout();
        var strip = scope.Window.FindControl<Grid>("TabStrip")!;
        var island = scope.Window.FindControl<Border>("ContentIsland")!;

        var stripBottom = strip.TranslatePoint(new Point(0, strip.Bounds.Height), scope.Window)!.Value.Y;
        var islandTop = island.TranslatePoint(new Point(0, 0), scope.Window)!.Value.Y;
        Assert.Equal(islandTop + 1, stripBottom);
        Assert.True(strip.ZIndex > island.ZIndex);

        var first = TabContainers(scope.Window)[0];
        var firstLeft = first.TranslatePoint(new Point(0, 0), scope.Window)!.Value.X;
        var islandLeft = island.TranslatePoint(new Point(0, 0), scope.Window)!.Value.X;
        Assert.True(firstLeft - islandLeft >= 23, $"先頭タブの左端が本文パネルの左端から {firstLeft - islandLeft}px しか離れていません。");
    });

    /// <summary>選択形の塗りは本文パネル上端の色に合わせる（文書は ContentBg、設定タブは SettingsPageBg）。</summary>
    [Fact]
    public void SelectedTabShapeFillFollowsTheContentSurface() => fixture.Run(() =>
    {
        using var scope = new WindowScope();
        scope.ViewModel.OpenSettingsCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();

        Color Resource(string key)
        {
            Assert.True(Application.Current!.TryGetResource(key, scope.Window.ActualThemeVariant, out var value));
            return Assert.IsAssignableFrom<ISolidColorBrush>(value).Color;
        }

        Color ShapeFill()
        {
            scope.Window.UpdateLayout();
            var shape = TabContainers(scope.Window).Single(item => item.IsSelected).GetVisualDescendants().OfType<TabShape>().Single();
            return Assert.IsAssignableFrom<ISolidColorBrush>(shape.Fill).Color;
        }

        Assert.True(scope.ViewModel.SelectedTab!.IsSettingsTab);
        Assert.Equal(Resource("SettingsPageBg"), ShapeFill());

        scope.ViewModel.SelectedTab = scope.ViewModel.Tabs.First(tab => !tab.IsSettingsTab);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(Resource("ContentBg"), ShapeFill());
    });

    /// <summary>タブ一覧から、指定したタブの行（右クリックメニューを持つ Grid）を探す。</summary>
    private static Grid FindTabRow(Window window, WorkspaceTabViewModel tab)
        => window.GetVisualDescendants()
            .OfType<ListBox>()
            .Single(list => list.Classes.Contains("workspacetabs"))
            .GetVisualDescendants()
            .OfType<Grid>()
            .First(grid => grid.ColumnDefinitions.Count == 3 && ReferenceEquals(grid.DataContext, tab));

    [Fact]
    public void EditorOptionsFollowTheSettings() => fixture.Run(() =>
    {
        using var scope = new WindowScope();
        var editor = scope.Window.FindControl<TextEditor>("Editor");
        Assert.NotNull(editor);

        scope.ViewModel.Options.ShowLineNumbers = false;
        scope.ViewModel.Options.WordWrap = true;
        scope.ViewModel.Options.UiFontFamily = "Arial";
        scope.ViewModel.Options.UiFontSize = 17;
        scope.ViewModel.Options.EditorFontSize = 20;
        scope.ViewModel.Options.EditorFontFamily = "'Cascadia Code', Consolas, monospace";
        scope.ViewModel.Options.IndentationSize = 8;
        Dispatcher.UIThread.RunJobs();

        Assert.False(editor.ShowLineNumbers);
        Assert.True(editor.WordWrap);
        Assert.Contains("Arial", scope.Window.FontFamily.ToString(), StringComparison.Ordinal);
        Assert.Equal(17, scope.Window.FontSize);
        Assert.Equal(20, editor.FontSize);
        Assert.Contains("Cascadia Code", editor.FontFamily.ToString(), StringComparison.Ordinal);
        Assert.Equal(8, editor.Options.IndentationSize);
    });

    [Fact]
    public void FontPickersPreviewEachInstalledFont() => fixture.Run(() =>
    {
        using var scope = new WindowScope();
        scope.ViewModel.OpenSettingsCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();

        var settings = scope.Window.GetVisualDescendants().OfType<SettingsView>().Single();
        var uiPicker = settings.FindControl<ComboBox>("UiFontFamilyPicker");
        var editorPicker = settings.FindControl<ComboBox>("EditorFontFamilyPicker");
        Assert.NotNull(uiPicker);
        Assert.NotNull(editorPicker);
        Assert.True(uiPicker.IsEditable);
        Assert.True(editorPicker.IsEditable);

        // 一覧のフォントはすべて Avalonia で書体を解決できる。
        Assert.All(settings.FontFamilies, fontFamily =>
            Assert.True(FontManager.Current.TryGetGlyphTypeface(new Typeface(fontFamily), out _),
                $"書体を解決できないフォントが候補に含まれています: 「{fontFamily.Name}」"));
        // 「Eras  ITC」のような連続空白を含む実在名は、Avalonia 12.1.4 以前では正規化で
        // FormatException になり、描画できても候補から外れていた。12.1.5 の Typeface.Normalize
        // 修正（AvaloniaUI/Avalonia#22487）以降は名前を加工せずに照会できる。そのフォントが
        // 入っているかは環境次第なので、照会が例外にならないことだけを確かめ、依存を戻して
        // 実在フォントが黙って消える退行を検出する。
        Assert.Null(Record.Exception(() => FontManager.Current.SystemFonts.TryGetGlyphTypeface(
            "Eras  ITC", FontStyle.Normal, FontWeight.Normal, FontStretch.Normal, out _)));

        var font = Assert.IsType<FontFamily>(uiPicker.ItemsSource!.Cast<object>().First());
        var preview = Assert.IsType<TextBlock>(uiPicker.ItemTemplate!.Build(font));
        preview.DataContext = font;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(font.Name, preview.Text);
        Assert.Equal(font, preview.FontFamily);

        var editorFonts = editorPicker.ItemsSource!.Cast<FontFamily>().ToArray();
        Assert.NotEmpty(editorFonts);
        Assert.NotSame(uiPicker.ItemsSource, editorPicker.ItemsSource);
        Assert.All(editorFonts, fontFamily => Assert.True(SettingsView.IsMonospaced(fontFamily)));

        uiPicker.Text = "Arial";
        editorPicker.Text = "Consolas";
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("Arial", scope.ViewModel.Options.UiFontFamily);
        Assert.Equal("Consolas", scope.ViewModel.Options.EditorFontFamily);

        if (Environment.GetEnvironmentVariable("FUMILUME_E2E_ARTIFACTS") is { Length: > 0 } artifacts)
        {
            Directory.CreateDirectory(artifacts);
            File.WriteAllText(Path.Combine(artifacts, "settings-font-pickers.json"),
                System.Text.Json.JsonSerializer.Serialize(new
                {
                    UiFontCount = settings.FontFamilies.Count,
                    EditorFontCount = editorFonts.Length,
                    ExcludedSystemFonts = FontManager.Current.SystemFonts
                        .Where(fontFamily => !settings.FontFamilies.Contains(fontFamily))
                        .Select(fontFamily => fontFamily.Name).ToArray(),
                    AllCandidatesResolve = true,
                    TypedUiFont = scope.ViewModel.Options.UiFontFamily,
                    TypedEditorFont = scope.ViewModel.Options.EditorFontFamily,
                }, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
            if (HeadlessAppFixture.UsesSkia)
            {
                scope.Window.UpdateLayout();
                uiPicker.BringIntoView();
                Dispatcher.UIThread.RunJobs();
                scope.Window.UpdateLayout();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick(3);
                Dispatcher.UIThread.RunJobs();
                using var frame = scope.Window.CaptureRenderedFrame();
                Assert.NotNull(frame);
                frame.Save(Path.Combine(artifacts, "settings-font-pickers.png"),
                    Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
            }
        }
    });

    [Fact]
    public void CurrentLineHighlightUsesABlueThemeColor() => fixture.Run(() =>
    {
        using var scope = new WindowScope();
        var editor = scope.Window.FindControl<TextEditor>("Editor");
        Assert.NotNull(editor);

        foreach (var theme in new[] { ThemeVariant.Light, ThemeVariant.Dark, ThemeVariant.Light })
        {
            scope.Window.RequestedThemeVariant = theme;
            Dispatcher.UIThread.RunJobs();

            var textView = editor.TextArea.TextView;
            Assert.Equal(theme, textView.ActualThemeVariant);
            Assert.True(textView.TryFindResource("EditorCurrentLineBg", theme, out var background));
            Assert.True(textView.TryFindResource("EditorCurrentLineBorder", theme, out var border));
            var brush = Assert.IsAssignableFrom<ISolidColorBrush>(textView.CurrentLineBackground);
            Assert.Equal(Assert.IsAssignableFrom<ISolidColorBrush>(background).Color, brush.Color);
            Assert.True(brush.Color.B > brush.Color.G);
            Assert.True(brush.Color.B > brush.Color.R);
            var pen = Assert.IsAssignableFrom<IPen>(textView.CurrentLineBorder);
            Assert.Equal(
                Assert.IsAssignableFrom<ISolidColorBrush>(border).Color,
                Assert.IsAssignableFrom<ISolidColorBrush>(pen.Brush).Color);
        }
    });

    [Fact]
    public void HyperlinksHaveReadableThemeColors() => fixture.Run(() =>
    {
        using var scope = new WindowScope();
        var editor = scope.Window.FindControl<TextEditor>("Editor");
        Assert.NotNull(editor);

        AssertLinkContrast(ThemeVariant.Light, Color.Parse("#FBFBFC"), 4.5);
        AssertLinkContrast(ThemeVariant.Dark, Color.Parse("#242528"), 4.5);

        void AssertLinkContrast(ThemeVariant theme, Color background, double minimumRatio)
        {
            scope.Window.RequestedThemeVariant = theme;
            Dispatcher.UIThread.RunJobs();

            var link = Assert.IsAssignableFrom<ISolidColorBrush>(
                editor.TextArea.TextView.LinkTextForegroundBrush);
            Assert.True(editor.TextArea.TextView.LinkTextUnderline);
            Assert.True(
                ContrastRatio(link.Color, background) >= minimumRatio,
                $"{theme} のリンク色 {link.Color} は背景 {background} に対して十分なコントラストがありません。");
        }
    });

    /// <summary>
    /// 設定画面に並ぶ項目は、すべて実際にエディタへ効かなければならない。
    /// 効かないチェックボックスは「設定できたつもり」を作るぶん、無いより悪い。
    /// </summary>
    [Fact]
    public void EveryEditorOptionReachesTheEditor() => fixture.Run(() =>
    {
        using var scope = new WindowScope();
        var editor = scope.Window.FindControl<TextEditor>("Editor");
        Assert.NotNull(editor);
        var options = scope.ViewModel.Options;

        options.InheritWordWrapIndentation = false;
        options.ShowColumnRuler = true;
        options.ColumnRulerPosition = 100;
        options.LineHeightFactor = 1.4;
        options.ShowSpaces = true;
        options.ShowTabs = true;
        options.ShowEndOfLine = true;
        options.ShowControlCharacters = false;
        options.AcceptsTab = false;
        options.EnableRectangularSelection = false;
        options.EnableVirtualSpace = true;
        options.EnableTextDragDrop = false;
        options.CutCopyWholeLine = false;
        options.AllowScrollBelowDocument = false;
        options.AllowToggleOverstrikeMode = false;
        options.HideCursorWhileTyping = false;
        options.EnableHyperlinks = false;
        Dispatcher.UIThread.RunJobs();

        Assert.False(editor.Options.InheritWordWrapIndentation);
        Assert.True(editor.Options.ShowColumnRulers);
        Assert.Equal([100], editor.Options.ColumnRulerPositions);
        Assert.Equal(1.4, editor.Options.LineHeightFactor);
        Assert.True(editor.Options.ShowSpaces);
        Assert.True(editor.Options.ShowTabs);
        Assert.True(editor.Options.ShowEndOfLine);
        Assert.False(editor.Options.ShowBoxForControlCharacters);
        Assert.False(editor.Options.AcceptsTab);
        Assert.False(editor.Options.EnableRectangularSelection);
        Assert.True(editor.Options.EnableVirtualSpace);
        Assert.False(editor.Options.EnableTextDragDrop);
        Assert.False(editor.Options.CutCopyWholeLine);
        Assert.False(editor.Options.AllowScrollBelowDocument);
        Assert.False(editor.Options.AllowToggleOverstrikeMode);
        Assert.False(editor.Options.HideCursorWhileTyping);
        Assert.False(editor.Options.EnableHyperlinks);
    });

    [Theory]
    [InlineData(@"C:\tmp\memo", "a\u3000b")]
    [InlineData(@"C:\tmp\Sample.cs", "var s = \"\u3000\"; // \u3000")]
    public void HidingFullWidthSpacesOnlyMakesTheirForegroundTransparent(string path, string source) => fixture.Run(() =>
    {
        using var scope = new WindowScope();
        scope.Window.RequestedThemeVariant = ThemeVariant.Light;
        var document = scope.ViewModel.SelectedDocument!;
        document.Load(
            path,
            new TextDocumentContent(source, DocumentEncoding.Utf8, DocumentNewLines.Lf));
        var editor = scope.Window.FindControl<TextEditor>("Editor")!;
        var options = scope.ViewModel.Options;
        // 選択範囲の前景指定があっても、透明が勝つことを確かめる。
        editor.TextArea.SelectionForeground = Brushes.Red;
        scope.Window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        AssertVisibility(visible: true);

        options.ShowFullWidthSpaces = false;
        Dispatcher.UIThread.RunJobs();
        AssertVisibility(visible: false);

        editor.SelectAll();
        Dispatcher.UIThread.RunJobs();
        AssertVisibility(visible: false);

        scope.Window.RequestedThemeVariant = ThemeVariant.Dark;
        Dispatcher.UIThread.RunJobs();
        AssertVisibility(visible: false);

        options.EnableSyntaxHighlighting = false;
        Dispatcher.UIThread.RunJobs();
        AssertVisibility(visible: false);

        options.ShowFullWidthSpaces = true;
        Dispatcher.UIThread.RunJobs();
        AssertVisibility(visible: true);
        Assert.Equal(source, document.Text);

        void AssertVisibility(bool visible)
        {
            for (var offset = 0; offset < source.Length; offset++)
            {
                if (source[offset] == '\u3000')
                {
                    Assert.Equal(visible, ReadForegroundColor(editor, offset).A != 0);
                }
            }

            Assert.NotEqual(0, ReadForegroundColor(editor, 0).A);
        }
    });

    [Fact]
    public void TurningAcrylicOffShowsTheOpaqueFallbackLayer() => fixture.Run(() =>
    {
        using var scope = new WindowScope();

        scope.ViewModel.Options.UseAcrylic = false;
        Dispatcher.UIThread.RunJobs();

        var fallback = scope.Window.FindControl<Border>("FallbackLayer");
        var acrylic = scope.Window.FindControl<ExperimentalAcrylicBorder>("AcrylicLayer");
        Assert.NotNull(fallback);
        Assert.NotNull(acrylic);
        Assert.True(fallback.IsVisible);
        Assert.False(acrylic.IsVisible);
    });

    /// <summary>
    /// sakura の「変換」「編集」メニュー相当。ツールバーから右クリックメニューへ移したので、
    /// エディタの <c>ContextFlyout</c> にカタログ全体が載っているかを実ツリーで確かめる。
    /// データバインドではなくコードビハインドで組んでいる（PublishAot でリフレクション束縛が落ちるため）。
    /// </summary>
    [Fact]
    public void EditorContextMenuIsBuiltFromTheCatalog() => fixture.Run(() =>
    {
        using var scope = new WindowScope();

        var editor = scope.Window.FindControl<TextEditor>("Editor");
        Assert.NotNull(editor);
        var flyout = Assert.IsType<MenuFlyout>(editor.ContextFlyout);

        // 切り取り・コピー・貼り付け・すべて選択は葉なので、子を持つ項目がカタログの区分に対応する。
        var parents = flyout.Items.OfType<MenuItem>().Where(item => item.Items.Count > 0).ToList();
        Assert.Equal(
            EditorCommandCatalog.Groups.Select(group => group.Category),
            parents.Select(item => (string?)item.Header));

        var leaves = new List<MenuItem>();
        foreach (var parent in parents)
        {
            var expected = EditorCommandCatalog.Groups.Single(group => group.Category == (string?)parent.Header);
            var items = parent.Items.OfType<MenuItem>().ToList();
            Assert.Equal(expected.Commands.Select(command => command.Title), items.Select(item => item.Header));
            leaves.AddRange(items);
        }

        // 区分を合わせるとカタログ全体を覆う（どこからも呼べないコマンドを残さない）。
        Assert.Equal(EditorCommandCatalog.All.Count, leaves.Count);
        Assert.All(leaves, leaf =>
        {
            Assert.NotNull(leaf.Command);
            Assert.IsType<EditorCommandId>(leaf.CommandParameter);
        });
    });

    /// <summary>区分アイコンが 1 つでも欠けると、その区分の見出しからアイコンが消える。</summary>
    [Fact]
    public void EveryCategoryHasAnIcon() => fixture.Run(() =>
    {
        Assert.Equal(
            EditorCommandCatalog.Groups.Select(group => group.Category).Order(),
            EditorCommandCatalog.CategoryIcons.Select(icon => icon.Category).Order());
    });

    /// <summary>
    /// 左サイドの 2 つの面。押した面だけが active になり、その面の一覧だけが見える。
    /// XAML 側は Classes.active と x:Static の列挙値で組んでいるので、実ツリーで確かめる。
    /// </summary>
    [Fact]
    public void TheSidePanelSwitchShowsOnePanelAtATime() => fixture.Run(() =>
    {
        using var scope = new WindowScope();

        var switches = scope.Window.GetVisualDescendants()
            .OfType<Button>()
            .Where(button => button.Classes.Contains("panelswitch"))
            .ToList();
        // 縦のタブ面は撤去した（横タブへ移行）ので、切り替えはアウトライン・ブックマーク・エクスプローラーの 3 つ。
        // 既定の面はエクスプローラーで、フォルダ未選択なら「フォルダを開く」を出す。
        Assert.Equal(3, switches.Count);
        Assert.Equal([false, false, true], switches.Select(button => button.Classes.Contains("active")));
        Assert.True(scope.Window.FindControl<Button>("OpenFolderButton")!.IsEffectivelyVisible);

        var outline = scope.Window.FindControl<ListBox>("OutlineList");
        var bookmarks = scope.Window.FindControl<ListBox>("BookmarkList");
        Assert.NotNull(outline);
        Assert.NotNull(bookmarks);
        Assert.False(outline.IsEffectivelyVisible);
        switches[0].Command?.Execute(switches[0].CommandParameter);
        Dispatcher.UIThread.RunJobs();
        Assert.True(outline.IsEffectivelyVisible);
        Assert.False(bookmarks.IsEffectivelyVisible);

        switches[1].Command?.Execute(switches[1].CommandParameter);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(SidePanelKind.Bookmarks, scope.ViewModel.SidePanel.Kind);
        Assert.False(outline.IsEffectivelyVisible);
        Assert.True(bookmarks.IsEffectivelyVisible);
        Assert.Equal([false, true, false], switches.Select(button => button.Classes.Contains("active")));

        switches[0].Command?.Execute(switches[0].CommandParameter);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(SidePanelKind.Outline, scope.ViewModel.SidePanel.Kind);
        Assert.True(outline.IsEffectivelyVisible);
        Assert.Equal([true, false, false], switches.Select(button => button.Classes.Contains("active")));

        switches[2].Command?.Execute(switches[2].CommandParameter);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(SidePanelKind.Explorer, scope.ViewModel.SidePanel.Kind);
        Assert.False(outline.IsEffectivelyVisible);
        Assert.False(bookmarks.IsEffectivelyVisible);
        Assert.Equal([false, false, true], switches.Select(button => button.Classes.Contains("active")));
    });

    /// <summary>
    /// キー割り当ての引数は機能番号でなければならない。<c>CommandParameter</c> の型は object なので、
    /// XAML に <c>"ToUpper"</c> と書くと文字列のまま渡り、<c>RelayCommand&lt;EditorCommandId&gt;</c> の
    /// キャストで落ちる（押した瞬間まで気付けない）。
    /// </summary>
    [Fact]
    public void EditorCommandKeyBindingsCarryCommandIds() => fixture.Run(() =>
    {
        using var scope = new WindowScope();

        var bindings = scope.Window.KeyBindings
            .Where(binding => ReferenceEquals(binding.Command, scope.ViewModel.RunEditorCommandCommand))
            .ToList();

        Assert.NotEmpty(bindings);
        Assert.All(bindings, binding => Assert.IsType<EditorCommandId>(binding.CommandParameter));
    });

    [Fact]
    public void CSharpEnterUsesStructuralIndentation() => fixture.Run(() =>
    {
        using var scope = new WindowScope();
        scope.ViewModel.Options.ConvertTabsToSpaces = true;
        scope.ViewModel.Options.IndentationSize = 2;
        var document = scope.ViewModel.SelectedDocument!;
        document.Load(
            @"C:\tmp\Sample.cs",
            new TextDocumentContent("class Sample\n{", DocumentEncoding.Utf8, DocumentNewLines.Lf));
        var editor = scope.Window.FindControl<TextEditor>("Editor")!;
        editor.CaretOffset = editor.Document.TextLength;
        editor.Focus();
        Dispatcher.UIThread.RunJobs();

        editor.TextArea.PerformTextInput("\n");

        Assert.Equal("class Sample\n{\n  ", document.Text);
        Assert.IsType<CSharpIndentationStrategy>(editor.TextArea.IndentationStrategy);
    });

    [Fact]
    public void NonEditorSettingsKeepTheCurrentSyntaxAndIndentation() => fixture.Run(() =>
    {
        using var scope = new WindowScope();
        scope.ViewModel.SelectedDocument!.Load(
            @"C:\tmp\data.json",
            new TextDocumentContent("{}", DocumentEncoding.Utf8, DocumentNewLines.Lf));
        var editor = scope.Window.FindControl<TextEditor>("Editor")!;
        var syntax = editor.SyntaxHighlighting;
        var indentation = editor.TextArea.IndentationStrategy;
        Assert.NotNull(syntax);
        var options = scope.ViewModel.Options;
        Action[] changes =
        [
            () => options.SearchMatchCase = !options.SearchMatchCase,
            () => options.SearchUseRegex = !options.SearchUseRegex,
            () => options.SearchUseCaretWord = !options.SearchUseCaretWord,
            () => options.RestoreCaretPosition = !options.RestoreCaretPosition,
            () => options.WarnOnLargeFile = !options.WarnOnLargeFile,
            () => options.LargeFileThresholdMegabytes = options.LargeFileThresholdMegabytes == 1 ? 2 : 1,
            () => options.CreateBackupOnSave = !options.CreateBackupOnSave,
            () => options.ConfirmOnExit = !options.ConfirmOnExit,
            () => options.RestoreSession = !options.RestoreSession,
            () => options.RememberWindowBounds = !options.RememberWindowBounds,
            () => options.CheckUpdatesOnStartup = !options.CheckUpdatesOnStartup,
        ];

        foreach (var change in changes)
        {
            change();
            Dispatcher.UIThread.RunJobs();
            Assert.Same(syntax, editor.SyntaxHighlighting);
            Assert.Same(indentation, editor.TextArea.IndentationStrategy);
        }
    });

    [Fact]
    public void JsonEnterUsesBracketDepthAndRefreshesAfterSettingsChange() => fixture.Run(() =>
    {
        using var scope = new WindowScope();
        scope.ViewModel.Options.ConvertTabsToSpaces = false;
        scope.ViewModel.Options.IndentationSize = 4;
        var document = scope.ViewModel.SelectedDocument!;
        document.Load(
            @"C:\tmp\data.json",
            new TextDocumentContent("{\n  \"items\": [", DocumentEncoding.Utf8, DocumentNewLines.Lf));
        var editor = scope.Window.FindControl<TextEditor>("Editor")!;
        scope.ViewModel.Options.ConvertTabsToSpaces = true;
        scope.ViewModel.Options.IndentationSize = 2;
        editor.CaretOffset = editor.Document.TextLength;
        editor.Focus();
        Dispatcher.UIThread.RunJobs();

        editor.TextArea.PerformTextInput("\n");

        Assert.Equal("{\n  \"items\": [\n    ", document.Text);
        Assert.IsType<JsonIndentationStrategy>(editor.TextArea.IndentationStrategy);
    });

    [Fact]
    public void JsonEnterKeyKeepsTheTwoSpaceIndentOfTheDocument() => fixture.Run(() =>
    {
        using var scope = new WindowScope();
        scope.ViewModel.Options.ConvertTabsToSpaces = true;
        scope.ViewModel.Options.IndentationSize = 4;
        var document = scope.ViewModel.SelectedDocument!;
        document.Load(
            @"C:\tmp\data.json",
            new TextDocumentContent("{\n  \"a\": 1,\n  \"b\": 2", DocumentEncoding.Utf8, DocumentNewLines.Lf));
        var editor = scope.Window.FindControl<TextEditor>("Editor")!;
        editor.CaretOffset = editor.Document.TextLength;
        editor.TextArea.Focus();
        scope.Window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        Assert.Same(editor.TextArea, scope.Window.FocusManager!.GetFocusedElement());
        scope.Window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal("{\n  \"a\": 1,\n  \"b\": 2\n  ", document.Text);
    });

    [Fact]
    public void BracketPairRendererIsConnectedToTheLiveEditor() => fixture.Run(() =>
    {
        using var scope = new WindowScope();
        var document = scope.ViewModel.SelectedDocument!;
        document.Load(
            @"C:\tmp\Sample.cs",
            new TextDocumentContent("{ value }", DocumentEncoding.Utf8, DocumentNewLines.Lf));
        var editor = scope.Window.FindControl<TextEditor>("Editor")!;
        editor.CaretOffset = 1;
        editor.Focus();
        scope.Window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        var renderer = editor.TextArea.TextView.BackgroundRenderers
            .Single(item => item.GetType().Name.Contains("BracketPairRenderer", StringComparison.Ordinal));
        var drawing = new DrawingGroup();
        using (var context = drawing.Open())
        {
            renderer.Draw(editor.TextArea.TextView, context);
        }

        Assert.NotEmpty(drawing.Children);
        Assert.Contains(
            editor.TextArea.TextView.LineTransformers,
            item => item.GetType().Name.Contains("BracketColorizer", StringComparison.Ordinal));
    });

    [Fact]
    public void EditingAnEarlierBracketRecolorsAlreadyVisibleFollowingLines() => fixture.Run(() =>
    {
        using var scope = new WindowScope();
        scope.Window.RequestedThemeVariant = ThemeVariant.Light;
        var document = scope.ViewModel.SelectedDocument!;
        document.Load(
            @"C:\tmp\data.json",
            new TextDocumentContent("[\n  (value)\n]", DocumentEncoding.Utf8, DocumentNewLines.Lf));
        var editor = scope.Window.FindControl<TextEditor>("Editor")!;
        scope.Window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(Color.Parse("#4078F2"), ReadForegroundColor(editor, document.Text.IndexOf('(')));

        editor.Document.Insert(0, "{");
        Dispatcher.UIThread.RunJobs();
        scope.Window.UpdateLayout();

        Assert.Equal(Color.Parse("#C18401"), ReadForegroundColor(editor, document.Text.IndexOf('(')));
    });

    [Fact]
    public void ControlKControlDFormatsTheWholeDocument() => fixture.Run(() =>
    {
        using var scope = new WindowScope();
        var document = scope.ViewModel.Documents.Single();
        const string source = "class Sample\n{\nvoid Run()\n{\n}\n}";
        document.Load(
            @"C:\tmp\Sample.cs",
            new TextDocumentContent(source, DocumentEncoding.Utf8, DocumentNewLines.Lf));
        var editor = scope.Window.FindControl<TextEditor>("Editor");
        Assert.NotNull(editor);
        editor.Focus();
        Dispatcher.UIThread.RunJobs();

        PressKey(editor, Key.K, KeyModifiers.Control);

        Assert.Equal(source, document.Text);
        Assert.Contains("Ctrl+D", scope.ViewModel.StatusMessage);

        PressKey(editor, Key.D, KeyModifiers.Control);

        Assert.Equal("class Sample\n{\n\tvoid Run()\n\t{\n\t}\n}", document.Text);
        Assert.Equal("文書全体を書式整形しました", scope.ViewModel.StatusMessage);

        document.EditorDocument.UndoStack.Undo();
        Assert.Equal(source, document.Text);
    });

    [Fact]
    public void CommandPaletteOpensFiltersAndRuns() => fixture.Run(() =>
    {
        using var scope = new WindowScope();
        var document = scope.ViewModel.Documents.Single();
        document.Text = "abc";
        document.SelectionStart = 0;
        document.SelectionLength = 3;

        scope.ViewModel.OpenCommandPaletteCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();

        var list = scope.Window.FindControl<ListBox>("CommandPaletteList");
        Assert.NotNull(list);
        Assert.True(list.IsEffectivelyVisible);

        // パレットはカタログの 50 件に加えて、ファイル操作などのワークスペース操作も載せる。
        Assert.True(scope.ViewModel.CommandPaletteResults.Count > EditorCommandCatalog.All.Count);
        Assert.All(
            EditorCommandCatalog.All.Where(command => command.Id is not (EditorCommandId.AppendCsvRow or EditorCommandId.AppendCsvColumn
                or EditorCommandId.SortCsvAscending or EditorCommandId.SortCsvDescending
                or EditorCommandId.SortCsvAscendingWithHeader or EditorCommandId.SortCsvDescendingWithHeader)),
            command => Assert.Contains(scope.ViewModel.CommandPaletteResults, entry => entry.Title == command.Title));

        scope.ViewModel.CommandPaletteQuery = "大文字";
        Dispatcher.UIThread.RunJobs();
        Assert.All(scope.ViewModel.CommandPaletteResults, command => Assert.Contains("大文字", command.Title));

        scope.ViewModel.SelectedPaletteCommand =
            scope.ViewModel.CommandPaletteResults.Single(command => command.Title == "大文字");
        scope.ViewModel.RunSelectedPaletteCommandCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();

        Assert.False(scope.ViewModel.IsCommandPaletteOpen);
        Assert.Equal("ABC", document.Text);
    });

    /// <summary>エディタ側の選択が文書へ渡り、コマンドの対象になる。</summary>
    [Fact]
    public void EditorSelectionReachesTheDocument() => fixture.Run(() =>
    {
        using var scope = new WindowScope();
        var document = scope.ViewModel.Documents.Single();
        document.Text = "hello world";

        var editor = scope.Window.FindControl<TextEditor>("Editor");
        Assert.NotNull(editor);
        editor.Select(0, 5);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(0, document.SelectionStart);
        Assert.Equal(5, document.SelectionLength);

        scope.ViewModel.RunEditorCommandCommand.Execute(EditorCommandId.ToUpper);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal("HELLO world", document.Text);
        // 変換後も同じ範囲が選ばれたままで、続けて別の変換を掛けられる。
        Assert.Equal(5, editor.SelectionLength);
    });

    /// <summary>ウィンドウ 1 つ分の後始末（設定の隔離と、開いたウィンドウを閉じるところまで）。</summary>
    /// <summary>
    /// タブ列の寸法は動的リソースと行定義に固定値で置いてある。キーが欠けてもビルドは通るので、
    /// 実際に並んだ寸法で確かめる。
    /// </summary>
    [Fact]
    public void TabStripIsLaidOutWithTheFixedMetrics() => fixture.Run(() =>
    {
        using var scope = new WindowScope();
        scope.Window.UpdateLayout();
        var list = TabList(scope.Window);
        var item = TabContainers(scope.Window)[0];
        var shape = item.GetVisualDescendants().OfType<TabShape>().Single();

        Assert.Equal(43, item.Bounds.Height);
        Assert.Equal(49, scope.Window.FindControl<Grid>("WorkspaceGrid")!.RowDefinitions[0].ActualHeight);
        // タブ列は本文パネルの上枠を覆うため、行より 1px（下マージン -1）高い。
        Assert.Equal(50, scope.Window.FindControl<Grid>("TabStrip")!.Bounds.Height);
        Assert.Equal(new Thickness(28, 0, 14, 0), list.Padding);
        Assert.Equal(new Thickness(-14, 0, -14, -1), shape.Margin);
        // TabShape の登録時の既定（足元 9）と区別できる値で、半径のキー欠落を見つける。
        Assert.Equal(14, shape.TopRadius);
        Assert.Equal(14, shape.FlareRadius);

        // あふれたときの余白は別のリソースキーから来る。
        list.Classes.Add("overflowing");
        Assert.Equal(new Thickness(14, 0), list.Padding);
    });

    /// <summary>タブ列は本文パネルと同じ列に置かれ、右端がキャプションボタンの左端より内側に収まる。</summary>
    [Fact]
    public void TabStripSitsOverTheContentColumnAndLeavesRoomForCaptionButtons() => fixture.Run(() =>
    {
        using var scope = new WindowScope();
        scope.Window.UpdateLayout();
        var strip = scope.Window.FindControl<Grid>("TabStrip")!;
        var island = scope.Window.FindControl<Border>("ContentIsland")!;
        var firstCaption = scope.Window.GetVisualDescendants().OfType<Button>()
            .First(button => button.Classes.Contains("caption"));

        Assert.Equal(Grid.GetColumn(island), Grid.GetColumn(strip));
        Assert.Equal(0, Grid.GetRow(strip));
        var stripRight = strip.TranslatePoint(new Point(strip.Bounds.Width, 0), scope.Window)!.Value.X;
        var captionLeft = firstCaption.TranslatePoint(new Point(0, 0), scope.Window)!.Value.X;
        Assert.True(stripRight <= captionLeft, $"タブ列の右端 {stripRight} がキャプションボタンの左端 {captionLeft} を越えています。");
    });

    /// <summary>タブの上（とその中のボタン）では窓の移動・最大化を始めず、タブ列の余白では始める。</summary>
    [Fact]
    public void WindowDragIgnoresTabsButStartsOnTheTabStripBlankSpace() => fixture.Run(() =>
    {
        using var scope = new WindowScope();
        scope.Window.UpdateLayout();
        var strip = scope.Window.FindControl<Grid>("TabStrip")!;
        var item = scope.Window.GetVisualDescendants().OfType<ListBoxItem>().First();
        var close = item.GetVisualDescendants().OfType<Button>().First(button => button.Classes.Contains("tabclose"));

        Assert.True(MainWindow.IsOnWindowControl(item));
        Assert.True(MainWindow.IsOnWindowControl(item.GetVisualDescendants().OfType<TextBlock>().First()));
        Assert.True(MainWindow.IsOnWindowControl(close));
        Assert.False(MainWindow.IsOnWindowControl(strip));
        Assert.False(MainWindow.IsOnWindowControl(TabList(scope.Window)));
    });

    [Fact]
    public void BundledFontsAreTheDefaultsAndAppearInThePickers() => fixture.Run(() =>
    {
        using var scope = new WindowScope();
        var editor = scope.Window.FindControl<TextEditor>("Editor");
        Assert.NotNull(editor);

        Assert.Equal(AppFontFamilies.IbmPlexSansJpName, scope.ViewModel.Options.UiFontFamily);
        Assert.Equal(AppFontFamilies.UdevGothicJpDocName, scope.ViewModel.Options.EditorFontFamily);
        Assert.Contains(AppFontFamilies.IbmPlexSansJpName, scope.Window.FontFamily.ToString(), StringComparison.Ordinal);
        Assert.Contains(AppFontFamilies.UdevGothicJpDocName, editor.FontFamily.ToString(), StringComparison.Ordinal);

        scope.ViewModel.OpenSettingsCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        var settings = scope.Window.GetVisualDescendants().OfType<SettingsView>().Single();
        var uiFonts = settings.FontFamilies.Select(font => font.Name).ToArray();
        var editorFonts = settings.EditorFontFamilies.Select(font => font.Name).ToArray();
        Assert.Contains(AppFontFamilies.IbmPlexSansJpName, uiFonts);
        Assert.Contains(AppFontFamilies.UdevGothicJpDocName, editorFonts);
    });

    [Fact]
    public void SidePanelCanResizeOnlyInsideItsSafeRange() => fixture.Run(() =>
    {
        using var scope = new WindowScope(width: 720, height: 460);
        scope.ViewModel.IsFolderTreeVisible = false;
        var grid = scope.Window.FindControl<Grid>("WorkspaceGrid");
        Assert.NotNull(grid);
        var sidePanel = grid.ColumnDefinitions[0];

        sidePanel.Width = new GridLength(1);
        scope.Window.UpdateLayout();
        Assert.Equal(AppSettingsDefaults.MinimumSidePanelWidth, sidePanel.ActualWidth, precision: 1);

        sidePanel.Width = new GridLength(1000);
        scope.Window.UpdateLayout();
        Assert.True(sidePanel.ActualWidth <= AppSettingsDefaults.MaximumSidePanelWidth);

        Assert.Equal(720, scope.Window.Bounds.Width);
        Assert.Equal(460, scope.Window.Bounds.Height);
        Assert.True(sidePanel.ActualWidth >= AppSettingsDefaults.MinimumSidePanelWidth);
        Assert.True(grid.ColumnDefinitions[2].ActualWidth >= 480);
    });

    [Fact]
    public void CsvPreviewDisablesHiddenTextCommandsAndRefreshesPalette() => fixture.Run(() =>
    {
        using var scope = new WindowScope();
        var document = scope.ViewModel.Documents.Single();
        const string source = "a,\"first\nsecond\"\nx,y";
        document.Load(@"C:\tmp\commands.csv", new TextDocumentContent(source, DocumentEncoding.Utf8, "\n"));
        document.CaretIndex = source.IndexOf("second", StringComparison.Ordinal);
        scope.ViewModel.OpenCommandPaletteCommand.Execute(null);
        var deleteTitle = EditorCommandCatalog.TitleOf(EditorCommandId.DeleteLine);
        Assert.Contains(scope.ViewModel.CommandPaletteResults, entry => entry.Title == deleteTitle);
        scope.ViewModel.TogglePreviewCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        Assert.DoesNotContain(scope.ViewModel.CommandPaletteResults, entry => entry.Title == deleteTitle);
        scope.ViewModel.IsCommandPaletteOpen = false;
        var preview = scope.Window.GetVisualDescendants().OfType<CsvPreview>().Single();
        FindCsvCell(preview, "A1").Focus();
        scope.Window.KeyPress(Key.E, RawInputModifiers.Control | RawInputModifiers.Shift, default, null);
        scope.Window.KeyRelease(Key.E, RawInputModifiers.Control | RawInputModifiers.Shift, default, null);
        scope.Window.KeyPress(Key.I, RawInputModifiers.Control, default, null);
        scope.Window.KeyRelease(Key.I, RawInputModifiers.Control, default, null);
        scope.ViewModel.ToggleMacroRecordingCommand.Execute(null);
        foreach (var command in new[] { EditorCommandId.DeleteLine, EditorCommandId.DuplicateLine, EditorCommandId.ToUpper })
        {
            Assert.False(scope.ViewModel.RunEditorCommandCommand.CanExecute(command));
            scope.ViewModel.RunEditorCommandCommand.ExecuteAsync(command).GetAwaiter().GetResult();
        }
        Assert.Equal(0, scope.ViewModel.RecordedStepCount);
        Assert.Equal(source, document.Text);
        Assert.True(scope.ViewModel.RunEditorCommandCommand.CanExecute(EditorCommandId.AppendCsvRow));
        scope.ViewModel.OpenCommandPaletteCommand.Execute(null);
        scope.ViewModel.TogglePreviewCommand.Execute(null);
        Assert.True(scope.ViewModel.RunEditorCommandCommand.CanExecute(EditorCommandId.DeleteLine));
        Assert.Contains(scope.ViewModel.CommandPaletteResults, entry => entry.Title == deleteTitle);
    });

    [Fact]
    public void LargeCsvAppendKeepsTheUiResponsiveAndAppliesOneUndoOperation() => fixture.Run(() =>
    {
        using var scope = new WindowScope();
        var document = scope.ViewModel.Documents.Single();
        var source = string.Join('\n', Enumerable.Repeat("a,b", 40_000));
        // 外部変更の監視は追加の非同期処理の最中に届くことがある。存在しないパスだと
        // 「ディスク上から削除」の通知が状態表示を上書きするため、内容が同じ実在のファイルを使う。
        var path = Path.Combine(scope.StoragePath, "large-append.csv");
        File.WriteAllText(path, source);
        document.Load(path, new TextDocumentContent(source, DocumentEncoding.Utf8, "\n"));
        var task = scope.ViewModel.RunEditorCommandCommand.ExecuteAsync(EditorCommandId.AppendCsvRow);
        Assert.False(task.IsCompleted);
        var uiResponded = false;
        Dispatcher.UIThread.Post(() => uiResponded = true);
        CompleteCsvCommand(task);
        Assert.True(uiResponded);
        Assert.Equal(source + "\n,", document.Text);
        Assert.Contains("表示上限外", scope.ViewModel.StatusMessage);
        document.EditorDocument.UndoStack.Undo();
        Assert.Equal(source, document.Text);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LargeCsvAppendDoesNotApplyAfterDocumentOrTabChanges(bool switchTab) => fixture.Run(() =>
    {
        using var scope = new WindowScope();
        var document = scope.ViewModel.Documents.Single();
        var source = string.Join('\n', Enumerable.Repeat("a,b", 40_000));
        document.Load(@"C:\tmp\cancel-append.csv", new TextDocumentContent(source, DocumentEncoding.Utf8, "\n"));
        var task = scope.ViewModel.RunEditorCommandCommand.ExecuteAsync(EditorCommandId.AppendCsvColumn);
        Assert.False(task.IsCompleted);
        if (switchTab)
        {
            scope.ViewModel.NewDocumentCommand.Execute(null);
        }
        else
        {
            document.Text = "changed,row";
        }
        CompleteCsvCommand(task);
        Assert.Equal(switchTab ? source : "changed,row", document.Text);
        if (switchTab)
        {
            Assert.Equal(string.Empty, scope.ViewModel.SelectedDocument!.Text);
        }
    });

    [Fact]
    public void CsvMacroStopsAfterAnAsyncAppendIsCanceledByTabSwitch() => fixture.Run(() =>
    {
        using var scope = new WindowScope();
        var document = scope.ViewModel.Documents.Single();
        var source = string.Join('\n', Enumerable.Repeat("a,b", 40_000));
        document.Load(@"C:\tmp\cancel-macro.csv", new TextDocumentContent(source, DocumentEncoding.Utf8, "\n"));
        var macro = new KeyboardMacro
        {
            Name = "CSVへの追加",
            Steps =
            [
                new MacroStep { Kind = MacroStepKind.Command, Command = EditorCommandId.AppendCsvRow },
                new MacroStep { Kind = MacroStepKind.InsertText, Text = "unexpected" },
            ],
        };
        var task = scope.ViewModel.RunSavedMacroCommand.ExecuteAsync(macro);
        Assert.False(task.IsCompleted);
        scope.ViewModel.NewDocumentCommand.Execute(null);
        CompleteCsvCommand(task);
        Assert.Equal(source, document.Text);
        Assert.Equal(string.Empty, scope.ViewModel.SelectedDocument!.Text);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CsvMacroWaitAllowsUndoAndKeepsUserEditsSeparate(bool editDuringWait) => fixture.Run(() =>
    {
        using var scope = new WindowScope();
        var document = scope.ViewModel.Documents.Single();
        var source = string.Join('\n', Enumerable.Repeat("a,b", 40_000));
        document.Load(@"C:\tmp\macro-undo.csv", new TextDocumentContent(source, DocumentEncoding.Utf8, "\n"));
        var macro = new KeyboardMacro
        {
            Name = "待機中のUndo",
            Steps =
            [
                new MacroStep { Kind = MacroStepKind.InsertText, Text = "macro" },
                new MacroStep { Kind = MacroStepKind.Command, Command = EditorCommandId.AppendCsvRow },
            ],
        };
        var task = scope.ViewModel.RunSavedMacroCommand.ExecuteAsync(macro);
        Assert.False(task.IsCompleted);
        if (editDuringWait)
        {
            document.InsertText("user");
        }
        scope.ViewModel.UndoCommand.Execute(null);
        CompleteCsvCommand(task);
        Assert.Equal(editDuringWait ? "macro" + source : source, document.Text);
        if (editDuringWait)
        {
            scope.ViewModel.UndoCommand.Execute(null);
            Assert.Equal(source, document.Text);
        }
    });

    [Fact]
    public void CsvMacroSnapshotsRecordingAndKeepsAsyncStepsInOneUndo() => fixture.Run(() =>
    {
        using var scope = new WindowScope();
        var document = scope.ViewModel.Documents.Single();
        var source = string.Join('\n', Enumerable.Repeat("a,b", 40_000));
        document.Load(@"C:\tmp\macro-snapshot.csv", new TextDocumentContent(source, DocumentEncoding.Utf8, "\n"));
        scope.ViewModel.ToggleMacroRecordingCommand.Execute(null);
        scope.ViewModel.RecordMacroStep(new MacroStep { Kind = MacroStepKind.Command, Command = EditorCommandId.AppendCsvRow });
        scope.ViewModel.RecordMacroStep(new MacroStep { Kind = MacroStepKind.Command, Command = EditorCommandId.AppendCsvRow });
        scope.ViewModel.ToggleMacroRecordingCommand.Execute(null);
        var task = scope.ViewModel.RunMacroCommand.ExecuteAsync(null);
        Assert.False(task.IsCompleted);
        scope.ViewModel.ToggleMacroRecordingCommand.Execute(null);
        CompleteCsvCommand(task);
        Assert.Equal(source + "\n,\n,", document.Text);
        scope.ViewModel.UndoCommand.Execute(null);
        Assert.Equal(source, document.Text);
    });

    [Fact]
    public void CsvAppendDuringMacroWaitDoesNotOwnTheMacroUndoGroup() => fixture.Run(() =>
    {
        using var scope = new WindowScope();
        var original = scope.ViewModel.Documents.Single();
        var source = string.Join('\n', Enumerable.Repeat("a,b", 40_000));
        original.Load(@"C:\tmp\macro-owner.csv", new TextDocumentContent(source, DocumentEncoding.Utf8, "\n"));
        var macro = new KeyboardMacro
        {
            Name = "グループ所有者",
            Steps = [new MacroStep { Kind = MacroStepKind.Command, Command = EditorCommandId.AppendCsvRow }],
        };
        var task = scope.ViewModel.RunSavedMacroCommand.ExecuteAsync(macro);
        Assert.False(task.IsCompleted);
        scope.ViewModel.NewDocumentCommand.Execute(null);
        var other = scope.ViewModel.SelectedDocument!;
        other.Load(@"C:\tmp\other-owner.csv", new TextDocumentContent("x,y", DocumentEncoding.Utf8, "\n"));
        CompleteCsvCommand(scope.ViewModel.RunEditorCommandCommand.ExecuteAsync(EditorCommandId.AppendCsvRow));
        CompleteCsvCommand(task);
        Assert.Equal(source, original.Text);
        Assert.Equal("x,y\n,", other.Text);
        scope.ViewModel.UndoCommand.Execute(null);
        Assert.Equal("x,y", other.Text);
    });

    private static void CompleteCsvCommand(Task task)
    {
        var timeout = System.Diagnostics.Stopwatch.StartNew();
        while (!task.IsCompleted && timeout.Elapsed < TimeSpan.FromSeconds(10))
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Yield();
        }
        Assert.True(task.IsCompleted, "CSV操作が完了しませんでした。");
        task.GetAwaiter().GetResult();
    }

    [Fact]
    public void CsvAppendAtPreviewLimitPreservesAppendPositionAndExplainsHiddenResult() => fixture.Run(() =>
    {
        using var scope = new WindowScope();
        var document = scope.ViewModel.Documents.Single();
        var source = string.Join('\n', Enumerable.Range(0, CsvDocumentParser.MaxPreviewRows).Select(index => $"row-{index}"));
        document.Load(@"C:\tmp\limit.csv", new TextDocumentContent(source, DocumentEncoding.Utf8, "\n"));
        scope.ViewModel.TogglePreviewCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        scope.ViewModel.RunEditorCommandCommand.ExecuteAsync(EditorCommandId.AppendCsvRow).GetAwaiter().GetResult();
        Assert.StartsWith(source + "\n", document.Text);
        Assert.Equal(CsvDocumentParser.MaxPreviewRows + 1, CsvDocumentParser.Parse(document.Text, TestContext.Current.CancellationToken).TotalRowCount);
        Assert.Contains("表示上限外", scope.ViewModel.StatusMessage);
        Assert.Contains("編集へ戻る", scope.ViewModel.StatusMessage);

        source = string.Join(',', Enumerable.Range(0, CsvDocumentParser.MaxPreviewColumns).Select(index => $"col-{index}"));
        document.Text = source;
        scope.ViewModel.RunEditorCommandCommand.ExecuteAsync(EditorCommandId.AppendCsvColumn).GetAwaiter().GetResult();
        Assert.Equal(source + ",", document.Text);
        Assert.Contains("表示上限外", scope.ViewModel.StatusMessage);
        Assert.Contains("編集へ戻る", scope.ViewModel.StatusMessage);
    });

    [Fact]
    public void CsvAppendWithUnterminatedQuoteExplainsTheActualFailure() => fixture.Run(() =>
    {
        using var scope = new WindowScope();
        var document = scope.ViewModel.Documents.Single();
        document.Load(@"C:\tmp\broken.csv", new TextDocumentContent("a,\"broken", DocumentEncoding.Utf8, "\n"));
        scope.ViewModel.RunEditorCommandCommand.ExecuteAsync(EditorCommandId.AppendCsvRow).GetAwaiter().GetResult();
        Assert.Contains("引用符", scope.ViewModel.StatusMessage);
        Assert.Contains("編集へ戻る", scope.ViewModel.StatusMessage);
        Assert.Equal("a,\"broken", document.Text);
    });

    [Fact]
    public void CsvStructureCommandsAreAvailableOnlyForCsvAndCanCreateAnEmptyTable() => fixture.Run(() =>
    {
        using var scope = new WindowScope();
        Assert.False(scope.ViewModel.RunEditorCommandCommand.CanExecute(EditorCommandId.AppendCsvRow));
        scope.ViewModel.OpenCommandPaletteCommand.Execute(null);
        Assert.DoesNotContain(scope.ViewModel.CommandPaletteResults, entry => entry.Title == "CSV の末尾に行を追加");
        scope.ViewModel.IsCommandPaletteOpen = false;
        var document = scope.ViewModel.Documents.Single();
        document.MarkSaved(@"C:\tmp\empty.csv");
        Assert.True(scope.ViewModel.RunEditorCommandCommand.CanExecute(EditorCommandId.AppendCsvRow));
        scope.ViewModel.TogglePreviewCommand.Execute(null);
        scope.ViewModel.OpenCommandPaletteCommand.Execute(null);
        scope.ViewModel.SelectedPaletteCommand = scope.ViewModel.CommandPaletteResults.Single(entry => entry.Title == "CSV の末尾に行を追加");
        scope.ViewModel.RunSelectedPaletteCommandCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        var table = CsvDocumentParser.Parse(document.Text, TestContext.Current.CancellationToken);
        Assert.Single(table.Rows);
        Assert.Single(table.Rows[0]);
        scope.ViewModel.OpenCommandPaletteCommand.Execute(null);
        scope.ViewModel.SelectedPaletteCommand = scope.ViewModel.CommandPaletteResults.Single(entry => entry.Title == "CSV の末尾に列を追加");
        scope.ViewModel.RunSelectedPaletteCommandCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(2, CsvDocumentParser.Parse(document.Text, TestContext.Current.CancellationToken).TotalColumnCount);
        scope.ViewModel.UndoCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(1, CsvDocumentParser.Parse(document.Text, TestContext.Current.CancellationToken).TotalColumnCount);
    });

    [Fact]
    public void CsvHeaderSelectionsCopyWholeColumnsAndRows() => fixture.Run(() =>
    {
        using var scope = new WindowScope();
        var document = scope.ViewModel.Documents.Single();
        document.Load(@"C:\tmp\select.csv", new TextDocumentContent("a,b,c\n1,2,3\n4,5,6", DocumentEncoding.Utf8, "\n"));
        scope.ViewModel.TogglePreviewCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        var preview = scope.Window.GetVisualDescendants().OfType<CsvPreview>().Single();
        ClickCsvHeader(scope.Window, preview, "CsvColumnHeader:B");
        scope.Window.KeyPress(Key.C, RawInputModifiers.Control, default, null);
        scope.Window.KeyRelease(Key.C, RawInputModifiers.Control, default, null);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("b\r\n2\r\n5", scope.Window.Clipboard!.TryGetTextAsync().GetAwaiter().GetResult());
        ClickCsvHeader(scope.Window, preview, "CsvRowHeader:2");
        ClickCsvHeader(scope.Window, preview, "CsvRowHeader:3", RawInputModifiers.Shift);
        scope.Window.KeyPress(Key.C, RawInputModifiers.Control, default, null);
        scope.Window.KeyRelease(Key.C, RawInputModifiers.Control, default, null);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("1\t2\t3\r\n4\t5\t6", scope.Window.Clipboard!.TryGetTextAsync().GetAwaiter().GetResult());
        Assert.False(document.IsModified);
    });

    private static Control FindCsvHeader(CsvPreview preview, string name)
        => preview.GetVisualDescendants().OfType<Control>().Single(control => Avalonia.Automation.AutomationProperties.GetName(control) == name);

    [Theory]
    [InlineData("CsvAddFirstRowButton")]
    [InlineData("CsvAddFirstColumnButton")]
    public void CsvEmptyPreviewCanCreateAnEditableCell(string buttonName) => fixture.Run(() =>
    {
        using var scope = new WindowScope();
        var document = scope.ViewModel.Documents.Single();
        document.MarkSaved(@"C:\tmp\empty.csv");
        scope.ViewModel.TogglePreviewCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        var preview = scope.Window.GetVisualDescendants().OfType<CsvPreview>().Single();
        var button = preview.GetVisualDescendants().OfType<Button>().Single(control => control.Name == buttonName);
        Assert.True(button.IsEffectivelyVisible);
        button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        Assert.Single(CsvDocumentParser.Parse(document.Text, TestContext.Current.CancellationToken).Rows);
        var input = OpenCsvCellEditor(preview, "A1");
        input.Text = "value";
        input.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter, KeyModifiers = KeyModifiers.Control });
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("value", document.Text);
    });

    [Fact]
    public void CsvCellEditingKeepsTextCopyInsteadOfHeaderCopy() => fixture.Run(() =>
    {
        using var scope = new WindowScope();
        var document = scope.ViewModel.Documents.Single();
        document.Load(@"C:\tmp\copy.csv", new TextDocumentContent("one,two\nthree,four", DocumentEncoding.Utf8, "\n"));
        scope.ViewModel.TogglePreviewCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        var preview = scope.Window.GetVisualDescendants().OfType<CsvPreview>().Single();
        ClickCsvHeader(scope.Window, preview, "CsvColumnHeader:A");
        var input = OpenCsvCellEditor(preview, "B1");
        input.Text = "draft";
        input.SelectAll();
        scope.Window.KeyPress(Key.C, RawInputModifiers.Control, default, null);
        scope.Window.KeyRelease(Key.C, RawInputModifiers.Control, default, null);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("draft", scope.Window.Clipboard!.TryGetTextAsync().GetAwaiter().GetResult());
        Assert.Equal("one,two\nthree,four", document.Text);
        Assert.False(document.IsModified);
    });

    [Fact]
    public void CsvHeaderMenusInsertAndDeleteRowsAndColumnsWithUndo() => fixture.Run(() =>
    {
        using var scope = new WindowScope();
        var document = scope.ViewModel.Documents.Single();
        document.Load(@"C:\tmp\structure.csv", new TextDocumentContent("a,b,c\n1,2,3\n4,5,6", DocumentEncoding.Utf8, "\n"));
        scope.ViewModel.TogglePreviewCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        var preview = scope.Window.GetVisualDescendants().OfType<CsvPreview>().Single();
        ClickCsvHeader(scope.Window, preview, "CsvRowHeader:2");
        ClickCsvHeader(scope.Window, preview, "CsvRowHeader:3", RawInputModifiers.Shift);
        ClickCsvHeader(scope.Window, preview, "CsvRowHeader:2", button: MouseButton.Right);
        Assert.Equal((true, 1, 2), preview.SelectedHeaders);
        InvokeCsvHeaderMenu(preview, "CsvRowHeader:2", "CsvDeleteSelectionMenuItem");
        Assert.Single(CsvDocumentParser.Parse(document.Text, TestContext.Current.CancellationToken).Rows);
        scope.ViewModel.UndoCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("a,b,c\n1,2,3\n4,5,6", document.Text);

        ClickCsvHeader(scope.Window, preview, "CsvRowHeader:1");
        InvokeCsvHeaderMenu(preview, "CsvRowHeader:1", "CsvInsertAfterMenuItem");
        var parsed = CsvDocumentParser.Parse(document.Text, TestContext.Current.CancellationToken);
        Assert.Equal(4, parsed.Rows.Count);
        Assert.All(parsed.Rows[1], value => Assert.Equal(string.Empty, value));
        ClickCsvHeader(scope.Window, preview, "CsvColumnHeader:B");
        InvokeCsvHeaderMenu(preview, "CsvColumnHeader:B", "CsvDeleteSelectionMenuItem");
        parsed = CsvDocumentParser.Parse(document.Text, TestContext.Current.CancellationToken);
        Assert.Equal(new[] { "a", "c" }, parsed.Rows[0]);
        Assert.Equal(new[] { "1", "3" }, parsed.Rows[2]);
        ClickCsvHeader(scope.Window, preview, "CsvColumnHeader:A");
        InvokeCsvHeaderMenu(preview, "CsvColumnHeader:A", "CsvInsertBeforeMenuItem");
        parsed = CsvDocumentParser.Parse(document.Text, TestContext.Current.CancellationToken);
        Assert.Equal(new[] { "", "a", "c" }, parsed.Rows[0]);
        Assert.True(document.IsModified);
        Assert.Equal(DocumentEncoding.Utf8, document.CreateSaveContent().Encoding);
    });

    private static void InvokeCsvHeaderMenu(CsvPreview preview, string headerName, string itemName)
    {
        var header = FindCsvHeader(preview, headerName);
        var menu = header.ContextMenu;
        Assert.NotNull(menu);
        menu.Open(header);
        Dispatcher.UIThread.RunJobs();
        var item = menu.Items.OfType<MenuItem>().Single(item => item.Name == itemName);
        Assert.True(item.IsEnabled);
        item.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
        menu.Close();
        Dispatcher.UIThread.RunJobs();
    }

    [Fact]
    public void CsvSelectionCannotDeleteOrCopyFromAChangedSourceBeforeRedraw() => fixture.Run(() =>
    {
        using var scope = new WindowScope();
        var document = scope.ViewModel.Documents.Single();
        document.Load(@"C:\tmp\stale.csv", new TextDocumentContent("a,b\n1,2", DocumentEncoding.Utf8, "\n"));
        scope.ViewModel.TogglePreviewCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        var preview = scope.Window.GetVisualDescendants().OfType<CsvPreview>().Single();
        ClickCsvHeader(scope.Window, preview, "CsvRowHeader:1");
        var menu = FindCsvHeader(preview, "CsvRowHeader:1").ContextMenu!;
        var delete = menu.Items.OfType<MenuItem>().Single(item => item.Name == "CsvDeleteSelectionMenuItem");
        var copy = menu.Items.OfType<MenuItem>().Single(item => item.Name == "CsvCopySelectionMenuItem");
        scope.Window.Clipboard!.SetTextAsync("unchanged clipboard").GetAwaiter().GetResult();
        document.Text = "new,source\nkeep,this";
        delete.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
        copy.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("new,source\nkeep,this", document.Text);
        Assert.Equal("unchanged clipboard", scope.Window.Clipboard!.TryGetTextAsync().GetAwaiter().GetResult());
        Assert.Null(preview.SelectedHeaders);
    });

    [Fact]
    public void CsvHeaderBoundaryDraggingChangesSizeWithoutEditingSource() => fixture.Run(() =>
    {
        using var scope = new WindowScope();
        var document = scope.ViewModel.Documents.Single();
        document.Load(@"C:\tmp\sizes.csv", new TextDocumentContent("a,b\n1,2", DocumentEncoding.Utf8, "\n"));
        scope.ViewModel.TogglePreviewCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        var preview = scope.Window.GetVisualDescendants().OfType<CsvPreview>().Single();
        PrepareCsvPointerInput(scope.Window);
        var column = FindCsvHeader(preview, "CsvColumnHeader:A");
        var originalWidth = column.Bounds.Width;
        DragCsvBoundary(scope.Window, column, new Point(originalWidth - 1, column.Bounds.Height / 2), new Vector(60, 0));
        var resizedWidth = FindCsvHeader(preview, "CsvColumnHeader:A").Bounds.Width;
        Assert.Same(column, FindCsvHeader(preview, "CsvColumnHeader:A"));
        Assert.True(resizedWidth > originalWidth + 40);
        var row = FindCsvHeader(preview, "CsvRowHeader:1");
        var originalHeight = row.Bounds.Height;
        DragCsvBoundary(scope.Window, row, new Point(row.Bounds.Width / 2, originalHeight - 1), new Vector(0, 35));
        Assert.True(FindCsvHeader(preview, "CsvRowHeader:1").Bounds.Height > originalHeight + 20);
        Assert.Same(row, FindCsvHeader(preview, "CsvRowHeader:1"));
        Assert.False(document.IsModified);
        Assert.Equal("a,b\n1,2", document.Text);
        scope.ViewModel.NewDocumentCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        scope.ViewModel.SelectedTab = document;
        Dispatcher.UIThread.RunJobs();
        scope.Window.UpdateLayout();
        Assert.Equal(resizedWidth, FindCsvHeader(preview, "CsvColumnHeader:A").Bounds.Width);
    });

    private static void DragCsvBoundary(MainWindow window, Control header, Point localStart, Vector distance)
    {
        PrepareCsvPointerInput(window);
        var start = header.TranslatePoint(localStart, window)!.Value;
        window.MouseDown(start, MouseButton.Left);
        window.MouseMove(start + distance / 2, RawInputModifiers.LeftMouseButton);
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        window.MouseMove(start + distance, RawInputModifiers.LeftMouseButton);
        window.MouseUp(start + distance, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    private static void PrepareCsvPointerInput(MainWindow window)
    {
        window.UpdateLayout();
        var island = window.FindControl<Border>("ContentIsland")!;
        island.Child!.Clip = new RectangleGeometry(new Rect(island.Child.Bounds.Size));
    }

    private static void ClickCsvHeader(MainWindow window, CsvPreview preview, string name, RawInputModifiers modifiers = RawInputModifiers.None, MouseButton button = MouseButton.Left)
    {
        PrepareCsvPointerInput(window);
        var header = FindCsvHeader(preview, name);
        var point = header.TranslatePoint(new Point(header.Bounds.Width / 2, header.Bounds.Height / 2), window)!.Value;
        window.MouseDown(point, button, modifiers);
        window.MouseUp(point, button, modifiers);
        Dispatcher.UIThread.RunJobs();
    }

    [Fact]
    public void CsvPreviewDoubleClickEditsSourceAndSupportsUndoRedo() => fixture.Run(() =>
    {
        using var scope = new WindowScope();
        var document = scope.ViewModel.Documents.Single();
        const string original = "名前,値\r\nりんご,001\r\n";
        var path = Path.Combine(scope.StoragePath, "edit.csv");
        var content = new TextDocumentContent(original, DocumentEncoding.ShiftJis, "\r\n");
        new DocumentFileService().WriteAsync(path, content).GetAwaiter().GetResult();
        document.Load(path, content);
        scope.ViewModel.TogglePreviewCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        scope.Window.UpdateLayout();
        var preview = scope.Window.GetVisualDescendants().OfType<CsvPreview>().Single();
        var cell = FindCsvCell(preview, "B2");
        // Headless の角丸 Geometry は内部点の FillContains も false を返すため、
        // 製品の角丸だけを矩形へ置き換え、セル自身のクリップと実ポインター入力を検証する。
        var island = scope.Window.FindControl<Border>("ContentIsland")!;
        island.Child!.Clip = new RectangleGeometry(new Rect(island.Child.Bounds.Size));
        var point = cell.TranslatePoint(new Point(20, 12), scope.Window)!.Value;
        scope.Window.MouseDown(point, MouseButton.Left);
        scope.Window.MouseUp(point, MouseButton.Left);
        scope.Window.MouseDown(point, MouseButton.Left);
        scope.Window.MouseUp(point, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        var input = preview.GetVisualDescendants().OfType<TextBox>().Single();
        Assert.True(input.IsEffectivelyVisible, "ダブルクリックでセル編集欄が表示される");
        Assert.Equal("001", input.Text);
        input.Text = "a,\"b\"\nsecond";
        input.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter, KeyModifiers = KeyModifiers.Control });
        Dispatcher.UIThread.RunJobs();
        Assert.False(input.IsEffectivelyVisible, "Ctrl+Enterでセル編集欄が閉じる");
        const string changed = "名前,値\r\nりんご,\"a,\"\"b\"\"\r\nsecond\"\r\n";
        Assert.Equal(changed, document.Text);
        Assert.True(document.IsModified, "セル値の適用で文書が変更済みになる");
        Assert.Equal(DocumentEncoding.ShiftJis, document.CreateSaveContent().Encoding);
        scope.Window.KeyPress(Key.Z, RawInputModifiers.Control, default, null);
        scope.Window.KeyRelease(Key.Z, RawInputModifiers.Control, default, null);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(original, document.Text);
        Assert.False(document.IsModified);
        scope.Window.KeyPress(Key.Y, RawInputModifiers.Control, default, null);
        scope.Window.KeyRelease(Key.Y, RawInputModifiers.Control, default, null);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(changed, document.Text);
        Assert.Contains(preview.GetVisualDescendants().OfType<SelectableTextBlock>(), text => text.Text!.Contains("a,\"b\""));
    });

    [Fact]
    public void CsvPreviewEditsEmptyCellAndCancelsUnappliedDrafts() => fixture.Run(() =>
    {
        using var scope = new WindowScope();
        var document = scope.ViewModel.Documents.Single();
        document.Load(@"C:\tmp\empty.csv", new TextDocumentContent("a,\nx,y", DocumentEncoding.Utf8, "\n"));
        scope.ViewModel.TogglePreviewCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        var preview = scope.Window.GetVisualDescendants().OfType<CsvPreview>().Single();
        var input = OpenCsvCellEditor(preview, "B1");
        Assert.Equal(string.Empty, input.Text);
        input.Text = "new";
        preview.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "ApplyCsvCellEdit")
            .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("a,new\nx,y", document.Text);

        input = OpenCsvCellEditor(preview, "A1");
        input.Text = "cancelled";
        input.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
        Dispatcher.UIThread.RunJobs();
        Assert.False(input.IsEffectivelyVisible);
        Assert.Equal("a,new\nx,y", document.Text);

        input = OpenCsvCellEditor(preview, "A1");
        input.Text = "stale";
        document.EditorDocument.Replace(0, 1, "external");
        Dispatcher.UIThread.RunJobs();
        Assert.False(input.IsEffectivelyVisible);
        Assert.Equal("external,new\nx,y", document.Text);

        input = OpenCsvCellEditor(preview, "B2");
        input.Text = "not applied";
        scope.ViewModel.NewDocumentCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        scope.ViewModel.SelectedTab = document;
        Dispatcher.UIThread.RunJobs();
        Assert.False(input.IsEffectivelyVisible);
        Assert.Equal("external,new\nx,y", document.Text);
    });

    [Fact]
    public void CsvCellRangesCopyPasteCutAndUndoThroughKeyboard() => fixture.Run(() =>
    {
        using var scope = new WindowScope();
        var document = scope.ViewModel.Documents.Single();
        const string source = "a,b,c\n1,2,3\n4,5,6";
        document.Load(@"C:\tmp\cells.csv", new TextDocumentContent(source, DocumentEncoding.Utf8, "\n"));
        scope.ViewModel.TogglePreviewCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        var preview = scope.Window.GetVisualDescendants().OfType<CsvPreview>().Single();
        ClickCsvCell(scope.Window, preview, "A1");
        SendCsvKey(scope.Window, Key.Right, RawInputModifiers.Shift);
        SendCsvKey(scope.Window, Key.Down, RawInputModifiers.Shift);
        Assert.Equal(new CsvCellRange(0, 0, 2, 2), preview.SelectedCellRange);
        SendCsvKey(scope.Window, Key.C, RawInputModifiers.Control);
        Assert.Equal("a\tb\r\n1\t2", scope.Window.Clipboard!.TryGetTextAsync().GetAwaiter().GetResult());
        SendCsvKey(scope.Window, Key.X, RawInputModifiers.Control);
        Assert.Equal(",,c\n,,3\n4,5,6", document.Text);
        scope.ViewModel.UndoCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(source, document.Text);
        ClickCsvCell(scope.Window, preview, "B2");
        scope.Window.Clipboard!.SetTextAsync("x\ty\r\n\"p\nq\"\t001").GetAwaiter().GetResult();
        SendCsvKey(scope.Window, Key.V, RawInputModifiers.Control);
        Assert.Equal("a,b,c\n1,x,y\n4,\"p\nq\",001", document.Text);
        scope.ViewModel.UndoCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(source, document.Text);
    });

    [Fact]
    public void CsvRangeFillClearAndRaggedEditingPreserveTableStructure() => fixture.Run(() =>
    {
        using var scope = new WindowScope();
        var document = scope.ViewModel.Documents.Single();
        document.Load(@"C:\tmp\ragged.csv", new TextDocumentContent("a,b,c\nx\n1,2,3", DocumentEncoding.Utf8, "\n"));
        scope.ViewModel.TogglePreviewCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        var preview = scope.Window.GetVisualDescendants().OfType<CsvPreview>().Single();
        var input = OpenCsvCellEditor(preview, "C2");
        input.Text = "new";
        SendCsvKey(scope.Window, Key.Enter, RawInputModifiers.Control);
        Assert.Equal("a,b,c\nx,,new\n1,2,3", document.Text);
        ClickCsvCell(scope.Window, preview, "A1");
        SendCsvKey(scope.Window, Key.Right, RawInputModifiers.Shift);
        SendCsvKey(scope.Window, Key.Down, RawInputModifiers.Shift);
        SendCsvKey(scope.Window, Key.D, RawInputModifiers.Control);
        Assert.Equal("a,b,c\na,b,new\n1,2,3", document.Text);
        SendCsvKey(scope.Window, Key.R, RawInputModifiers.Control);
        Assert.Equal("a,a,c\na,a,new\n1,2,3", document.Text);
        SendCsvKey(scope.Window, Key.Delete);
        Assert.Equal(",,c\n,,new\n1,2,3", document.Text);
        scope.ViewModel.UndoCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("a,a,c\na,a,new\n1,2,3", document.Text);
    });

    [Fact]
    public void CsvKeyboardEditingMovesActiveCellAndKeepsMultilineValues() => fixture.Run(() =>
    {
        using var scope = new WindowScope();
        var document = scope.ViewModel.Documents.Single();
        document.Load(@"C:\tmp\navigation.csv", new TextDocumentContent("a,b\nx,y", DocumentEncoding.Utf8, "\n"));
        scope.ViewModel.TogglePreviewCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        var preview = scope.Window.GetVisualDescendants().OfType<CsvPreview>().Single();
        ClickCsvCell(scope.Window, preview, "A1");
        SendCsvKey(scope.Window, Key.Tab);
        Assert.Equal((0, 1), preview.ActiveCell);
        SendCsvKey(scope.Window, Key.Tab, RawInputModifiers.Shift);
        Assert.Equal((0, 0), preview.ActiveCell);
        SendCsvKey(scope.Window, Key.F2);
        var input = preview.GetVisualDescendants().OfType<TextBox>().Single();
        Assert.True(input.IsEffectivelyVisible);
        input.Text = "first";
        input.CaretIndex = input.Text.Length;
        SendCsvKey(scope.Window, Key.Enter, RawInputModifiers.Alt);
        Assert.True(input.IsEffectivelyVisible);
        Assert.Contains("\n", input.Text);
        input.Text += "second";
        SendCsvKey(scope.Window, Key.Enter);
        Assert.Equal("\"first\nsecond\",b\nx,y", document.Text);
        Assert.Equal((1, 0), preview.ActiveCell);
        SendCsvKey(scope.Window, Key.F2);
        input.Text = "z";
        SendCsvKey(scope.Window, Key.Tab);
        Assert.Equal((1, 1), preview.ActiveCell);
        Assert.Equal("\"first\nsecond\",b\nz,y", document.Text);
    });

    [Fact]
    public void CsvHeaderInsertionUsesSelectedRowAndColumnCounts() => fixture.Run(() =>
    {
        using var scope = new WindowScope();
        var document = scope.ViewModel.Documents.Single();
        document.Load(@"C:\tmp\insert.csv", new TextDocumentContent("a,b,c\n1,2,3\n4,5,6", DocumentEncoding.Utf8, "\n"));
        scope.ViewModel.TogglePreviewCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        var preview = scope.Window.GetVisualDescendants().OfType<CsvPreview>().Single();
        ClickCsvHeader(scope.Window, preview, "CsvRowHeader:1");
        ClickCsvHeader(scope.Window, preview, "CsvRowHeader:2", RawInputModifiers.Shift);
        InvokeCsvHeaderMenu(preview, "CsvRowHeader:1", "CsvInsertBeforeMenuItem");
        Assert.Equal(5, CsvDocumentParser.Parse(document.Text, TestContext.Current.CancellationToken).TotalRowCount);
        Assert.Equal((true, 0, 2), preview.SelectedHeaders);
        ClickCsvHeader(scope.Window, preview, "CsvColumnHeader:A");
        ClickCsvHeader(scope.Window, preview, "CsvColumnHeader:B", RawInputModifiers.Shift);
        InvokeCsvHeaderMenu(preview, "CsvColumnHeader:A", "CsvInsertAfterMenuItem");
        Assert.Equal(5, CsvDocumentParser.Parse(document.Text, TestContext.Current.CancellationToken).TotalColumnCount);
        Assert.Equal((false, 2, 2), preview.SelectedHeaders);
    });

    [Fact]
    public void CsvPointerDragAndCellContextMenuUseTheRectangle() => fixture.Run(() =>
    {
        using var scope = new WindowScope();
        var document = scope.ViewModel.Documents.Single();
        document.Load(@"C:\tmp\drag.csv", new TextDocumentContent("a,b,c\n1,2,3\n4,5,6", DocumentEncoding.Utf8, "\n"));
        scope.ViewModel.TogglePreviewCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        var preview = scope.Window.GetVisualDescendants().OfType<CsvPreview>().Single();
        PrepareCsvPointerInput(scope.Window);
        var from = FindCsvCell(preview, "A1").TranslatePoint(new Point(20, 12), scope.Window)!.Value;
        var to = FindCsvCell(preview, "B2").TranslatePoint(new Point(20, 12), scope.Window)!.Value;
        scope.Window.MouseDown(from, MouseButton.Left);
        scope.Window.MouseMove(to);
        scope.Window.MouseUp(to, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(new CsvCellRange(0, 0, 2, 2), preview.SelectedCellRange);
        scope.Window.MouseDown(from, MouseButton.Right);
        scope.Window.MouseUp(from, MouseButton.Right);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(new CsvCellRange(0, 0, 2, 2), preview.SelectedCellRange);
        var cell = FindCsvCell(preview, "A1");
        var menu = cell.ContextMenu!;
        menu.Open(cell);
        menu.Items.OfType<MenuItem>().Single(item => item.Name == "CsvClearCellsMenuItem")
            .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
        menu.Close();
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(",,c\n,,3\n4,5,6", document.Text);
        Assert.True(document.CanUndo);
    });

    private static void SendCsvKey(MainWindow window, Key key, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPress(key, modifiers, default, null);
        window.KeyRelease(key, modifiers, default, null);
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    private static void ClickCsvCell(MainWindow window, CsvPreview preview, string address)
    {
        PrepareCsvPointerInput(window);
        var cell = FindCsvCell(preview, address);
        var point = cell.TranslatePoint(new Point(cell.Bounds.Width / 2, cell.Bounds.Height / 2), window)!.Value;
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    private static Border FindCsvCell(CsvPreview preview, string address)
        => preview.GetVisualDescendants().OfType<Border>().Single(cell => Avalonia.Automation.AutomationProperties.GetName(cell) == address);

    private static TextBox OpenCsvCellEditor(CsvPreview preview, string address)
    {
        var cell = FindCsvCell(preview, address);
        cell.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
        Dispatcher.UIThread.RunJobs();
        var input = preview.GetVisualDescendants().OfType<TextBox>().Single();
        Assert.True(input.IsEffectivelyVisible);
        return input;
    }

    [Fact]
    public void CsvPreviewRendersCurrentSourceAndReturnsToEditing() => fixture.Run(() =>
    {
        using var scope = new WindowScope(width: 720, height: 460);
        var document = scope.ViewModel.Documents.Single();
        document.MarkSaved(@"C:\tmp\table.csv");
        document.Text = "名前,値\nりんご,001\n\"a,b\",\"行1\n行2\"";
        Assert.True(scope.ViewModel.TogglePreviewCommand.CanExecute(null));
        scope.ViewModel.OpenCommandPaletteCommand.Execute(null);
        scope.ViewModel.SelectedPaletteCommand = scope.ViewModel.CommandPaletteResults.Single(entry => entry.Title == "Markdown / CSV プレビューを切り替え");
        scope.ViewModel.RunSelectedPaletteCommandCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        scope.Window.UpdateLayout();
        var preview = scope.Window.GetVisualDescendants().OfType<CsvPreview>().Single();
        var editor = scope.Window.FindControl<TextEditor>("Editor")!;
        Assert.True(preview.IsEffectivelyVisible);
        Assert.False(editor.IsEffectivelyVisible);
        Assert.Equal(document.Text, preview.Csv);
        Assert.Contains(scope.Window.GetVisualDescendants().OfType<TextBlock>(), text => text.IsEffectivelyVisible && text.Text == "CSV");
        Assert.Contains(preview.GetVisualDescendants().OfType<SelectableTextBlock>(), cell => cell.Text == "001");
        Assert.Contains(preview.GetVisualDescendants().OfType<SelectableTextBlock>(), cell => cell.Text == "a,b");
        var source = document.Text;
        scope.ViewModel.TogglePreviewCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        Assert.False(preview.IsEffectivelyVisible);
        Assert.True(editor.IsEffectivelyVisible);
        Assert.Equal(source, document.Text);
        document.Text = "更新,002";
        scope.ViewModel.TogglePreviewCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        Assert.Contains(preview.GetVisualDescendants().OfType<SelectableTextBlock>(), cell => cell.Text == "002");
        document.MarkSaved(@"C:\tmp\plain.txt");
        Dispatcher.UIThread.RunJobs();
        Assert.False(scope.ViewModel.TogglePreviewCommand.CanExecute(null));
        Assert.True(editor.IsEffectivelyVisible);
    });

    [Fact]
    public void CsvPreviewScrollsInBothDirectionsAndKeepsTabState() => fixture.Run(() =>
    {
        using var scope = new WindowScope(width: 720, height: 460);
        var document = scope.ViewModel.Documents.Single();
        document.MarkSaved(@"C:\tmp\wide.csv");
        document.Text = string.Join("\n", Enumerable.Range(1, 80).Select(row => string.Join(",", Enumerable.Range(1, 20).Select(column => $"{row}:{column}"))));
        scope.ViewModel.TogglePreviewCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        scope.Window.UpdateLayout();
        var preview = scope.Window.GetVisualDescendants().OfType<CsvPreview>().Single();
        var scroll = preview.GetVisualDescendants().OfType<ScrollViewer>().Single();
        Assert.True(scroll.Extent.Width > scroll.Viewport.Width);
        Assert.True(scroll.Extent.Height > scroll.Viewport.Height);
        var initialCell = FindCsvCell(preview, "A1");
        var initialElements = preview.GetVisualDescendants().OfType<Border>()
            .Where(element => !string.IsNullOrEmpty(AutomationProperties.GetName(element)))
            .ToDictionary(element => AutomationProperties.GetName(element)!, element => element);
        var cellCanvas = (Canvas)initialCell.Parent!;
        var headerCanvas = (Canvas)FindCsvHeader(preview, "CsvColumnHeader:A").Parent!;
        void AssertVisibleOrder()
        {
            var cells = cellCanvas.Children.OfType<Border>().ToArray();
            Assert.Equal(cells.OrderBy(Canvas.GetTop).ThenBy(Canvas.GetLeft), cells);
            var headers = headerCanvas.Children.OfType<Border>().ToArray();
            Assert.Equal(headers
                .OrderBy(header => AutomationProperties.GetName(header)!.StartsWith("CsvColumnHeader:", StringComparison.Ordinal) ? 0 : 1)
                .ThenBy(header => AutomationProperties.GetName(header)!.StartsWith("CsvColumnHeader:", StringComparison.Ordinal)
                    ? Canvas.GetLeft(header) : Canvas.GetTop(header)), headers);
        }
        AssertVisibleOrder();
        ClickCsvHeader(scope.Window, preview, "CsvColumnHeader:B");
        scroll.Offset = new Vector(1, 1);
        Dispatcher.UIThread.RunJobs();
        scope.Window.UpdateLayout();
        Assert.Same(initialCell, FindCsvCell(preview, "A1"));
        scroll.Offset = new Vector(180, 120);
        Dispatcher.UIThread.RunJobs();
        scope.Window.UpdateLayout();
        Assert.Equal(180, scroll.Offset.X);
        Assert.Equal(120, scroll.Offset.Y);
        var currentElements = preview.GetVisualDescendants().OfType<Border>()
            .Where(element => !string.IsNullOrEmpty(AutomationProperties.GetName(element)))
            .ToDictionary(element => AutomationProperties.GetName(element)!, element => element);
        var sharedNames = initialElements.Keys.Intersect(currentElements.Keys).ToArray();
        Assert.NotEmpty(sharedNames);
        Assert.All(sharedNames, name => Assert.Same(initialElements[name], currentElements[name]));
        Assert.DoesNotContain(initialCell, currentElements.Values);
        AssertVisibleOrder();
        foreach (var offset in new[] { new Vector(0, 120), new Vector(0, 0) })
        {
            scroll.Offset = offset;
            Dispatcher.UIThread.RunJobs();
            scope.Window.UpdateLayout();
            AssertVisibleOrder();
        }
        AssertVisibleOrder();
        ClickCsvHeader(scope.Window, preview, "CsvRowHeader:2");
        foreach (var offset in new[] { new Vector(180, 0), new Vector(180, 120), new Vector(0, 120), new Vector(0, 0) })
        {
            scroll.Offset = offset;
            Dispatcher.UIThread.RunJobs();
            scope.Window.UpdateLayout();
            AssertVisibleOrder();
        }
        AssertVisibleOrder();
        scroll.Offset = new Vector(180, 120);
        Dispatcher.UIThread.RunJobs();
        scope.Window.UpdateLayout();
        scope.ViewModel.TogglePreviewCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        scope.ViewModel.TogglePreviewCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        scope.Window.UpdateLayout();
        Assert.Equal(180, scroll.Offset.X);
        Assert.Equal(120, scroll.Offset.Y);
        scope.ViewModel.NewDocumentCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        Assert.False(preview.IsEffectivelyVisible);
        scope.ViewModel.SelectedTab = document;
        Dispatcher.UIThread.RunJobs();
        Assert.True(preview.IsEffectivelyVisible);
        Assert.Equal(document.Text, preview.Csv);
    });

    [Fact]
    public void CsvPreviewBoundsLongCellDisplayWithoutChangingSource() => fixture.Run(() =>
    {
        using var scope = new WindowScope();
        var document = scope.ViewModel.Documents.Single();
        document.MarkSaved(@"C:\tmp\long.csv");
        var source = new string('a', 100_000);
        document.Text = source;
        scope.ViewModel.TogglePreviewCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        scope.Window.UpdateLayout();
        var preview = scope.Window.GetVisualDescendants().OfType<CsvPreview>().Single();
        var cell = Assert.Single(preview.GetVisualDescendants().OfType<SelectableTextBlock>());
        Assert.True(cell.Text!.Length < 600);
        Assert.Contains("続きは編集画面", cell.Text);
        var tip = Assert.IsType<string>(ToolTip.GetTip(cell));
        Assert.True(tip.Length < 4200);
        Assert.Equal(source, document.Text);
    });

    [Fact]
    public void CsvPreviewCellColorsFollowThemeChanges() => fixture.Run(() =>
    {
        using var scope = new WindowScope();
        var document = scope.ViewModel.Documents.Single();
        document.MarkSaved(@"C:\tmp\theme.csv");
        document.Text = "表示,確認";
        scope.ViewModel.TogglePreviewCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        var preview = scope.Window.GetVisualDescendants().OfType<CsvPreview>().Single();
        var originalCell = FindCsvCell(preview, "A1");
        foreach (var theme in new[] { ThemeVariant.Light, ThemeVariant.Dark, ThemeVariant.Light })
        {
            scope.Window.RequestedThemeVariant = theme;
            Dispatcher.UIThread.RunJobs();
            scope.Window.UpdateLayout();
            Assert.Same(originalCell, FindCsvCell(preview, "A1"));
            Assert.True(scope.Window.TryFindResource("TextPrimary", theme, out var expected));
            Assert.All(preview.GetVisualDescendants().OfType<SelectableTextBlock>(), cell => Assert.Equal(expected, cell.Foreground));
        }
    });

    [Fact]
    public void MarkdownPreviewRendersTheCurrentDocumentAndUsesAnExplicitLabel() => fixture.Run(() =>
    {
        using var scope = new WindowScope();
        var document = scope.ViewModel.Documents.Single();
        document.MarkSaved(@"C:\tmp\readme.md");
        document.Text = "# 見出し\n\n本文\n\n7. 項目";

        scope.ViewModel.TogglePreviewCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();

        var preview = scope.Window.GetVisualDescendants().OfType<MarkdownPreview>().Single();
        var editor = scope.Window.FindControl<TextEditor>("Editor");
        Assert.NotNull(editor);
        Assert.True(preview.IsEffectivelyVisible);
        Assert.False(editor.IsEffectivelyVisible);
        Assert.Equal(3, preview.RenderedBlockCount);
        Assert.All(
            preview.GetVisualDescendants().OfType<SelectableTextBlock>(),
            textBlock => Assert.NotNull(textBlock.Foreground));
        Assert.Equal("編集へ戻る", document.PreviewToggleLabel);
    });

    [Fact]
    public void MarkdownPreviewExposesAScrollableViewportForLongDocuments() => fixture.Run(() =>
    {
        using var scope = new WindowScope(width: 720, height: 460);
        var document = scope.ViewModel.Documents.Single();
        document.MarkSaved(@"C:\tmp\readme.md");
        document.Text = string.Join("\n\n", Enumerable.Range(1, 80).Select(number => $"段落 {number}"));

        scope.ViewModel.TogglePreviewCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        scope.Window.UpdateLayout();

        var preview = scope.Window.GetVisualDescendants().OfType<MarkdownPreview>().Single();
        var scrollViewer = preview.GetVisualDescendants().OfType<ScrollViewer>().Single();
        Assert.True(
            scrollViewer.Extent.Height > scrollViewer.Viewport.Height,
            $"Extent={scrollViewer.Extent.Height}, Viewport={scrollViewer.Viewport.Height}, Bounds={scrollViewer.Bounds.Height}");
        scrollViewer.Offset = new Vector(0, 120);
        scope.Window.UpdateLayout();

        Assert.Equal(120, scrollViewer.Offset.Y);
    });

    [Fact]
    public void MarkdownPreviewRespondsToTheMouseWheel() => fixture.Run(() =>
    {
        var preview = new MarkdownPreview
        {
            Markdown = string.Join("\n\n", Enumerable.Range(1, 80).Select(number => $"段落 {number}")),
        };
        var window = new Window
        {
            Width = 400,
            Height = 300,
            Content = preview,
        };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            var scrollViewer = preview.GetVisualDescendants().OfType<ScrollViewer>().Single();
            Assert.True(scrollViewer.Extent.Height > scrollViewer.Viewport.Height);

            window.MouseWheel(new Point(100, 100), new Vector(0, -3), RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();

            Assert.True(scrollViewer.Offset.Y > 0);
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public void StatusCommandsChangeEncodingAndNewLines() => fixture.Run(() =>
    {
        using var scope = new WindowScope();
        var document = scope.ViewModel.Documents.Single();

        scope.ViewModel.SetDocumentEncodingCommand.Execute(DocumentEncoding.ShiftJis);
        scope.ViewModel.SetDocumentNewLineCommand.Execute(DocumentNewLines.Lf);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(DocumentEncoding.ShiftJis, document.Encoding);
        Assert.Equal("Shift_JIS", document.EncodingLabel);
        Assert.Equal(DocumentNewLines.Lf, document.NewLine);
        Assert.Equal("LF", document.NewLineLabel);
        Assert.True(document.IsModified);

        var statusButtons = scope.Window.GetVisualDescendants()
            .OfType<Button>()
            .Where(button => button.Classes.Contains("statusitem"))
            .ToArray();
        Assert.Equal(2, statusButtons.Length);
        Assert.All(statusButtons, button => Assert.NotNull(button.Flyout));
    });

    [Fact]
    public void DocumentStatusTextIsVerticallyCentered() => fixture.Run(() =>
    {
        using var scope = new WindowScope();
        var lineColumn = scope.Window.FindControl<TextBlock>("LineColumnStatus");
        var statistics = scope.Window.FindControl<TextBlock>("DocumentStatisticsStatus");

        Assert.NotNull(lineColumn);
        Assert.NotNull(statistics);
        Assert.Equal(Avalonia.Layout.VerticalAlignment.Center, lineColumn.VerticalAlignment);
        Assert.Equal(Avalonia.Layout.VerticalAlignment.Center, statistics.VerticalAlignment);
    });

    [Fact]
    public void EditorKeepsTheStandardScrollBarWithoutAScrollMap() => fixture.Run(() =>
    {
        using var scope = new WindowScope();
        var editor = scope.Window.FindControl<TextEditor>("Editor");
        Assert.NotNull(editor);
        Assert.Equal(
            global::Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            editor.VerticalScrollBarVisibility);
        var editorHost = Assert.IsType<Grid>(editor.Parent);
        Assert.Empty(editorHost.ColumnDefinitions);
    });

    [Fact]
    public void SelectingAGrepResultTabShowsTheResultListInsteadOfTheEditor() => fixture.Run(() =>
    {
        using var scope = new WindowScope();
        var tab = new GrepResultTabViewModel(
            new GrepQuery("探す語", @"C:\tmp", "*.txt", true, false, false),
            new EmptyGrepService(),
            _ => Task.CompletedTask,
            _ => Task.CompletedTask);

        scope.ViewModel.Tabs.Add(tab);
        scope.ViewModel.SelectedTab = tab;
        Dispatcher.UIThread.RunJobs();

        Assert.True(scope.ViewModel.IsGrepSelected);
        var results = scope.Window.FindControl<ListBox>("GrepResultList");
        Assert.NotNull(results);
        Assert.True(results.IsEffectivelyVisible);

        // 検索結果を見ている間、編集領域は行ごと隠れる（設定タブと同じ扱い）。
        Assert.False(scope.Window.FindControl<TextEditor>("Editor")!.IsEffectivelyVisible);
    });

    private sealed class EmptyGrepService : IGrepService
    {
        public Task<GrepResult> SearchAsync(GrepQuery query, CancellationToken cancellationToken = default)
            => Task.FromResult(GrepResult.Empty);
    }

    /// <summary>閉じる経路（<c>OnClosing</c>）から復元までを、実ウィンドウ 2 枚で往復させる。</summary>
    [Fact]
    public void ClosingWithUnsavedTextBringsItBackOnTheNextStart() => fixture.Run(() =>
    {
        using var storage = new TemporaryStorage();

        var first = ShowWindow();
        ((MainWindowViewModel)first.DataContext!).SelectedDocument!.Text = "閉じても消えない";
        CloseWindow(first);

        var second = ShowWindow();
        try
        {
            Assert.Equal("閉じても消えない", second.FindControl<TextEditor>("Editor")!.Document.Text);
            Assert.True(((MainWindowViewModel)second.DataContext!).SelectedDocument!.IsModified);
        }
        finally
        {
            CloseWindow(second);
        }
    });

    // ネイティブ終了通知の直後から、実ウィンドウ・確認ダイアログ・保存までを通す。
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ApplicationQuitKeepsUnsavedTextWhenCancelledOrSessionSaveFails(bool failSessionSave) => fixture.Run(() =>
    {
        using var storage = new TemporaryStorage();
        var window = ShowWindow();
        var viewModel = (MainWindowViewModel)window.DataContext!;
        var sessionPath = Path.Combine(storage.Path, "session.json");
        try
        {
            viewModel.Options.RestoreSession = failSessionSave;
            viewModel.SelectedDocument!.Text = "終了で失ってはいけない本文";
            if (failSessionSave)
            {
                Directory.CreateDirectory(sessionPath);
            }

            // Avalonia の lifetime が通知するものと同じ CloseCore 経路を呼ぶ。
            var closeCore = typeof(Window).GetMethod("CloseCore",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
            closeCore.Invoke(window, [WindowCloseReason.ApplicationShutdown, false, false]);
            Dispatcher.UIThread.RunJobs();

            Assert.True(window.IsVisible);
            var dialog = Assert.Single(window.OwnedWindows);
            Assert.Equal(failSessionSave ? "未保存の内容を引き継げません" : "変更の保存", dialog.Title);
            dialog.Close();
            Dispatcher.UIThread.RunJobs();
            Assert.True(window.IsVisible);
            Assert.Equal("終了で失ってはいけない本文", window.FindControl<TextEditor>("Editor")!.Text);
        }
        finally
        {
            foreach (var dialog in window.OwnedWindows.ToArray())
            {
                dialog.Close();
            }
            Dispatcher.UIThread.RunJobs();
            if (Directory.Exists(sessionPath))
            {
                Directory.Delete(sessionPath);
            }
            viewModel.Options.RestoreSession = true;
            CloseWindow(window);
        }
    });

    private static MainWindow ShowWindow()
    {
        // 起動時の更新確認は外部通信になるためテストでは切る。
        var window = new MainWindow(new AppSettings { CheckUpdatesOnStartup = false });
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return window;
    }

    /// <summary>閉じる確認は非同期なので、実際に閉じ切るまでディスパッチャを回す。</summary>
    private static void CloseWindow(MainWindow window)
    {
        window.Close();
        Dispatcher.UIThread.RunJobs();
    }

    /// <summary>
    /// マクロの記録は、実際のキー入力を意味づけして積む。翻訳の取りこぼしと二重取りは
    /// ViewModel 単体では出ないので、実エディタへ入力を流して積まれた手を確かめる。
    ///
    /// 突き合わせるのは「入力した結果の本文」ではなく「積まれた手」。ヘッドレスでは
    /// AvaloniaEdit が合成したキーの編集コマンドを実行しないため、本文は実機と揃わない。
    /// </summary>
    [Fact]
    public void KeysAreTranslatedIntoStepsOnceEach() => fixture.Run(() =>
    {
        using var scope = new WindowScope();
        var editor = scope.Window.FindControl<TextEditor>("Editor");
        Assert.NotNull(editor);
        editor.Focus();
        Dispatcher.UIThread.RunJobs();

        scope.ViewModel.ToggleMacroRecordingCommand.Execute(null);
        TypeInto(editor, "ab");
        PressKey(editor, Key.Enter);
        TypeInto(editor, "c");
        PressKey(editor, Key.Left, KeyModifiers.Shift);
        PressKey(editor, Key.Back);
        PressKey(editor, Key.Home, KeyModifiers.Control);
        scope.ViewModel.ToggleMacroRecordingCommand.Execute(null);

        var steps = scope.ViewModel.RecordedSteps;

        // 改行は構造インデントを伴う独立した操作。TextEntered からも重複記録されないことを確かめる。
        Assert.Equal(
            [
                MacroStepKind.InsertText,
                MacroStepKind.InsertNewLine,
                MacroStepKind.InsertText,
                MacroStepKind.MoveCaret,
                MacroStepKind.DeleteBack,
                MacroStepKind.MoveCaret,
            ],
            steps.Select(step => step.Kind));
        Assert.Equal("ab", steps[0].Text);
        Assert.Equal("c", steps[2].Text);
        Assert.Equal(MacroMotion.CharacterLeft, steps[3].Motion);
        Assert.True(steps[3].ExtendSelection);
        Assert.Equal(MacroMotion.DocumentStart, steps[5].Motion);
    });

    /// <summary>記録した手を当て直すと、記録どおりの本文になる。</summary>
    [Fact]
    public void ReplayingTheRecordedStepsRebuildsTheText() => fixture.Run(() =>
    {
        using var scope = new WindowScope();
        var editor = scope.Window.FindControl<TextEditor>("Editor");
        Assert.NotNull(editor);
        var document = scope.ViewModel.Documents.Single();
        editor.Focus();
        Dispatcher.UIThread.RunJobs();

        scope.ViewModel.ToggleMacroRecordingCommand.Execute(null);
        TypeInto(editor, "ab");
        PressKey(editor, Key.Enter);
        TypeInto(editor, "c");
        scope.ViewModel.ToggleMacroRecordingCommand.Execute(null);

        document.Text = string.Empty;
        document.CaretIndex = 0;
        Dispatcher.UIThread.RunJobs();

        scope.ViewModel.RunMacroCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal($"ab{Environment.NewLine}c", document.Text);
    });

    /// <summary>記録していない間は、同じ入力を流しても 1 手も積まれない。</summary>
    [Fact]
    public void NothingIsRecordedWhileRecordingIsOff() => fixture.Run(() =>
    {
        using var scope = new WindowScope();
        var editor = scope.Window.FindControl<TextEditor>("Editor");
        Assert.NotNull(editor);
        editor.Focus();
        Dispatcher.UIThread.RunJobs();

        TypeInto(editor, "abc");
        PressKey(editor, Key.Left);

        Assert.Equal(0, scope.ViewModel.RecordedStepCount);
        Assert.False(scope.ViewModel.IsRecordingMacro);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ImePreeditIsDrawnWithoutEditingTheDocument(bool dark) => fixture.Run(() =>
    {
        using var scope = new WindowScope();
        scope.Window.RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light;
        var editor = scope.Window.FindControl<TextEditor>("Editor")!;
        editor.Focus();
        Dispatcher.UIThread.RunJobs();
        var client = RequestImeClient(editor);
        Assert.True(client.SupportsPreedit);
        var initialCaret = client.CursorRectangle;
        var version = editor.Document.Version;
        scope.ViewModel.ToggleMacroRecordingCommand.Execute(null);

        client.SetPreeditText("にほんご", 2);
        Assert.NotEmpty(DrawPreedit(editor).Children);
        var preeditBackground = Assert.IsType<GeometryDrawing>(DrawPreedit(editor).Children[0]);
        Assert.Equal(Color.Parse(dark ? "#242528" : "#FBFBFC"),
            Assert.IsAssignableFrom<ISolidColorBrush>(preeditBackground.Brush).Color);
        var foreground = Assert.IsAssignableFrom<ISolidColorBrush>(editor.Foreground).Color;
        Assert.True(ContrastRatio(foreground, Assert.IsAssignableFrom<ISolidColorBrush>(preeditBackground.Brush).Color) >= 4.5);

        // 変換中にテーマを切り替えても、未確定文字を再送せず背景色が追従する。
        scope.Window.RequestedThemeVariant = dark ? ThemeVariant.Light : ThemeVariant.Dark;
        Dispatcher.UIThread.RunJobs();
        var switchedBackground = Assert.IsType<GeometryDrawing>(DrawPreedit(editor).Children[0]);
        Assert.Equal(Color.Parse(dark ? "#FBFBFC" : "#242528"),
            Assert.IsAssignableFrom<ISolidColorBrush>(switchedBackground.Brush).Color);
        Assert.True(client.CursorRectangle.X > initialCaret.X);
        Assert.Equal("", editor.Text);
        Assert.Same(version, editor.Document.Version);
        Assert.False(editor.Document.UndoStack.CanUndo);
        Assert.Equal(0, scope.ViewModel.RecordedStepCount);

        client.SetPreeditText("日本語", 1);
        Assert.NotEmpty(DrawPreedit(editor).Children);
        client.SetPreeditText(null, null);
        Assert.Empty(DrawPreedit(editor).Children);
        Assert.Equal(initialCaret, client.CursorRectangle);
        Assert.Equal("", editor.Text);

        client.SetPreeditText("日本語", 3);
        TypeInto(editor, "日本語");
        Assert.Empty(DrawPreedit(editor).Children);
        Assert.Equal("日本語", editor.Text);
        Assert.Equal(1, scope.ViewModel.RecordedStepCount);
        editor.Undo();
        Assert.Equal("", editor.Text);
    });

    [Fact]
    public void ImePreeditClearsOnDocumentAndFocusChanges() => fixture.Run(() =>
    {
        using var scope = new WindowScope();
        var editor = scope.Window.FindControl<TextEditor>("Editor")!;
        editor.Focus();
        Dispatcher.UIThread.RunJobs();
        var client = RequestImeClient(editor);
        client.SetPreeditText("未確定", int.MaxValue);
        Assert.NotEmpty(DrawPreedit(editor).Children);
        scope.ViewModel.NewDocumentCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        Assert.Empty(DrawPreedit(editor).Children);
        Assert.All(scope.ViewModel.Documents, document => Assert.Equal("", document.Text));

        Assert.True(editor.TextArea.Focus());
        Dispatcher.UIThread.RunJobs();
        Assert.True(editor.TextArea.IsFocused);
        client = RequestImeClient(editor);
        client.SetPreeditText("入力中", -1);
        Assert.NotEmpty(DrawPreedit(editor).Children);
        scope.ViewModel.OpenCommandPaletteCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        Assert.Empty(DrawPreedit(editor).Children);
    });

    private static TextInputMethodClient RequestImeClient(TextEditor editor)
    {
        var args = new TextInputMethodClientRequestedEventArgs
        {
            RoutedEvent = InputElement.TextInputMethodClientRequestedEvent,
        };
        editor.TextArea.RaiseEvent(args);
        return Assert.IsAssignableFrom<TextInputMethodClient>(args.Client);
    }

    private static DrawingGroup DrawPreedit(TextEditor editor)
    {
        var layer = editor.GetVisualDescendants().OfType<Control>().Single(control => control.Name == "EditorPreeditLayer");
        var drawing = new DrawingGroup();
        using (var context = drawing.Open())
            layer.Render(context);
        return drawing;
    }

    private static Color ReadForegroundColor(TextEditor editor, int offset)
    {
        var line = editor.Document.GetLineByOffset(offset);
        var visualLine = editor.TextArea.TextView.GetOrConstructVisualLine(line);
        var relativeOffset = offset - visualLine.FirstDocumentLine.Offset;
        var element = Assert.Single(visualLine.Elements, item =>
            item.RelativeTextOffset <= relativeOffset
            && relativeOffset < item.RelativeTextOffset + item.DocumentLength);
        return Assert.IsAssignableFrom<ISolidColorBrush>(element.TextRunProperties.ForegroundBrush).Color;
    }

    private static void TypeInto(TextEditor editor, string text)
    {
        editor.TextArea.RaiseEvent(new TextInputEventArgs
        {
            RoutedEvent = InputElement.TextInputEvent,
            Source = editor.TextArea,
            Text = text,
        });
        Dispatcher.UIThread.RunJobs();
    }

    private static void PressKey(TextEditor editor, Key key, KeyModifiers modifiers = KeyModifiers.None)
    {
        editor.TextArea.RaiseEvent(new KeyEventArgs
        {
            RoutedEvent = InputElement.KeyDownEvent,
            Source = editor.TextArea,
            Key = key,
            KeyModifiers = modifiers,
        });
        Dispatcher.UIThread.RunJobs();
    }

    private sealed class WindowScope : IDisposable
    {
        private readonly TemporaryStorage _storage = new();

        public WindowScope(double? width = null, double? height = null, IShellFileService? shell = null)
        {
            // 起動時の更新確認は外部通信になるためテストでは切る。
            // 右クリックメニューの検査では、実機のクリップボードやシェルに触れないよう偽のシェル操作を渡す。
            Window = new MainWindow(
                new AppSettings { CheckUpdatesOnStartup = false },
                shell ?? new FakeShellFileService(Path.Combine(Path.GetTempPath(), "unused")));
            ViewModel = (MainWindowViewModel)Window.DataContext!;
            if (width is not null)
            {
                Window.Width = width.Value;
            }

            if (height is not null)
            {
                Window.Height = height.Value;
            }

            Window.Show();
            Dispatcher.UIThread.RunJobs();
        }

        public MainWindow Window { get; }

        public string StoragePath => _storage.Path;

        public MainWindowViewModel ViewModel { get; }

        public void Dispose()
        {
            Window.Close();
            _storage.Dispose();
        }
    }

    private static double ContrastRatio(Color first, Color second)
    {
        var lighter = Math.Max(RelativeLuminance(first), RelativeLuminance(second));
        var darker = Math.Min(RelativeLuminance(first), RelativeLuminance(second));
        return (lighter + 0.05) / (darker + 0.05);
    }

    private static double RelativeLuminance(Color color)
        => (0.2126 * Linearize(color.R)) + (0.7152 * Linearize(color.G)) + (0.0722 * Linearize(color.B));

    private static double Linearize(byte channel)
    {
        var value = channel / 255.0;
        return value <= 0.04045
            ? value / 12.92
            : Math.Pow((value + 0.055) / 1.055, 2.4);
    }
}
