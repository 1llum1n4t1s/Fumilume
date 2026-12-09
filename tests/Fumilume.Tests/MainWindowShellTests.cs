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
/// ウィンドウの基本の組み立て（ツールバー・設定画面・ステータス・サイドパネルの切り替え・パレット・ファイルのドロップ・終了時の退避）。
/// </summary>
[Collection(HeadlessAppCollection.Name)]
public sealed class MainWindowShellTests(HeadlessAppFixture fixture)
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
        // 縦のタブ面は撤去した（横タブへ移行）ので、切り替えはアウトライン・ブックマーク・エクスプローラー・フォルダツリーの 4 つ。
        // 既定の面はエクスプローラーで、フォルダ未選択なら「フォルダを開く」を出す。
        Assert.Equal(4, switches.Count);
        Assert.Equal([false, false, true, false], switches.Select(button => button.Classes.Contains("active")));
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
        Assert.Equal([false, true, false, false], switches.Select(button => button.Classes.Contains("active")));

        switches[0].Command?.Execute(switches[0].CommandParameter);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(SidePanelKind.Outline, scope.ViewModel.SidePanel.Kind);
        Assert.True(outline.IsEffectivelyVisible);
        Assert.Equal([true, false, false, false], switches.Select(button => button.Classes.Contains("active")));

        switches[2].Command?.Execute(switches[2].CommandParameter);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(SidePanelKind.Explorer, scope.ViewModel.SidePanel.Kind);
        Assert.False(outline.IsEffectivelyVisible);
        Assert.False(bookmarks.IsEffectivelyVisible);
        Assert.Equal([false, false, true, false], switches.Select(button => button.Classes.Contains("active")));

        // フォルダツリー（PC 全体）は別の面。開いたフォルダの有無に関わらず、ドライブから辿る。
        var computerTree = scope.Window.FindControl<TreeView>("ComputerTree");
        Assert.NotNull(computerTree);
        Assert.False(computerTree.IsEffectivelyVisible);
        switches[3].Command?.Execute(switches[3].CommandParameter);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(SidePanelKind.FolderTree, scope.ViewModel.SidePanel.Kind);
        Assert.True(computerTree.IsEffectivelyVisible);
        Assert.False(scope.Window.FindControl<TreeView>("FolderTree")!.IsEffectivelyVisible);
        Assert.Equal([false, false, false, true], switches.Select(button => button.Classes.Contains("active")));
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
}
