using System.Collections.Specialized;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Fumilume.Models;
using Fumilume.Services;
using Fumilume.ViewModels;
using Fumilume.Views;

namespace Fumilume.Tests;

public sealed partial class NonBlockingFileOperationTests
{
    private static Task Brief() => Task.Delay(TimeSpan.FromMilliseconds(80), TestContext.Current.CancellationToken);

    private static async Task Until(Func<bool> done)
    {
        for (var attempt = 0; attempt < 500 && !done(); attempt++)
        {
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }

        Assert.True(done());
    }

    private static void UseDialogs(MainWindowViewModel model, IEditorDialogService dialogs)
        => typeof(MainWindowViewModel).GetField("_dialogs", BindingFlags.NonPublic | BindingFlags.Instance)!
            .SetValue(model, dialogs);

    private static Task PlayMacro(Stage stage, DocumentViewModel document)
    {
        stage.Model.SelectedTab = document;
        stage.Model.PlayEditorStep = step => document.EditorDocument.Insert(0, step.Text);
        return stage.Model.RunSavedMacroCommand.ExecuteAsync(new KeyboardMacro
        {
            Name = "t",
            Steps = [new MacroStep { Kind = MacroStepKind.InsertText, Text = "X" }],
        });
    }

    private static void AssertReleased(Stage stage)
    {
        Assert.True(stage.Model.Order.IsIdle);
        Assert.True(stage.Model.Order.IsSeatFree);
    }

    private static (Task Operation, TaskCompletionSource Release, Task Started) HoldNextShell(
        Stage stage, Func<Task> operation)
    {
        var release = new TaskCompletionSource();
        var started = new TaskCompletionSource();
        stage.Shell.Latency = () =>
        {
            started.TrySetResult();
            return release.Task;
        };
        return (operation(), release, started.Task);
    }

    [Theory]
    [InlineData("save")]
    [InlineData("saveall")]
    [InlineData("reload")]
    public void AMacroDoesNotOvertakeASaveOrReloadAskedBeforeIt(string earlier) => RunStage(async stage =>
    {
        var first = await OpenDocumentAsync(stage, stage.Inner);
        var target = earlier == "saveall"
            ? await OpenDocumentAsync(stage, Path.Combine(stage.Outside, "spare.txt"))
            : first;
        first.Text = "edited";
        target.Text = "edited";

        var held = earlier == "saveall" ? default : await HoldShellAsync(stage, "rename");
        var writes = earlier == "saveall" ? stage.Files.HoldWrites() : null;
        var asked = earlier switch
        {
            "save" => SelectAndRunAsync(stage, target, stage.Model.SaveCommand),
            "saveall" => stage.Model.SaveAllCommand.ExecuteAsync(null),
            _ => SelectAndRunAsync(stage, target, stage.Model.ReloadCommand),
        };
        var macro = PlayMacro(stage, target);
        await Brief();
        var textWhileWaiting = target.Text;
        writes?.SetResult();
        held.Release?.SetResult();
        await Bounded(Task.WhenAll(asked, macro, held.Operation ?? Task.CompletedTask));

        Assert.Equal("edited", textWhileWaiting);
        if (earlier == "reload")
        {
            Assert.Equal("Xinner", target.Text);
            return;
        }

        Assert.Equal("Xedited", target.Text);
        Assert.True(target.IsModified);
        Assert.Equal("edited", File.ReadAllText(target.FilePath!));
    });

    [Fact]
    public void ADeleteAskedDuringSaveAllRunsAfterTheSaveStillInTheList() => RunStage(async stage =>
    {
        var first = await OpenDocumentAsync(stage, stage.Inner);
        var path = Path.Combine(stage.Outside, "spare.txt");
        var second = await OpenDocumentAsync(stage, path);
        first.Text = "first";
        second.Text = "second";
        var writes = stage.Files.HoldWrites();

        var all = stage.Model.SaveAllCommand.ExecuteAsync(null);
        var delete = stage.Model.DeletePathAsync(path);
        await Brief();
        var deletedWhileWaiting = !File.Exists(path);
        writes.SetResult();
        await Bounded(Task.WhenAll(all, delete));

        Assert.False(deletedWhileWaiting);
        Assert.False(File.Exists(path));
        Assert.DoesNotContain(second, stage.Model.Tabs);
    });

