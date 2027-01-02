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
    public void TheSidePanelSwitchShowsOnePanelAtATime() => fixture.Run(() =>
    {
        using var scope = new WindowScope();

        var switches = scope.Window.GetVisualDescendants()
            .OfType<Button>()
            .Where(button => button.Classes.Contains("panelswitch"))
            .ToList();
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

        var computerTree = scope.Window.FindControl<FolderTreeList>("ComputerTree");
        Assert.NotNull(computerTree);
        Assert.False(computerTree.IsEffectivelyVisible);
        switches[3].Command?.Execute(switches[3].CommandParameter);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(SidePanelKind.FolderTree, scope.ViewModel.SidePanel.Kind);
        Assert.True(computerTree.IsEffectivelyVisible);
        Assert.False(scope.Window.FindControl<FolderTreeList>("FolderTree")!.IsEffectivelyVisible);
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

        Assert.False(scope.Window.FindControl<TextEditor>("Editor")!.IsEffectivelyVisible);
    });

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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ForwardingStopsOnlyWhenClosingCanNoLongerBeCancelled(bool failSessionSave) => fixture.Run(() =>
    {
        using var storage = new TemporaryStorage();
        var instanceName = "Fumilume.Tests." + Guid.NewGuid().ToString("N");
        using var receiver = SingleInstanceCoordinator.Create(instanceName, storage.Path);
        using var sender = SingleInstanceCoordinator.Create(instanceName, storage.Path);
        var window = ShowWindow();
        window.ForwardingReceiver = receiver;
        var sessionPath = Path.Combine(storage.Path, "session.json");
        var viewModel = (MainWindowViewModel)window.DataContext!;
        try
        {
            if (failSessionSave)
            {
                viewModel.SelectedDocument!.Text = "保存に失敗させる本文";
                Directory.CreateDirectory(sessionPath);
            }

            window.Close();
            for (var attempt = 0; attempt < 200 && window.IsVisible && window.OwnedWindows.Count == 0; attempt++)
            {
                Dispatcher.UIThread.RunJobs();
                Thread.Sleep(20);
            }

            Assert.Equal(failSessionSave, window.IsVisible);
            foreach (var dialog in window.OwnedWindows.ToArray())
            {
                dialog.Close();
            }

            Dispatcher.UIThread.RunJobs();
            var forwarding = Task.Run(() => sender.ForwardArgumentsAsync(["a.txt"], default, 300));
            Assert.Equal(failSessionSave, forwarding.GetAwaiter().GetResult());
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

            if (window.IsVisible)
            {
                CloseWindow(window);
            }
        }
    });

    [Theory]
    [InlineData("update")]
    [InlineData("while-opening")]
    [InlineData("os-shutdown")]
    [InlineData("os-shutdown-cancelled")]
    [InlineData("apply-failed")]
    [InlineData("applied")]
    public void AcceptedFilesSurviveEveryWayOfEnding(string ending) => fixture.Run(() =>
    {
        using var storage = new TemporaryStorage();
        var first = Path.Combine(storage.Path, "first.txt");
        var second = Path.Combine(storage.Path, "second.txt");
        File.WriteAllText(first, "1");
        File.WriteAllText(second, "2");
        var instanceName = "Fumilume.Tests." + Guid.NewGuid().ToString("N");
        using var receiver = SingleInstanceCoordinator.Create(instanceName, storage.Path);
        using var sender = SingleInstanceCoordinator.Create(instanceName, storage.Path);
        var window = ShowWindow();
        window.ForwardingReceiver = ending == "update" ? null : receiver;
        var viewModel = (MainWindowViewModel)window.DataContext!;
        var sessionPath = Path.Combine(storage.Path, "session.json");
        bool Sends() => Task.Run(() => sender.ForwardArgumentsAsync([], default, 300)).GetAwaiter().GetResult();
        void Pump(Task task)
        {
            for (var attempt = 0; attempt < 500 && !task.IsCompleted; attempt++)
            {
                Dispatcher.UIThread.RunJobs();
                Thread.Sleep(10);
            }

            Assert.True(task.IsCompleted);
        }

        void EndByOperatingSystem()
        {
            typeof(Window)
                .GetMethod("CloseCore", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .Invoke(window, [WindowCloseReason.OSShutdown, false, false]);
        }

        try
        {
            switch (ending)
            {
                case "update":
                    window.ReceiveForwardedArguments([first]);
                    var prepared = window.PrepareForUpdateRestartAsync();
                    Pump(prepared);
                    Assert.True(prepared.Result);
                    Assert.Contains("first.txt", File.ReadAllText(sessionPath));
                    break;
                case "while-opening":
                    var sent = false;
                    viewModel.Tabs.CollectionChanged += (_, _) =>
                    {
                        if (!sent)
                        {
                            sent = true;
                            window.ReceiveForwardedArguments([second]);
                        }
                    };
                    window.ReceiveForwardedArguments([first]);
                    var closing = window.PrepareForUpdateRestartAsync();
                    Pump(closing);
                    Assert.True(closing.Result);
                    Assert.Contains("second.txt", File.ReadAllText(sessionPath));
                    break;
                case "os-shutdown":
                    window.ReceiveForwardedArguments([first]);
                    EndByOperatingSystem();
                    Assert.Contains("first.txt", File.ReadAllText(sessionPath));
                    Assert.False(Sends());
                    break;
                case "os-shutdown-cancelled":
                    EventHandler<WindowClosingEventArgs> refuse = (_, args) => args.Cancel = true;
                    window.Closing += refuse;
                    EndByOperatingSystem();
                    Dispatcher.UIThread.RunJobs();
                    window.Closing -= refuse;
                    Assert.True(window.IsVisible);
                    Assert.True(Sends());
                    break;
                default:
                    var updater = new RecordingUpdater { Fails = ending == "apply-failed" };
                    var process = new UpdateService.SessionSavingUpdateProcess(
                        updater,
                        window.PrepareForUpdateRestartAsync,
                        window.AbandonUpdateRestart,
                        window.KeepUnopenedFilesForRestart);
                    var applying = Task.Run(() => process.StartProcess("Update.exe", ["apply"], storage.Path, false));
                    Pump(applying);
                    if (ending == "apply-failed")
                    {
                        Assert.True(applying.IsFaulted);
                        Dispatcher.UIThread.RunJobs();
                        Assert.True(Sends());
                    }
                    else
                    {
                        Assert.False(Sends());
                        window.ReceiveForwardedArguments([first]);
                        var exiting = Task.Run(() => process.Exit(0));
                        for (var attempt = 0; attempt < 500 && !exiting.IsCompleted; attempt++)
                        {
                            Dispatcher.UIThread.RunJobs();
                            Thread.Sleep(10);
                        }

                        Assert.True(updater.Exited);
                        Assert.Contains("first.txt", File.ReadAllText(sessionPath));
                    }

                    break;
            }
        }
        finally
        {
            Dispatcher.UIThread.RunJobs();
            if (window.IsVisible)
            {
                CloseWindow(window);
            }
        }
    });

    public static TheoryData<string, string, bool> EndingsWhileAFileIsStillOpening()
    {
        var data = new TheoryData<string, string, bool>();
        foreach (var waiting in new[] { "forward", "startup", "restore" })
        {
            foreach (var ending in new[] { "window", "update", "os" })
            {
                data.Add(waiting, ending, true);
                if (waiting != "restore")
                {
                    data.Add(waiting, ending, false);
                }
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(EndingsWhileAFileIsStillOpening))]
    public void ClosingDoesNotWaitForeverForAFileStillOpening(string waiting, string ending, bool restore)
        => fixture.Run(() =>
    {
        using var storage = new TemporaryStorage();
        var slow = Directory.CreateDirectory(Path.Combine(storage.Path, "slow")).FullName;
        var path = Path.Combine(slow, "waiting.txt");
        var local = Path.Combine(storage.Path, "local.txt");
        File.WriteAllText(path, "waiting");
        File.WriteAllText(local, "local");
        var session = Path.Combine(storage.Path, "session.json");
        if (waiting == "restore")
        {
            SessionStateService.Save(new SessionState
            {
                Tabs = [new SessionTabState { Kind = SessionTabKinds.Document, FilePath = path }],
            });
        }

        const System.Reflection.BindingFlags Hidden =
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        var startupArguments = typeof(Program).GetProperty(nameof(Program.StartupArgs))!;
        var previousArguments = Program.StartupArgs;
        startupArguments.SetValue(null, waiting == "startup" ? new[] { path } : Array.Empty<string>());
        var window = new MainWindow(new AppSettings { CheckUpdatesOnStartup = false, RestoreSession = restore })
        {
            OpenBeforeCloseLimit = TimeSpan.FromMilliseconds(100),
        };
        var viewModel = (MainWindowViewModel)window.DataContext!;
        var files = new NonBlockingFileOperationTests.GatedFiles();
        typeof(MainWindowViewModel).GetField("_files", Hidden)!.SetValue(viewModel, files);
        var release = files.Close(slow);
        void PumpUntil(Func<bool> done)
        {
            for (var attempt = 0; attempt < 500 && !done(); attempt++)
            {
                Dispatcher.UIThread.RunJobs();
                Thread.Sleep(10);
            }

            Assert.True(done());
        }

        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            window.ForwardingReceiver = null;
            if (waiting == "forward")
            {
                window.ReceiveForwardedArguments([path]);
                window.ReceiveForwardedArguments([local]);
                PumpUntil(() => viewModel.Documents.Any(document => document.FilePath == local));
            }

            switch (ending)
            {
                case "update":
                    var update = window.PrepareForUpdateRestartAsync();
                    PumpUntil(() => update.IsCompleted);
                    Assert.True(update.Result);
                    break;
                case "os":
                    typeof(Window).GetMethod("CloseCore", Hidden)!
                        .Invoke(window, [WindowCloseReason.OSShutdown, false, false]);
                    break;
                default:
                    window.Close();
                    break;
            }

            if (ending != "update")
            {
                PumpUntil(() => !window.IsVisible);
            }

            Assert.Equal(restore, File.Exists(session) && File.ReadAllText(session).Contains("waiting.txt"));

            release.SetResult();
            var forwarded = (Task)typeof(MainWindow).GetField("_forwardedOpen", Hidden)!.GetValue(window)!;
            var initialized = viewModel.WaitForInitializationAsync();
            PumpUntil(() => forwarded.IsCompleted && initialized.IsCompleted);
            Assert.True(forwarded.IsCompletedSuccessfully, forwarded.Exception?.ToString());
            Assert.True(initialized.IsCompletedSuccessfully, initialized.Exception?.ToString());
        }
        finally
        {
            release.TrySetResult();
            startupArguments.SetValue(null, previousArguments);
            Dispatcher.UIThread.RunJobs();
            if (window.IsVisible)
            {
                CloseWindow(window);
                PumpUntil(() => !window.IsVisible);
            }
        }
    });

    [Fact]
    public void ADialogForAClosedWindowAnswersAsCancelled() => fixture.Run(() =>
    {
        using var storage = new TemporaryStorage();
        var window = ShowWindow();
        var dialogs = new EditorDialogService(window);
        CloseWindow(window);
        for (var attempt = 0; attempt < 500 && window.IsVisible; attempt++)
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(10);
        }

        var confirmed = dialogs.ConfirmAsync("確認", "閉じた後の確認");
        var input = dialogs.PromptTextAsync("入力", "閉じた後の入力", "x");
        var error = dialogs.ShowErrorAsync("失敗", "閉じた後の通知");
        var unsaved = dialogs.ConfirmUnsavedAsync("閉じた後の文書");
        var line = dialogs.PickLineNumberAsync(1, 2);
        var grep = dialogs.PickGrepQueryAsync(new GrepQuery("a", "b", "*", false, false, false));

        Assert.True(confirmed.IsCompletedSuccessfully && !confirmed.Result);
        Assert.True(input.IsCompletedSuccessfully && input.Result is null);
        Assert.True(error.IsCompletedSuccessfully);
        Assert.True(unsaved.IsCompletedSuccessfully && unsaved.Result == UnsavedDocumentDecision.Cancel);
        Assert.True(line.IsCompletedSuccessfully && line.Result is null);
        Assert.True(grep.IsCompletedSuccessfully && grep.Result is null);
    });

    private sealed class RecordingUpdater : Velopack.Locators.IProcessImpl
    {
        public bool Fails { get; init; }

        public bool Exited { get; private set; }

        public string GetCurrentProcessPath() => "Fumilume.exe";

        public uint GetCurrentProcessId() => 1;

        public void StartProcess(string exePath, IEnumerable<string> args, string workDir, bool showWindow)
        {
            if (Fails)
            {
                throw new IOException("適用できない");
            }
        }

        public void Exit(int exitCode) => Exited = true;
    }

    [Theory]
    [InlineData(false, WindowCloseReason.ApplicationShutdown)]
    [InlineData(true, WindowCloseReason.ApplicationShutdown)]
    [InlineData(false, WindowCloseReason.OSShutdown)]
    [InlineData(true, WindowCloseReason.OSShutdown)]
    public void SystemEndKeepsUnsavedTextWhenCancelledOrSessionSaveFails(
        bool failSessionSave, WindowCloseReason reason) => fixture.Run(() =>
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

            var closeCore = typeof(Window).GetMethod("CloseCore",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
            closeCore.Invoke(window, [reason, false, false]);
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
        var window = new MainWindow(new AppSettings { CheckUpdatesOnStartup = false });
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return window;
    }

    private static void CloseWindow(MainWindow window)
    {
        window.Close();
        Dispatcher.UIThread.RunJobs();
    }
}
