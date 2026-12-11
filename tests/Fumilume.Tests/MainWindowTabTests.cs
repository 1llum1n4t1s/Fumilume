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
using static Fumilume.Tests.MainWindowTestKit;

namespace Fumilume.Tests;

/// <summary>
/// タブ列・タブ一覧・タブの右クリックメニュー・並べ替え（実際のマウス入力）と、タブ列の寸法・形。
/// </summary>
[Collection(HeadlessAppCollection.Name)]
public sealed class MainWindowTabTests(HeadlessAppFixture fixture)
{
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
    public void TheHistoryButtonReopensAFileFromItsMenu() => fixture.Run(() =>
    {
        using var scope = new WindowScope();
        var paths = WriteFiles(scope, "a.txt", "b.txt");
        MainWindowE2ETestHelper.Pump(scope.ViewModel.OpenPathsAsync(paths));
        MainWindowE2ETestHelper.Pump(scope.ViewModel.Documents.Single(document => document.FilePath == paths[0]).CloseTabCommand.ExecuteAsync(null));
        scope.Window.UpdateLayout();
        var button = scope.Window.FindControl<Button>("RecentFilesButton")!;

        var before = scope.Window.ShownContextFlyout;
        button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        PumpUntilNew(scope.Window, before);
        var flyout = scope.Window.ShownContextFlyout!;
        ClickMenuItem(flyout.Items.OfType<MenuItem>().Single(item => (item.Header as string)!.StartsWith("a.txt", StringComparison.Ordinal)));
        PumpUntil(() => scope.ViewModel.SelectedDocument?.FilePath == paths[0]);

        Assert.Equal(paths[0], scope.ViewModel.SelectedDocument!.FilePath);
    });

    /// <summary>実描画で、文書ツールバーの履歴ボタンと開いたメニューを Light / Dark で PNG に保存する目視用の E2E。</summary>
    [Fact(Skip = "実描画E2E: FUMILUME_E2E_RENDER=1 で個別実行",
        SkipType = typeof(HeadlessAppFixture), SkipUnless = nameof(HeadlessAppFixture.UsesSkia))]
    public void TheHistoryButtonAndMenuRenderForLightAndDark() => fixture.Run(() =>
    {
        var directory = Environment.GetEnvironmentVariable("FUMILUME_E2E_ARTIFACTS");
        Assert.False(string.IsNullOrEmpty(directory), "FUMILUME_E2E_ARTIFACTS に保存先を指定してください。");
        Directory.CreateDirectory(directory);
        using var scope = new WindowScope();
        var paths = WriteFiles(scope, "memo.txt", "notes_2026.md", "data.csv");
        MainWindowE2ETestHelper.Pump(scope.ViewModel.OpenPathsAsync(paths));
        var button = scope.Window.FindControl<Button>("RecentFilesButton")!;
        foreach (var theme in new[] { ThemeVariant.Light, ThemeVariant.Dark })
        {
            scope.Window.RequestedThemeVariant = theme;
            scope.Window.UpdateLayout();
            var before = scope.Window.ShownContextFlyout;
            button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            PumpUntilNew(scope.Window, before);
            AvaloniaHeadlessPlatform.ForceRenderTimerTick(3);
            using (var frame = scope.Window.CaptureRenderedFrame())
            {
                Assert.NotNull(frame);
                frame.Save(Path.Combine(directory, $"recent-files-{theme}.png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
            }

            scope.Window.ShownContextFlyout!.Hide();
            Dispatcher.UIThread.RunJobs();
        }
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
        Assert.Equal(180, viewer.Offset.X, 0.5);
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
        DragTab(scope, 0, 180 * 2);
        Assert.Equal(["b.txt", "c.txt", "a.txt", "d.txt"], Names());
        Assert.Same(first, vm.SelectedTab);

        // 左の外まで引いても先頭で止まる。
        DragTab(scope, 2, -2000);
        Assert.Equal(["a.txt", "b.txt", "c.txt", "d.txt"], Names());

        // ピン留め群は通常群へ出ず、通常群はピン留め群へ入らない。
        vm.Tabs[0].IsPinned = true;
        SettleTabStrip(scope.Window);
        DragTab(scope, 0, 180 * 3);
        Assert.Equal(["a.txt", "b.txt", "c.txt", "d.txt"], Names());
        DragTab(scope, 2, -180 * 2);
        Assert.Equal(["a.txt", "c.txt", "b.txt", "d.txt"], Names());

        // 設定タブは掴めず、他のタブも設定タブの後ろへ行かない。
        vm.OpenSettingsCommand.Execute(null);
        SettleTabStrip(scope.Window);
        var settingsIndex = vm.Tabs.Count - 1;
        DragTab(scope, settingsIndex, -180 * 2);
        Assert.True(vm.Tabs[^1].IsSettingsTab);
        DragTab(scope, 3, 180 * 3);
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

        // 7 枚のタブ（各 180）が横スクロールなしで全部収まる幅。スクロールがあると先頭タブの x が選択で変わり、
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

    /// <summary>既定のタブは 180x43 で、アイコンを持たず、題名は左端から 16、×の中心は右端から 21。</summary>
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
            Assert.Equal(new Size(180, 43), item.Bounds.Size);
            var texts = item.GetVisualDescendants().OfType<TextBlock>().ToArray();
            Assert.DoesNotContain(texts, text => text.Classes.Contains("icon"));
            var title = texts.Single(text => text.Text == tab.TabLabel);
            Assert.Equal(16, title.TranslatePoint(new Point(0, 0), item)!.Value.X, 0.5);
            var close = item.GetVisualDescendants().OfType<Button>().Single(button => button.Classes.Contains("tabclose"));
            if (close.IsEffectivelyVisible)
            {
                Assert.Equal(180 - 21,close.TranslatePoint(new Point(close.Bounds.Width / 2, 0), item)!.Value.X, 0.5);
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
}