    [Fact]
    public void SaveAllWhileACloseIsWaitingForItsSaveStillSavesTheRest() => RunStage(async stage =>
    {
        var closing = await OpenDocumentAsync(stage, stage.Inner);
        var other = await OpenDocumentAsync(stage, Path.Combine(stage.Outside, "spare.txt"));
        closing.Text = "closing";
        other.Text = "other";
        stage.Dialogs.Decision = UnsavedDocumentDecision.Save;
        var (running, release) = await HoldShellAsync(stage, "rename");

        var close = stage.Model.CloseTabCommand.ExecuteAsync(closing);
        var all = stage.Model.SaveAllCommand.ExecuteAsync(null);
        await Brief();
        release.SetResult();
        await Bounded(Task.WhenAll(running, close, all));

        Assert.Equal("other", File.ReadAllText(other.FilePath!));
        Assert.Equal("closing", File.ReadAllText(Path.Combine(stage.Work, "renamed", "inner.txt")));
        Assert.DoesNotContain(closing, stage.Model.Tabs);
        Assert.DoesNotContain("中止", stage.Model.StatusMessage);
    });

    [Theory]
    [InlineData("done")]
    [InlineData("between")]
    [InlineData("seat")]
    public void ExitingRightAfterAnOperationKeepsTheNewPaths(string moment) => RunStage(async stage =>
    {
        var text = await OpenDocumentAsync(stage, stage.Inner);
        var spare = await OpenDocumentAsync(stage, Path.Combine(stage.Outside, "spare.txt"));
        var pdfs = new[] { "a.pdf", "b.pdf" }.Select(name => Path.Combine(stage.Box, name)).ToArray();
        foreach (var pdf in pdfs)
        {
            File.WriteAllBytes(pdf, PdfTextSelectionE2ETests.CreateFixturePdf());
        }

        await stage.Model.OpenPathsAsync(pdfs);
        string[]? captured = null;
        void Capture() => captured ??=
        [
            .. stage.Model.CaptureSession().Tabs
                .Select(tab => tab.FilePath)
                .OfType<string>()
                .Where(path => path.EndsWith(".pdf", StringComparison.Ordinal) || path.EndsWith("inner.txt", StringComparison.Ordinal))
                .Order(StringComparer.Ordinal)
        ];
        var (running, release) = await HoldShellAsync(stage, "rename");
        Task save = Task.CompletedTask;
        TaskCompletionSource? writes = null;
        if (moment == "done")
        {
            text.PropertyChanged += (_, change) =>
            {
                if (change.PropertyName == nameof(DocumentViewModel.FilePath))
                {
                    SynchronizationContext.Current!.Post(_ => Capture(), null);
                }
            };
        }
        else if (moment == "between")
        {
            stage.Model.Tabs.CollectionChanged += (_, change) =>
            {
                if (change.Action == NotifyCollectionChangedAction.Add
                    && change.NewItems!.OfType<PdfDocumentViewModel>().Any())
                {
                    Capture();
                }
            };
        }
        else
        {
            spare.Text = "edited";
            writes = stage.Files.HoldWrites();
            save = SelectAndRunAsync(stage, spare, stage.Model.SaveCommand);
        }

        await Brief();
        release.SetResult();
        if (moment == "seat")
        {
            await Until(() => text.FilePath != stage.Inner);
            await Brief();
            Assert.False(running.IsCompleted);
            Assert.Empty(stage.Model.Tabs.OfType<PdfDocumentViewModel>());
            Capture();
            writes!.SetResult();
        }

        await Bounded(Task.WhenAll(running, save));

        var renamed = Path.Combine(stage.Work, "renamed");
        var expected = new[] { "a.pdf", "b.pdf", "inner.txt" }.Select(name => Path.Combine(renamed, name)).ToArray();
        DisposePdfs(stage);
        Assert.Equal(expected, captured);
    });

    [Theory]
    [InlineData("rename", "success")]
    [InlineData("rename", "failure")]
    [InlineData("rename", "cancel")]
    [InlineData("delete", "success")]
    [InlineData("delete", "failure")]
    [InlineData("delete", "cancel")]
    public void SaveAsDropsTheWaitingSaveOnlyWhenItWrites(string operation, string outcome) => RunStage(async stage =>
    {
        var document = await OpenDocumentAsync(stage, stage.Inner);
        document.Text = "edited";
        var target = Path.Combine(stage.Outside, "spare.txt");
        using var locked = outcome == "failure"
            ? new FileStream(target, FileMode.Open, FileAccess.Read, FileShare.Read)
            : null;
        var (running, release, started) = HoldNextShell(stage, () => operation == "rename"
            ? stage.Model.RenamePathAsync(stage.Inner)
            : stage.Model.DeletePathAsync(stage.Inner));
        await Bounded(started);

        var save = stage.Model.SaveCommand.ExecuteAsync(null);
        stage.Dialogs.SavePath = outcome == "cancel" ? null : target;
        await Bounded(stage.Model.SaveAsCommand.ExecuteAsync(null));
        Assert.False(save.IsCompleted);
        release.SetResult();
        await Bounded(Task.WhenAll(running, save));

        var moved = operation == "rename" ? Path.Combine(stage.Box, "renamed") : stage.Inner;
        if (outcome == "success")
        {
            Assert.Equal("edited", File.ReadAllText(target));
            Assert.Equal(target, document.FilePath);
            Assert.Equal(operation == "rename", File.Exists(moved));
            if (operation == "rename")
            {
                Assert.Equal("inner", File.ReadAllText(moved));
            }
        }
        else
        {
            Assert.Equal("edited", File.ReadAllText(moved));
            Assert.Equal(moved, document.FilePath);
            Assert.Equal(outcome == "failure" ? 1 : 0, stage.Dialogs.Errors.Count);
        }

        AssertReleased(stage);
    });

    [Fact]
    public void ASecondSaveAsReplacesTheOneStillWaiting() => RunStage(async stage =>
    {
        var document = await OpenDocumentAsync(stage, stage.Inner);
        document.Text = "edited";
        var (running, release) = await HoldShellAsync(stage, "rename");

        stage.Dialogs.SavePath = Path.Combine(stage.Box, "one.txt");
        var one = stage.Model.SaveAsCommand.ExecuteAsync(null);
        await Brief();
        Assert.False(one.IsCompleted);
        var two = Path.Combine(stage.Outside, "two.txt");
        stage.Dialogs.SavePath = two;
        await Bounded(stage.Model.SaveAsCommand.ExecuteAsync(null));
        await Bounded(one);
        release.SetResult();
        await Bounded(running);

        Assert.Equal(two, document.FilePath);
        Assert.Equal("edited", File.ReadAllText(two));
        Assert.False(File.Exists(Path.Combine(stage.Work, "renamed", "one.txt")));
        AssertReleased(stage);
    });

    [Fact]
    public void DiscardingAfterTheSaveAsFinishedBehindTheQuestionLosesNothing() => RunStage(async stage =>
    {
        var document = await OpenDocumentAsync(stage, stage.Inner);
        var target = Path.Combine(stage.Outside, "as.txt");
        var answer = new TaskCompletionSource<UnsavedDocumentDecision>();
        var asked = 0;
        UseDialogs(stage.Model, new HookedDialogs
        {
            SavePath = target,
            Unsaved = () =>
            {
                asked++;
                return answer.Task;
            },
        });
        var writes = stage.Files.HoldWrites();

        var save = stage.Model.SaveAsCommand.ExecuteAsync(null);
        var close = stage.Model.CloseTabCommand.ExecuteAsync(document);
        Assert.Equal(1, asked);
        writes.SetResult();
        await Bounded(save);
        answer.SetResult(UnsavedDocumentDecision.Discard);
        await Bounded(close);

        Assert.Equal("inner", File.ReadAllText(target));
        Assert.DoesNotContain(document, stage.Model.Tabs);
        AssertReleased(stage);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ANameTakenBySaveAsWhileItIsTypedIsRefused(bool stillWriting) => RunStage(async stage =>
    {
        var inner = await OpenDocumentAsync(stage, stage.Inner);
        var spare = await OpenDocumentAsync(stage, Path.Combine(stage.Outside, "spare.txt"));
        var taken = Path.Combine(stage.Box, "taken.txt");
        var name = new TaskCompletionSource<string?>();
        var dialogs = new HookedDialogs { SavePath = taken, Prompt = () => name.Task };
        UseDialogs(stage.Model, dialogs);
        var writes = stillWriting ? stage.Files.HoldWrites() : null;

        var rename = stage.Model.RenamePathAsync(stage.Inner);
        await Brief();
        var save = SelectAndRunAsync(stage, spare, stage.Model.SaveAsCommand);
        if (!stillWriting)
        {
            await Bounded(save);
        }

        name.SetResult("taken.txt");
        await Brief();
        writes?.SetResult();
        await Bounded(Task.WhenAll(rename, save));

        Assert.Equal(stage.Inner, inner.FilePath);
        Assert.Equal("inner", File.ReadAllText(stage.Inner));
        Assert.Equal("spare", File.ReadAllText(taken));
        Assert.Single(dialogs.Errors);
        AssertReleased(stage);
    });

    [Fact]
    public void AFailedSaveInSaveAllStopsOnlyWhatComesAfterIt() => RunStage(async stage =>
    {
        var held = await OpenDocumentAsync(stage, stage.Inner);
        var failing = await OpenDocumentAsync(stage, Path.Combine(stage.Outside, "spare.txt"));
        var last = await OpenDocumentAsync(stage, Path.Combine(stage.Outside, "closed.txt"));
        held.Text = "held";
        failing.Text = "failing";
        last.Text = "last";
        using var locked = new FileStream(failing.FilePath!, FileMode.Open, FileAccess.Read, FileShare.Read);
        var (running, release) = await HoldShellAsync(stage, "rename");

        var all = stage.Model.SaveAllCommand.ExecuteAsync(null);
        await Until(() => stage.Dialogs.Errors.Count == 1);
        release.SetResult();
        await Bounded(Task.WhenAll(running, all));

        Assert.Equal("held", File.ReadAllText(held.FilePath!));
        Assert.False(held.IsModified);
        Assert.True(failing.IsModified);
        Assert.True(last.IsModified);
        Assert.Equal("closed", File.ReadAllText(last.FilePath!));
        AssertReleased(stage);
    });

    [Fact]
    public void ADeleteWaitingOnARenamedFolderStopsAndTheSaveGoesThrough() => RunStage(async stage =>
    {
        var document = await OpenDocumentAsync(stage, stage.Inner);
        document.Text = "edited";
        var (running, release) = await HoldShellAsync(stage, "rename");
        var delete = stage.Model.DeletePathAsync(stage.Box);
        await Brief();

        var all = stage.Model.SaveAllCommand.ExecuteAsync(null);
        await Brief();
        release.SetResult();
        await Bounded(Task.WhenAll(running, delete, all));

        Assert.Contains("先の操作で場所か中身が変わったため中止しました", Assert.Single(stage.Dialogs.Errors), StringComparison.Ordinal);
        Assert.Equal("edited", File.ReadAllText(Path.Combine(stage.Work, "renamed", "inner.txt")));
        AssertReleased(stage);
    });

    [Fact]
    public void ACopyWaitingOnARenamedFolderStopsAndTheSaveGoesThrough() => RunStage(async stage =>
    {
        var document = await OpenDocumentAsync(stage, stage.Inner);
        document.Text = "edited";
        await stage.Shell.SetFileClipboardAsync([stage.Box], isCut: false);
        var release = new TaskCompletionSource();
        var started = new TaskCompletionSource();
        stage.Shell.Latency = () =>
        {
            started.TrySetResult();
            return release.Task;
        };
        var running = stage.Model.RenamePathAsync(stage.Box);
        await Bounded(started.Task);
        var paste = stage.Model.PasteIntoFolderAsync(stage.Destination);
        await Brief();

        var all = stage.Model.SaveAllCommand.ExecuteAsync(null);
        await Brief();
        release.SetResult();
        await Bounded(Task.WhenAll(running, paste, all));

        Assert.Contains("先の操作で場所か中身が変わったため中止しました", Assert.Single(stage.Dialogs.Errors), StringComparison.Ordinal);
        Assert.Empty(Directory.GetFileSystemEntries(stage.Destination));
        Assert.Equal("edited", File.ReadAllText(Path.Combine(stage.Work, "renamed", "inner.txt")));
        AssertReleased(stage);
    });

    [Fact]
    public void ARefusedReloadInReloadAllStopsWhatComesAfterIt() => RunStage(async stage =>
    {
        var first = await OpenDocumentAsync(stage, Path.Combine(stage.Outside, "spare.txt"));
        var second = await OpenDocumentAsync(stage, Path.Combine(stage.Outside, "closed.txt"));
        first.Text = "first";
        second.Text = "second";
        var dialogs = new ReplyingDialogs("renamed") { Confirms = false };
        UseDialogs(stage.Model, dialogs);
        var (running, release) = await HoldShellAsync(stage, "rename");
        dialogs.Replies = new Queue<string>(["renamed"]);

        await Bounded(stage.Model.ReloadAllTabsAsync());
        release.SetResult();
        await Bounded(running);

        Assert.Equal(1, dialogs.ConfirmCount);
        Assert.Equal("first", first.Text);
        Assert.Equal("second", second.Text);
        AssertReleased(stage);
    });

    [Fact]
    public void ACancelledSavePathInSaveAllStopsWhatComesAfterIt() => RunStage(async stage =>
    {
        var before = await OpenDocumentAsync(stage, Path.Combine(stage.Outside, "spare.txt"));
        stage.Model.NewDocumentCommand.Execute(null);
        var untitled = (DocumentViewModel)stage.Model.SelectedTab!;
        untitled.Text = "untitled";
        var after = await OpenDocumentAsync(stage, Path.Combine(stage.Outside, "closed.txt"));
        before.Text = "before";
        after.Text = "after";
        var (running, release) = await HoldShellAsync(stage, "rename");

        await Bounded(stage.Model.SaveAllCommand.ExecuteAsync(null));
        release.SetResult();
        await Bounded(running);

        Assert.Equal("before", File.ReadAllText(before.FilePath!));
        Assert.Equal("closed", File.ReadAllText(after.FilePath!));
        Assert.True(after.IsModified);
        AssertReleased(stage);
    });

    [Fact]
    public void RestoringDoesNotStallBehindARenameOfTheStartupFile() => RunStage(async stage =>
    {
        var slow = Directory.CreateDirectory(Path.Combine(stage.Destination, "slow")).FullName;
        var restored = Path.Combine(slow, "restored.txt");
        File.WriteAllText(restored, "restored");
        Assert.True(SessionStateService.Save(new SessionState
        {
            Tabs = [new SessionTabState { Kind = SessionTabKinds.Document, FilePath = restored }],
        }));
        stage.Model.Options.Settings.RestoreSession = true;
        var release = stage.Files.Close(slow);

        var start = stage.Model.InitializeAsync([stage.Inner]);
        var rename = stage.Model.RenamePathAsync(stage.Box);
        await Brief();
        Assert.Empty(stage.Shell.CallsOf(FakeShellFileService.RenameOperation));
        release.SetResult();
        await Bounded(Task.WhenAll(start, rename));

        Assert.Contains(stage.Model.Documents, document => document.FilePath == Path.Combine(stage.Work, "renamed", "inner.txt"));
        AssertReleased(stage);
        SessionStateService.Clear();
    });

    [Fact]
    public void OperationsAskedWhileRestoringRunInTheOrderAsked() => RunStage(async stage =>
    {
        var slow = Directory.CreateDirectory(Path.Combine(stage.Destination, "slow")).FullName;
        var restored = Path.Combine(slow, "restored.txt");
        File.WriteAllText(restored, "restored");
        Assert.True(SessionStateService.Save(new SessionState
        {
            Tabs = [new SessionTabState { Kind = SessionTabKinds.Document, FilePath = restored }],
        }));
        stage.Model.Options.Settings.RestoreSession = true;
        var release = stage.Files.Close(slow);
        stage.Dialogs.Replies = new Queue<string>(["renamed", "made.txt"]);

        var start = stage.Model.InitializeAsync([]);
        var rename = stage.Model.RenamePathAsync(stage.Box);
        var create = stage.Model.CreateItemAsync(stage.Work, isFolder: false);
        var delete = stage.Model.DeletePathAsync(Path.Combine(stage.Outside, "closed.txt"));
        await Brief();
        Assert.Empty(stage.Shell.Calls);
        release.SetResult();
        await Bounded(Task.WhenAll(start, rename, create, delete));

        Assert.Equal(
            [FakeShellFileService.RenameOperation, FakeShellFileService.CreateFileOperation, FakeShellFileService.TrashOperation],
            stage.Shell.Calls.Select(call => call.Operation));
        AssertReleased(stage);
        SessionStateService.Clear();
    });

    [Fact]
    public void NothingStaysHeldHoweverAWaitEnds() => RunStage(async stage =>
    {
        var document = await OpenDocumentAsync(stage, stage.Inner);
        var spare = await OpenDocumentAsync(stage, Path.Combine(stage.Outside, "spare.txt"));
        document.Text = "edited";

        await Bounded(stage.Model.RunShellOperationAsync(
            [stage.Box], () => throw new InvalidOperationException("thrown"), detachPdfs: false));
        AssertReleased(stage);

        stage.Dialogs.NextSavePath = () => throw new InvalidOperationException("picker");
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => Bounded(SelectAndRunAsync(stage, document, stage.Model.SaveAsCommand)));
        AssertReleased(stage);
        stage.Dialogs.NextSavePath = null;

        stage.Dialogs.SavePath = null;
        await Bounded(SelectAndRunAsync(stage, document, stage.Model.SaveAsCommand));
        AssertReleased(stage);

        using (new FileStream(spare.FilePath!, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            spare.Text = "locked";
            await Bounded(SelectAndRunAsync(stage, spare, stage.Model.SaveCommand));
            AssertReleased(stage);
        }

        var (running, release) = await HoldShellAsync(stage, "rename");
        var macro = PlayMacro(stage, document);
        Assert.True(stage.Model.IsWaitingToPlayMacro);
        stage.Model.StopMacro();
        await Bounded(macro);
        stage.Dialogs.Decision = UnsavedDocumentDecision.Discard;
        var save = SelectAndRunAsync(stage, document, stage.Model.SaveCommand);
        macro = PlayMacro(stage, document);
        await Bounded(stage.Model.CloseTabCommand.ExecuteAsync(document));
        await Bounded(macro);
        var delete = stage.Model.DeletePathAsync(spare.FilePath!);
        stage.Model.AbandonWaitingShellOperations();
        await Bounded(delete);
        release.SetResult();
        await Bounded(Task.WhenAll(running, save));
        AssertReleased(stage);
        Assert.Empty(stage.Shell.CallsOf(FakeShellFileService.TrashOperation));
    });

    [Fact]
    public void WhatAMergedMoveLeftBehindIsNotPointedAtTheOtherFile() => RunStage(async stage =>
    {
        var merged = Directory.CreateDirectory(Path.Combine(stage.Destination, "box")).FullName;
        string[] names = ["open.txt", "shut.txt", "view.pdf"];
        string Left(string name) => Path.Combine(stage.Box, "left-" + name);
        string Moved(string name) => Path.Combine(stage.Box, "moved-" + name);
        string There(string path) => Path.Combine(merged, Path.GetFileName(path));
        foreach (var path in names.SelectMany(name => new[] { Left(name), Moved(name) }))
        {
            if (path.EndsWith(".pdf", StringComparison.Ordinal))
            {
                File.WriteAllBytes(path, PdfTextSelectionE2ETests.CreateFixturePdf());
            }
            else
            {
                File.WriteAllText(path, "0123456789\n0123456789");
            }
        }

        var shut = new List<DocumentViewModel>();
        foreach (var path in new[] { Left("shut.txt"), Moved("shut.txt") })
        {
            var document = await OpenDocumentAsync(stage, path);
            document.CaretIndex = 5;
            shut.Add(document);
        }

        var left = await OpenDocumentAsync(stage, Left("open.txt"));
        var moved = await OpenDocumentAsync(stage, Moved("open.txt"));
        left.Bookmarks.Toggle(2);
        moved.Bookmarks.Toggle(2);
        await stage.Model.OpenPathsAsync([Left("view.pdf"), Moved("view.pdf")]);
        foreach (var document in shut)
        {
            await Bounded(stage.Model.CloseTabCommand.ExecuteAsync(document));
        }

        var carets = stage.Model.Options.Settings.CaretPositions;
        Assert.Equal(5, carets[Left("shut.txt")]);
        stage.Shell.TransferInstead = (_, _) =>
        {
            foreach (var name in names)
            {
                File.Move(Moved(name), There(Moved(name)));
                File.Copy(Left(name), There(Left(name)));
            }

            return ShellOperationResult.Success(
            [
                new ShellTransfer(stage.Box, merged),
                .. names.Select(name => new ShellTransfer(Moved(name), There(Moved(name)), MovedWhole: true)),
            ]);
        };
        await stage.Shell.SetFileClipboardAsync([stage.Box], isCut: true);

        await Bounded(stage.Model.PasteIntoFolderAsync(stage.Destination));
        carets = stage.Model.Options.Settings.CaretPositions;
        var pdfs = stage.Model.Tabs.OfType<PdfDocumentViewModel>().Select(pdf => pdf.FilePath).Order(StringComparer.Ordinal).ToArray();
        DisposePdfs(stage);

        Assert.Equal([Left("view.pdf"), There(Moved("view.pdf"))], pdfs.OrderBy(path => path == Left("view.pdf") ? 0 : 1));
        Assert.Equal(Left("open.txt"), left.FilePath);
        Assert.Equal(There(Moved("open.txt")), moved.FilePath);
        Assert.Equal([2], left.Bookmarks.Lines);
        Assert.Equal([2], moved.Bookmarks.Lines);
        Assert.Equal(
            [Left("shut.txt"), There(Moved("shut.txt"))],
            stage.Model.RecentClosedTabPaths.OrderBy(path => path == Left("shut.txt") ? 0 : 1));
        Assert.Equal(5, carets[Left("shut.txt")]);
        Assert.Equal(5, carets[There(Moved("shut.txt"))]);
        Assert.False(carets.ContainsKey(There(Left("shut.txt"))));
        var recent = stage.Model.Options.Settings.RecentFiles;
        foreach (var name in names)
        {
            Assert.Contains(Left(name), recent);
            Assert.Contains(There(Moved(name)), recent);
            Assert.DoesNotContain(There(Left(name)), recent);
        }
    });

    [Fact]
    public void RenamingAnOpenPdfDoesNotMoveTheTreeSelectionToAnotherTabsFile() => RunStage(async stage =>
    {
        var stay = Path.Combine(stage.Work, "stay.txt");
        File.WriteAllText(stay, "stay");
        await OpenDocumentAsync(stage, stay);
        var pdf = Path.Combine(stage.Work, "view.pdf");
        File.WriteAllBytes(pdf, PdfTextSelectionE2ETests.CreateFixturePdf());
        await stage.Model.OpenPathsAsync([pdf]);
        await stage.Model.OpenFolderPathAsync(stage.Work);
        var root = Assert.Single(stage.Model.FolderRoots);
        root.IsExpanded = true;
        await stage.Model.RefreshFolderCommand.ExecuteAsync(null);
        stage.Model.SelectedTreeNode = root.Children.Single(node => node.Name == "view.pdf");
        stage.Dialogs.Replies = new Queue<string>(["other.pdf"]);

        await Bounded(stage.Model.RenamePathAsync(pdf));
        await Brief();
        var selected = stage.Model.SelectedTreeNode?.Name;
        DisposePdfs(stage);

        Assert.Equal("other.pdf", selected);
    });

    [Fact]
    public void AQuestionQueuedBehindAnotherIsAskedOnlyAboutWhatIsStillThere() => fixture.Run(() =>
    {
        using var scope = new MainWindowE2ETestHelper.Scope();
        var model = scope.Model;
        var window = scope.Window;
        var service = new EditorDialogService(window);
        UseDialogs(model, service);
        MainWindowE2ETestHelper.SettleOutsideChanges(window);

        AppDialogWindow[] Shown() => [.. window.OwnedWindows.OfType<AppDialogWindow>()];
        var label = string.Empty;
        void Wait(Func<bool> done)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            while (!done() && watch.Elapsed < TimeSpan.FromSeconds(5))
            {
                Dispatcher.UIThread.RunJobs();
                Thread.Sleep(1);
            }

            Assert.True(done(), label);
        }

        void Press(string label)
        {
            Wait(() => Shown().Length == 1);
            var dialog = Shown()[0];
            dialog.GetVisualDescendants().OfType<Button>().Single(button => label.Equals(button.Content))
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Wait(() => !Shown().Contains(dialog));
        }

        model.SelectedDocument!.Text = "keeps the window open";
        var run = 0;
        foreach (var route in new[] { "reload", "external" })
        foreach (var meanwhile in new[] { "closed", "saved", "reverted", "edited-yes", "edited-no" })
        {
            if (route == "reload" && meanwhile == "edited-no")
            {
                continue;
            }

            label = $"{route} {meanwhile}";
            var path = Path.Combine(scope.Path, $"{run++}.txt");
            File.WriteAllText(path, "original");
            MainWindowE2ETestHelper.Pump(model.OpenPathsAsync([path]));
            var document = model.Documents.Single(item => item.FilePath == path);
            model.SelectedTab = document;
            document.EditorDocument.Insert(0, "mine ");
            if (route == "external" || meanwhile == "saved")
            {
                File.WriteAllText(path, "theirs, changed");
            }

            Task Ask() => route == "reload"
                ? model.ReloadCommand.ExecuteAsync(null)
                : model.ProcessExternalFileChangeAsync(path);

            var blocker = meanwhile switch
            {
                "closed" => model.CloseTabCommand.ExecuteAsync(document),
                "saved" => model.SaveCommand.ExecuteAsync(null),
                _ => service.ShowErrorAsync("blocker", "blocker"),
            };
            Wait(() => Shown().Length == 1);
            var asked = Ask();
            Dispatcher.UIThread.RunJobs();

            switch (meanwhile)
            {
                case "closed":
                    Press("保存しない");
                    break;
                case "saved":
                    Press("はい");
                    break;
                case "reverted":
                    document.EditorDocument.UndoStack.Undo();
                    Assert.False(document.IsModified);
                    Press("閉じる");
                    break;
                default:
                    document.EditorDocument.Insert(0, "newer ");
                    Press("閉じる");
                    Press(meanwhile == "edited-yes" ? "はい" : "いいえ");
                    break;
            }

            Wait(() => asked.IsCompleted && blocker.IsCompleted || Shown().Length > 0);
            Assert.Equal((label, string.Empty), (label, string.Join(',', Shown().Select(dialog => dialog.Title))));
            MainWindowE2ETestHelper.Pump(asked);
            MainWindowE2ETestHelper.Pump(blocker);
            var disk = File.ReadAllText(path);
            var expected = meanwhile switch
            {
                "closed" => (false, disk),
                "saved" => (true, "mine original"),
                "edited-no" => (true, "newer mine original"),
                _ => (true, disk),
            };
            Assert.Equal((label, expected), (label, (model.Tabs.Contains(document), model.Tabs.Contains(document) ? document.Text : disk)));
            Assert.True(model.Order.IsIdle);
        }
    });

    private sealed class HookedDialogs : IEditorDialogService
    {
        public List<string> Errors { get; } = [];
        public string? SavePath { get; init; }
        public Func<Task<string?>>? Prompt { get; init; }
        public Func<Task<UnsavedDocumentDecision>>? Unsaved { get; init; }
        public Task<IReadOnlyList<string>> PickOpenPathsAsync() => Task.FromResult<IReadOnlyList<string>>([]);
        public Task<string?> PickSavePathAsync(string suggestedFileName) => Task.FromResult(SavePath);
        public Task<UnsavedDocumentDecision> ConfirmUnsavedAsync(string documentName)
            => Unsaved?.Invoke() ?? Task.FromResult(UnsavedDocumentDecision.Cancel);
        public Task ShowErrorAsync(string title, string message)
        {
            Errors.Add(message);
            return Task.CompletedTask;
        }

        public Task<int?> PickLineNumberAsync(int currentLine, int maximumLine) => Task.FromResult<int?>(null);
        public Task<GrepQuery?> PickGrepQueryAsync(GrepQuery initial) => Task.FromResult<GrepQuery?>(null);
        public Task<string?> PromptTextAsync(string title, string message, string initialText)
            => Prompt?.Invoke() ?? Task.FromResult<string?>(null);
        public Task<bool> ConfirmAsync(string title, string message) => Task.FromResult(true);
        public Task CheckForUpdatesAsync(bool manually) => Task.CompletedTask;
    }
}
