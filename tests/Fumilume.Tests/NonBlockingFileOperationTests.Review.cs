using Fumilume.Models;
using Fumilume.Services;
using Fumilume.ViewModels;

namespace Fumilume.Tests;

public sealed partial class NonBlockingFileOperationTests
{
    [Fact]
    public void AFailedDialogInSaveAllDoesNotKeepTheSeat() => RunReview(async stage =>
    {
        var broken = await OpenReviewAsync(stage, stage.Inner);
        var later = await OpenReviewAsync(stage, Path.Combine(stage.Outside, "spare.txt"));
        broken.Text = "edited";
        later.Text = "later";
        File.Delete(stage.Inner);
        Directory.CreateDirectory(stage.Inner);
        stage.Dialogs.ErrorFails = true;
        stage.Dialogs.Overwrite = true;

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => Bounded(stage.Model.SaveAllCommand.ExecuteAsync(null)));

        Assert.Equal("spare", File.ReadAllText(later.FilePath!));
        Assert.True(stage.Model.Order.IsIdle);
        stage.Model.SelectedTab = later;
        await Bounded(stage.Model.SaveCommand.ExecuteAsync(null));
        Assert.Equal("later", File.ReadAllText(later.FilePath!));
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnExternalReloadDoesNotOvertakeASaveAsAskedBeforeIt(bool cancelled) => RunReview(async stage =>
    {
        var document = await OpenReviewAsync(stage, stage.Inner);
        var target = Path.Combine(stage.Outside, "as.txt");
        var picker = new TaskCompletionSource<string?>();
        stage.Dialogs.Pick = () => picker.Task;

        var save = stage.Model.SaveAsCommand.ExecuteAsync(null);
        File.WriteAllText(stage.Inner, "outside text");
        var external = stage.Model.ProcessExternalFileChangeAsync(stage.Inner);
        await Settle();
        picker.SetResult(cancelled ? null : target);
        await Bounded(save);
        await Bounded(external);

        if (cancelled)
        {
            Assert.Equal("outside text", document.Text);
        }
        else
        {
            Assert.Equal("inner", File.ReadAllText(target));
            Assert.Equal("inner", document.Text);
        }
    });

    [Fact]
    public void ASaveAsStillEscapesAnExternalReloadHeldByAnOperation() => RunReview(async stage =>
    {
        var document = await OpenReviewAsync(stage, stage.Inner);
        var target = Path.Combine(stage.Outside, "escape.txt");
        stage.Dialogs.SavePath = target;
        var release = new TaskCompletionSource();
        var started = new TaskCompletionSource();
        stage.Shell.Latency = () =>
        {
            started.TrySetResult();
            return release.Task;
        };
        var rename = stage.Model.RenamePathAsync(stage.Box);
        await Bounded(started.Task);
        var external = stage.Model.ProcessExternalFileChangeAsync(stage.Inner);

        await Bounded(stage.Model.SaveAsCommand.ExecuteAsync(null));

        Assert.Equal("inner", File.ReadAllText(target));
        release.SetResult();
        await Bounded(rename);
        await Bounded(external);
        Assert.Equal(target, document.FilePath);
    });

    [Fact]
    public void ClosingWhileASaveIsWritingAsksEvenAfterUndo() => RunReview(async stage =>
    {
        stage.Model.Options.RestoreSession = false;
        var document = await OpenReviewAsync(stage, stage.Inner);
        document.EditorDocument.Insert(0, "half ");
        var release = stage.Files.HoldWrites();
        var save = stage.Model.SaveCommand.ExecuteAsync(null);
        await Settle();
        document.EditorDocument.UndoStack.Undo();
        Assert.False(document.IsModified);

        Assert.True(stage.Model.LosesContentWithoutConfirmation);
        await Bounded(document.CloseTabCommand.ExecuteAsync(null));

        Assert.Equal(1, stage.Dialogs.UnsavedAsked);
        Assert.Contains(document, stage.Model.Tabs);
        release.SetResult();
        await Bounded(save);
        Assert.Equal("half inner", File.ReadAllText(stage.Inner));
    });

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void AFileMadeAfterTheSaveDestinationWasPickedIsNotOverwrittenSilently(bool untitled, bool overwrite)
        => RunReview(async stage =>
        {
            var blocker = await OpenReviewAsync(stage, Path.Combine(stage.Outside, "spare.txt"));
            DocumentViewModel document;
            if (untitled)
            {
                stage.Model.NewDocumentCommand.Execute(null);
                document = stage.Model.SelectedDocument!;
            }
            else
            {
                document = await OpenReviewAsync(stage, Path.Combine(stage.Outside, "inner.txt"));
            }

            document.Text = "mine";
            blocker.Text = "blocking";
            stage.Model.SelectedTab = blocker;
            var release = stage.Files.HoldWrites();
            var blocking = stage.Model.SaveCommand.ExecuteAsync(null);
            stage.Model.SelectedTab = document;
            var target = Path.Combine(stage.Outside, "new.txt");
            stage.Dialogs.SavePath = target;
            stage.Dialogs.Overwrite = overwrite;
            var save = untitled
                ? stage.Model.SaveCommand.ExecuteAsync(null)
                : stage.Model.SaveAsCommand.ExecuteAsync(null);
            await Settle();
            File.WriteAllText(target, "theirs");
            release.SetResult();
            await Bounded(blocking);
            await Bounded(save);

            Assert.Equal(1, stage.Dialogs.ConfirmCount);
            Assert.Equal(overwrite ? "mine" : "theirs", File.ReadAllText(target));
            Assert.Equal("mine", document.Text);
            Assert.Equal(!overwrite, document.IsModified);
        });

    [Fact]
    public void PickingAnExistingFileOrTheCurrentPathIsNotAskedAgain() => RunReview(async stage =>
    {
        var document = await OpenReviewAsync(stage, stage.Inner);
        document.Text = "mine";
        var existing = Path.Combine(stage.Outside, "spare.txt");
        stage.Dialogs.SavePath = existing;
        await Bounded(stage.Model.SaveAsCommand.ExecuteAsync(null));
        await Bounded(stage.Model.SaveAsCommand.ExecuteAsync(null));
        File.Delete(existing);
        await Bounded(stage.Model.SaveAsCommand.ExecuteAsync(null));

        Assert.Equal(0, stage.Dialogs.ConfirmCount);
        Assert.Equal("mine", File.ReadAllText(existing));
    });

    [Fact]
    public void TurningBackupsOnWhileASaveWaitsCoversTheBackupBehindALink() => fixture.Run(() =>
    {
        using var storage = new TemporaryStorage();
        var real = Path.Combine(storage.Path, "real.txt");
        var link = Path.Combine(storage.Path, "link.txt");
        var spare = Path.Combine(storage.Path, "spare.txt");
        File.WriteAllText(real + ".bak", "old");
        File.WriteAllText(link, "linked");
        File.WriteAllText(spare, "spare");
        var shell = new FakeShellFileService(Path.Combine(storage.Path, "trash"));
        var files = new LinkedBackupFiles(link, real);
        var model = new MainWindowViewModel(files, new ReviewDialogs(), new AppSettings(), shellFiles: shell);

        SingleThreadedAsync.Run(async () =>
        {
            await model.OpenPathsAsync([link, spare]);
            var document = model.Documents.Single(item => item.FilePath == link);
            var blocker = model.Documents.Single(item => item.FilePath == spare);
            var release = new TaskCompletionSource();
            var started = new TaskCompletionSource();
            shell.Latency = () =>
            {
                started.TrySetResult();
                return release.Task;
            };
            var delete = model.DeletePathAsync(real + ".bak");
            await Bounded(started.Task);
            var writes = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            files.Writes = writes.Task;
            blocker.Text = "blocking";
            model.SelectedTab = blocker;
            var blocking = model.SaveCommand.ExecuteAsync(null);
            document.Text = "edited";
            model.SelectedTab = document;
            var save = model.SaveCommand.ExecuteAsync(null);

            model.Options.CreateBackupOnSave = true;
            writes.SetResult();
            await Bounded(blocking);
            await Settle();

            Assert.False(save.IsCompleted);
            release.SetResult();
            await Bounded(delete);
            await Bounded(save);
            Assert.Equal("edited", File.ReadAllText(link));
        });
    });

    private sealed class LinkedBackupFiles(string link, string real) : IDocumentFileService
    {
        private readonly DocumentFileService _inner = new();

        public Task Writes { get; set; } = Task.CompletedTask;

        public int Count { get; private set; }

        public Task<TextDocumentContent> ReadAsync(string path, CancellationToken cancellationToken = default)
            => _inner.ReadAsync(path, cancellationToken);

        public async Task WriteAsync(
            string path, TextDocumentContent content, bool createBackup, CancellationToken cancellationToken = default)
        {
            Count++;
            await Writes;
            await _inner.WriteAsync(path, content, createBackup, cancellationToken);
        }

        public Task<IReadOnlyList<string>> BackupPathsAsync(string path)
            => Task.FromResult<IReadOnlyList<string>>(path == link ? [real, real + ".bak"] : [path + ".bak"]);
    }

    [Fact]
    public void AReloadWaitingForAnOperationDoesNotDisableTheNextOne() => RunReview(async stage =>
    {
        var held = await OpenReviewAsync(stage, stage.Inner);
        var free = await OpenReviewAsync(stage, Path.Combine(stage.Outside, "spare.txt"));
        var release = new TaskCompletionSource();
        var started = new TaskCompletionSource();
        stage.Shell.Latency = () =>
        {
            started.TrySetResult();
            return release.Task;
        };
        var rename = stage.Model.RenamePathAsync(stage.Box);
        await Bounded(started.Task);
        stage.Model.SelectedTab = held;
        var first = stage.Model.ReloadCommand.ExecuteAsync(null);
        var again = stage.Model.ReloadCommand.ExecuteAsync(null);
        stage.Model.SelectedTab = free;
        File.WriteAllText(free.FilePath!, "changed");

        Assert.True(stage.Model.ReloadCommand.CanExecute(null));
        await Bounded(stage.Model.ReloadCommand.ExecuteAsync(null));

        Assert.Equal("changed", free.Text);
        release.SetResult();
        await Bounded(rename);
        await Bounded(first);
        await Bounded(again);
    });

    [Fact]
    public void ReloadingAllDoesNotCountAFileThatCouldNotBeRead() => RunReview(async stage =>
    {
        await OpenReviewAsync(stage, stage.Inner);
        var kept = await OpenReviewAsync(stage, Path.Combine(stage.Outside, "spare.txt"));
        File.Delete(stage.Inner);
        File.WriteAllText(kept.FilePath!, "changed");

        await Bounded(stage.Model.ReloadAllTabsAsync());

        Assert.Equal("changed", kept.Text);
        Assert.Equal("1 件の文書を開き直しました", stage.Model.StatusMessage);
    });

    [Fact]
    public void AnUnmodifiedDocumentWhoseDestinationIsBeingPickedHasNothingToLose() => RunReview(async stage =>
    {
        stage.Model.Options.RestoreSession = false;
        var document = await OpenReviewAsync(stage, stage.Inner);
        var picker = new TaskCompletionSource<string?>();
        stage.Dialogs.Pick = () => picker.Task;
        var save = stage.Model.SaveAsCommand.ExecuteAsync(null);

        Assert.False(stage.Model.LosesContentWithoutConfirmation);
        await Bounded(document.CloseTabCommand.ExecuteAsync(null));

        Assert.Equal(0, stage.Dialogs.UnsavedAsked);
        Assert.DoesNotContain(document, stage.Model.Tabs);
        picker.SetResult(null);
        await Bounded(save);
    });

    [Fact]
    public void ClosingRightAfterThePickerAsksBeforeDroppingTheSaveAs() => RunReview(async stage =>
    {
        stage.Model.Options.RestoreSession = false;
        var document = await OpenReviewAsync(stage, stage.Inner);
        var target = Path.Combine(stage.Outside, "kept.txt");
        stage.Dialogs.SavePath = target;
        var release = new TaskCompletionSource();
        stage.Files.Latency = () => release.Task;
        var save = stage.Model.SaveAsCommand.ExecuteAsync(null);

        Assert.True(stage.Model.LosesContentWithoutConfirmation);
        await Bounded(document.CloseTabCommand.ExecuteAsync(null));

        Assert.Equal(1, stage.Dialogs.UnsavedAsked);
        Assert.Contains(document, stage.Model.Tabs);
        release.SetResult();
        await Bounded(save);
        Assert.Equal("inner", File.ReadAllText(target));
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AskingToReloadAgainDoesNotRepeatTheSameQuestion(bool all) => RunReview(async stage =>
    {
        var document = await OpenReviewAsync(stage, stage.Inner);
        var other = await OpenReviewAsync(stage, Path.Combine(stage.Outside, "spare.txt"));
        document.Text = "mine";
        other.Text = "theirs";
        var turn = new TaskCompletionSource();
        stage.Dialogs.ConfirmTurn = turn.Task;
        stage.Model.SelectedTab = document;
        var first = stage.Model.ReloadCommand.ExecuteAsync(null);
        var again = all ? stage.Model.ReloadAllTabsAsync() : stage.Model.ReloadCommand.ExecuteAsync(null);
        stage.Model.SelectedTab = other;
        var elsewhere = all ? stage.Model.ReloadAllTabsAsync() : stage.Model.ReloadCommand.ExecuteAsync(null);

        turn.SetResult();
        await Bounded(Task.WhenAll(first, again, elsewhere));

        Assert.Equal(2, stage.Dialogs.ConfirmCount);
    });

    [Fact]
    public void AReloadAskedAgainSurvivesTheStopOfReloadingAll() => RunReview(async stage =>
    {
        var asked = await OpenReviewAsync(stage, stage.Inner);
        var second = Path.Combine(stage.Box, "second.txt");
        File.WriteAllText(second, "second");
        var again = await OpenReviewAsync(stage, second);
        asked.Text = "mine";
        var release = new TaskCompletionSource();
        var started = new TaskCompletionSource();
        stage.Shell.Latency = () =>
        {
            started.TrySetResult();
            return release.Task;
        };
        var rename = stage.Model.RenamePathAsync(stage.Box);
        await Bounded(started.Task);
        var all = stage.Model.ReloadAllTabsAsync();
        again.Text = "theirs";
        stage.Dialogs.Answers.Enqueue(false);
        stage.Dialogs.Answers.Enqueue(true);
        stage.Model.SelectedTab = again;
        var single = stage.Model.ReloadCommand.ExecuteAsync(null);

        release.SetResult();
        await Bounded(Task.WhenAll(rename, all, single));

        Assert.Equal("second", again.Text);
    });

    [Fact]
    public void RefusingOnceStopsReloadingAllThatWasAskedTwice() => RunReview(async stage =>
    {
        var second = Path.Combine(stage.Box, "second.txt");
        File.WriteAllText(second, "second");
        var asked = await OpenReviewAsync(stage, stage.Inner);
        var other = await OpenReviewAsync(stage, second);
        asked.Text = "mine";
        other.Text = "theirs";
        var release = new TaskCompletionSource();
        var started = new TaskCompletionSource();
        stage.Shell.Latency = () =>
        {
            started.TrySetResult();
            return release.Task;
        };
        var rename = stage.Model.RenamePathAsync(stage.Box);
        await Bounded(started.Task);
        var first = stage.Model.ReloadAllTabsAsync();
        var again = stage.Model.ReloadAllTabsAsync();

        release.SetResult();
        await Bounded(Task.WhenAll(rename, first, again));

        Assert.Equal(1, stage.Dialogs.ConfirmCount);
        Assert.Equal("theirs", other.Text);
    });

    [Fact]
    public void TheSessionKeepsTextUndoneWhileItsSaveIsWriting() => RunReview(async stage =>
    {
        var document = await OpenReviewAsync(stage, stage.Inner);
        document.EditorDocument.Insert(0, "half ");
        var release = stage.Files.HoldWrites();
        var save = stage.Model.SaveCommand.ExecuteAsync(null);
        await Settle();
        document.EditorDocument.UndoStack.Undo();
        Assert.False(document.IsModified);

        var kept = Assert.Single(stage.Model.CaptureSession().Tabs);

        Assert.True(kept.IsModified);
        Assert.Equal("inner", kept.Text);
        release.SetResult();
        await Bounded(save);
    });

    [Fact]
    public void AReloadWithdrawnAfterItsTabClosedIsNotCounted() => RunReview(async stage =>
    {
        var second = Path.Combine(stage.Box, "second.txt");
        File.WriteAllText(second, "second");
        var asked = await OpenReviewAsync(stage, stage.Inner);
        var closed = await OpenReviewAsync(stage, second);
        asked.Text = "mine";
        var release = new TaskCompletionSource();
        var started = new TaskCompletionSource();
        stage.Shell.Latency = () =>
        {
            started.TrySetResult();
            return release.Task;
        };
        var rename = stage.Model.RenamePathAsync(stage.Box);
        await Bounded(started.Task);
        var reload = stage.Model.ReloadAllTabsAsync();
        await Bounded(closed.CloseTabCommand.ExecuteAsync(null));

        release.SetResult();
        await Bounded(rename);
        await Bounded(reload);

        Assert.Equal("0 件を開き直し、残りを中止しました", stage.Model.StatusMessage);
    });

    [Fact]
    public void AFileMadeWhileThePickedPathIsResolvedIsNotOverwrittenSilently() => RunReview(async stage =>
    {
        await OpenReviewAsync(stage, stage.Inner);
        var target = Path.Combine(stage.Outside, "late.txt");
        stage.Dialogs.SavePath = target;
        var release = new TaskCompletionSource();
        var asked = 0;
        stage.Files.Latency = () => ++asked == 2 ? release.Task : Task.CompletedTask;
        var save = stage.Model.SaveAsCommand.ExecuteAsync(null);
        await Settle();
        File.WriteAllText(target, "theirs");

        release.SetResult();
        await Bounded(save);

        Assert.Equal(1, stage.Dialogs.ConfirmCount);
        Assert.Equal("theirs", File.ReadAllText(target));
    });

    [Fact]
    public void OpeningAFileDoesNotDropAnEmptyDocumentBeingSaved() => RunReview(async stage =>
    {
        var empty = stage.Model.SelectedDocument!;
        stage.Dialogs.SavePath = Path.Combine(stage.Box, "empty.txt");
        var release = new TaskCompletionSource();
        var started = new TaskCompletionSource();
        stage.Shell.Latency = () =>
        {
            started.TrySetResult();
            return release.Task;
        };
        var rename = stage.Model.RenamePathAsync(stage.Box);
        await Bounded(started.Task);
        var save = stage.Model.SaveCommand.ExecuteAsync(null);
        await Settle();
        await Bounded(stage.Model.OpenPathsAsync([Path.Combine(stage.Outside, "spare.txt")]));

        Assert.Contains(empty, stage.Model.Tabs);
        release.SetResult();
        await Bounded(rename);
        await Bounded(save);
        Assert.NotNull(empty.FilePath);
        Assert.True(File.Exists(empty.FilePath));
    });

    [Fact]
    public void AnOutsideWriteAfterASessionKeptDuringASaveIsAskedOnce() => RunReview(async stage =>
    {
        var document = await OpenReviewAsync(stage, stage.Inner);
        document.EditorDocument.Insert(0, "half ");
        var release = stage.Files.HoldWrites();
        var save = stage.Model.SaveCommand.ExecuteAsync(null);
        await Settle();
        document.EditorDocument.UndoStack.Undo();
        SessionStateService.Save(stage.Model.CaptureSession(), clearRecovery: true);
        release.SetResult();
        await Bounded(save);
        File.WriteAllText(stage.Inner, "written while closed");

        var dialogs = new ReviewDialogs();
        var restored = new MainWindowViewModel(new DocumentFileService(), dialogs, new AppSettings());
        await Bounded(restored.InitializeAsync([]));
        await Bounded(restored.ProcessExternalFileChangeAsync(stage.Inner));
        await Bounded(restored.ProcessExternalFileChangeAsync(stage.Inner));

        Assert.Equal(1, dialogs.ConfirmCount);
        Assert.Equal("inner", restored.Documents.Single(item => item.FilePath == stage.Inner).Text);
    });

    [Fact]
    public void ASaveAsStillWaitingKeepsAnUnmodifiedDocumentUnmodified() => RunReview(async stage =>
    {
        File.WriteAllText(stage.Inner, "a\r\nb\nc");
        var document = await OpenReviewAsync(stage, stage.Inner);
        stage.Dialogs.SavePath = Path.Combine(stage.Outside, "mixed.txt");
        var release = new TaskCompletionSource();
        stage.Files.Latency = () => release.Task;
        var save = stage.Model.SaveAsCommand.ExecuteAsync(null);

        var kept = Assert.Single(stage.Model.CaptureSession().Tabs);

        Assert.False(kept.IsModified);
        Assert.Null(kept.Text);
        release.SetResult();
        await Bounded(save);
        Assert.False(document.IsModified);
    });

    [Theory]
    [InlineData("forwarded")]
    [InlineData("restore")]
    [InlineData("rename")]
    public void AnEmptyDocumentBeingSavedIsNotRemovedAsUnused(string route) => RunReview(async stage =>
    {
        var spare = Path.Combine(stage.Outside, "spare.txt");
        var picker = new TaskCompletionSource<string?>();
        stage.Dialogs.Pick = () => picker.Task;
        var release = new TaskCompletionSource();
        var target = Path.Combine(stage.Outside, "empty.txt");
        DocumentViewModel empty;
        Task save;

        if (route == "forwarded")
        {
            empty = stage.Model.SelectedDocument!;
            save = stage.Model.SaveCommand.ExecuteAsync(null);
            await Bounded(stage.Model.OpenForwardedPathsAsync([spare]));
        }
        else if (route == "restore")
        {
            SessionStateService.Save(
                new SessionState { Tabs = [new SessionTabState { Kind = SessionTabKinds.Document, FilePath = spare }] },
                clearRecovery: true);
            empty = stage.Model.SelectedDocument!;
            stage.Files.Latency = () => release.Task;
            var restore = stage.Model.InitializeAsync([]);
            save = stage.Model.SaveCommand.ExecuteAsync(null);
            release.SetResult();
            await Bounded(restore);
        }
        else
        {
            var pdf = Path.Combine(stage.Box, "only.pdf");
            File.WriteAllBytes(pdf, PdfTextSelectionE2ETests.CreateFixturePdf());
            await stage.Model.OpenPathsAsync([pdf]);
            var started = new TaskCompletionSource();
            stage.Shell.Latency = () =>
            {
                started.TrySetResult();
                return release.Task;
            };
            var rename = stage.Model.RenamePathAsync(stage.Box);
            await Bounded(started.Task);
            empty = Assert.Single(stage.Model.Documents);
            save = stage.Model.SaveCommand.ExecuteAsync(null);
            release.SetResult();
            await Bounded(rename);
        }

        Assert.Contains(empty, stage.Model.Tabs);
        picker.SetResult(target);
        await Bounded(save);
        Assert.Equal(target, empty.FilePath);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RefusingToOverwriteAnOutsideChangeDropsTheQueuedSaves(bool all) => RunReview(async stage =>
    {
        var document = await OpenReviewAsync(stage, stage.Inner);
        document.Text = "mine";
        File.WriteAllText(stage.Inner, "theirs");
        var turn = new TaskCompletionSource();
        stage.Dialogs.ConfirmTurn = turn.Task;
        Task Save() => all
            ? stage.Model.SaveAllCommand.ExecuteAsync(null)
            : stage.Model.SaveCommand.ExecuteAsync(null);
        var saves = new[] { Save(), Save(), Save() };
        await Settle();

        turn.SetResult();
        await Bounded(Task.WhenAll(saves));

        Assert.Equal(1, stage.Dialogs.ConfirmCount);
        Assert.Equal("theirs", File.ReadAllText(stage.Inner));
    });

    [Fact]
    public void ReloadingAllAgainWhileItWaitsKeepsTheStatus() => RunReview(async stage =>
    {
        var document = await OpenReviewAsync(stage, stage.Inner);
        document.Text = "mine";
        var turn = new TaskCompletionSource();
        stage.Dialogs.ConfirmTurn = turn.Task;
        var first = stage.Model.ReloadAllTabsAsync();
        stage.Model.StatusMessage = "waiting";

        await Bounded(stage.Model.ReloadAllTabsAsync());

        Assert.Equal("waiting", stage.Model.StatusMessage);
        turn.SetResult();
        await Bounded(first);
    });

    [Theory]
    [InlineData("save-as")]
    [InlineData("macro")]
    [InlineData("reload")]
    public void ASaveAskedAfterOtherWorkIsNotFoldedIntoTheRefusedOne(string between) => RunReview(async stage =>
    {
        var document = await OpenReviewAsync(stage, stage.Inner);
        document.Text = "mine";
        File.WriteAllText(stage.Inner, "theirs");
        var turn = new TaskCompletionSource();
        stage.Dialogs.ConfirmTurn = turn.Task;
        foreach (var answer in between == "reload" ? new[] { false, false, true } : [false, true])
        {
            stage.Dialogs.Answers.Enqueue(answer);
        }

        var picker = new TaskCompletionSource<string?>();
        stage.Dialogs.Pick = () => picker.Task;
        stage.Model.PlayEditorStep = _ => { };
        var first = stage.Model.SaveCommand.ExecuteAsync(null);
        var middle = between switch
        {
            "save-as" => stage.Model.SaveAsCommand.ExecuteAsync(null),
            "macro" => stage.Model.RunSavedMacroCommand.ExecuteAsync(new KeyboardMacro
            {
                Name = "m",
                Steps = [new MacroStep { Kind = MacroStepKind.InsertText, Text = "x" }],
            }),
            _ => stage.Model.ReloadCommand.ExecuteAsync(null),
        };
        var last = stage.Model.SaveCommand.ExecuteAsync(null);
        await Settle();

        turn.SetResult();
        picker.SetResult(null);
        await Bounded(Task.WhenAll(first, middle, last));

        Assert.Equal("mine", File.ReadAllText(stage.Inner));
    });

    [Fact]
    public void SaveAllLeavesOutADocumentWhoseSaveIsStillAsking() => RunReview(async stage =>
    {
        var asked = await OpenReviewAsync(stage, stage.Inner);
        var other = await OpenReviewAsync(stage, Path.Combine(stage.Outside, "spare.txt"));
        asked.Text = "mine";
        other.Text = "other";
        File.WriteAllText(stage.Inner, "theirs");
        var turn = new TaskCompletionSource();
        stage.Dialogs.ConfirmTurn = turn.Task;
        stage.Model.SelectedTab = asked;
        var save = stage.Model.SaveCommand.ExecuteAsync(null);
        var all = stage.Model.SaveAllCommand.ExecuteAsync(null);
        await Settle();

        turn.SetResult();
        await Bounded(Task.WhenAll(save, all));

        Assert.Equal(1, stage.Dialogs.ConfirmCount);
        Assert.Equal("other", File.ReadAllText(other.FilePath!));
    });

    [Fact]
    public void ASaveJoinedInARefusedSaveAllIsStillWritten() => RunReview(async stage =>
    {
        var asked = await OpenReviewAsync(stage, stage.Inner);
        var other = await OpenReviewAsync(stage, Path.Combine(stage.Outside, "spare.txt"));
        asked.Text = "mine";
        other.Text = "other";
        File.WriteAllText(stage.Inner, "theirs");
        var turn = new TaskCompletionSource();
        stage.Dialogs.ConfirmTurn = turn.Task;
        var all = stage.Model.SaveAllCommand.ExecuteAsync(null);
        stage.Model.SelectedTab = other;
        var save = stage.Model.SaveCommand.ExecuteAsync(null);
        await Settle();

        turn.SetResult();
        await Bounded(Task.WhenAll(all, save));

        Assert.Equal("other", File.ReadAllText(other.FilePath!));
        Assert.Equal("theirs", File.ReadAllText(stage.Inner));
    });

    [Fact]
    public void ANoticeBetweenTwoRefusedSavesAsksNothingMore() => RunReview(async stage =>
    {
        var document = await OpenReviewAsync(stage, stage.Inner);
        document.Text = "mine";
        File.WriteAllText(stage.Inner, "theirs");
        var turn = new TaskCompletionSource();
        stage.Dialogs.ConfirmTurn = turn.Task;
        var first = stage.Model.SaveCommand.ExecuteAsync(null);
        var notice = stage.Model.ProcessExternalFileChangeAsync(stage.Inner);
        var second = stage.Model.SaveCommand.ExecuteAsync(null);
        await Settle();

        turn.SetResult();
        await Bounded(Task.WhenAll(first, notice, second));

        Assert.Equal(1, stage.Dialogs.ConfirmCount);
        Assert.Equal("theirs", File.ReadAllText(stage.Inner));
    });

    [Fact]
    public void ARefusedOverwriteIsNotAskedAgainUntilTheFileChangesAgain() => RunReview(async stage =>
    {
        var document = await OpenReviewAsync(stage, stage.Inner);
        document.Text = "mine";
        File.WriteAllText(stage.Inner, "theirs");
        await Bounded(stage.Model.SaveCommand.ExecuteAsync(null));

        await Bounded(stage.Model.ProcessExternalFileChangeAsync(stage.Inner));
        Assert.Equal(1, stage.Dialogs.ConfirmCount);

        File.WriteAllText(stage.Inner, "theirs again");
        await Bounded(stage.Model.ProcessExternalFileChangeAsync(stage.Inner));
        Assert.Equal(2, stage.Dialogs.ConfirmCount);
    });

    [Fact]
    public void ExitWaitsForTheWriteBeforeKeepingTheSession() => RunReview(async stage =>
    {
        await Bounded(stage.Model.InitializeAsync([]));
        var document = await OpenReviewAsync(stage, stage.Inner);
        document.EditorDocument.Insert(0, "half ");
        var release = stage.Files.HoldWrites();
        var save = stage.Model.SaveCommand.ExecuteAsync(null);
        await Settle();
        document.EditorDocument.UndoStack.Undo();

        var persist = stage.Model.PersistSessionStateAsync();
        release.SetResult();
        Assert.True(await persist);
        await Bounded(save);

        var dialogs = new ReviewDialogs();
        var restored = new MainWindowViewModel(new DocumentFileService(), dialogs, new AppSettings());
        await Bounded(restored.InitializeAsync([]));
        await Bounded(restored.ProcessExternalFileChangeAsync(stage.Inner));

        Assert.Equal(0, dialogs.ConfirmCount);
    });

    [Fact]
    public void ExitIsNotHeldByAWriteThatDoesNotEnd() => RunReview(async stage =>
    {
        await Bounded(stage.Model.InitializeAsync([]));
        var document = await OpenReviewAsync(stage, stage.Inner);
        document.Text = "mine";
        var release = stage.Files.HoldWrites();
        var save = stage.Model.SaveCommand.ExecuteAsync(null);
        stage.Model.SaveSettleLimit = TimeSpan.FromMilliseconds(100);

        Assert.True(await stage.Model.PersistSessionStateAsync().WaitAsync(TimeSpan.FromSeconds(2)));

        release.SetResult();
        await Bounded(save);
    });

    [Fact]
    public void AnEmptyUntitledDocumentBeingWrittenIsNotKeptAsUnsaved() => RunReview(async stage =>
    {
        var empty = stage.Model.SelectedDocument!;
        stage.Dialogs.SavePath = Path.Combine(stage.Outside, "empty.txt");
        var release = stage.Files.HoldWrites();
        var save = stage.Model.SaveCommand.ExecuteAsync(null);
        await Settle();
        stage.Model.NewDocumentCommand.Execute(null);
        stage.Model.SelectedDocument!.Text = "other";

        var kept = stage.Model.CaptureSession().Tabs;

        Assert.False(kept.Single(tab => tab.UntitledName == empty.UntitledName).IsModified);
        release.SetResult();
        await Bounded(save);
    });

    [Fact]
    public void RepeatedSavesOfAnUntitledDocumentPickTheDestinationOnce() => RunReview(async stage =>
    {
        var blocker = await OpenReviewAsync(stage, Path.Combine(stage.Outside, "spare.txt"));
        stage.Model.NewDocumentCommand.Execute(null);
        var document = stage.Model.SelectedDocument!;
        document.Text = "mine";
        blocker.Text = "blocking";
        var target = Path.Combine(stage.Outside, "once.txt");
        var picks = 0;
        stage.Dialogs.Pick = () =>
        {
            picks++;
            return Task.FromResult<string?>(target);
        };
        stage.Model.SelectedTab = blocker;
        var release = stage.Files.HoldWrites();
        var blocking = stage.Model.SaveCommand.ExecuteAsync(null);
        stage.Model.SelectedTab = document;
        var first = stage.Model.SaveCommand.ExecuteAsync(null);
        await Settle();
        var second = stage.Model.SaveCommand.ExecuteAsync(null);
        File.WriteAllText(target, "theirs");

        release.SetResult();
        await Bounded(Task.WhenAll(blocking, first, second));

        Assert.Equal(1, picks);
        Assert.Equal("theirs", File.ReadAllText(target));
    });

    [Fact]
    public void ASaveAsThroughALinkKeepsUndoneTextInTheSession() => RunReview(async stage =>
    {
        var link = Path.Combine(stage.Work, "link");
        TestLinks.CreateDirectoryLink(link, stage.Outside);
        var document = await OpenReviewAsync(stage, Path.Combine(stage.Outside, "spare.txt"));
        document.EditorDocument.Insert(0, "half ");
        stage.Dialogs.SavePath = Path.Combine(link, "spare.txt");
        var release = stage.Files.HoldWrites();
        var save = stage.Model.SaveAsCommand.ExecuteAsync(null);
        await Settle();
        document.EditorDocument.UndoStack.Undo();

        var kept = stage.Model.CaptureSession().Tabs.Single(tab => tab.FilePath == document.FilePath);

        Assert.Equal("spare", kept.Text);
        release.SetResult();
        await Bounded(save);
    });

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 2)]
    public void ARepeatedSaveWritesAgainOnlyForNewerText(bool edited, int writes) => fixture.Run(() =>
    {
        using var storage = new TemporaryStorage();
        var path = Path.Combine(storage.Path, "counted.txt");
        File.WriteAllText(path, "old");
        var files = new LinkedBackupFiles(string.Empty, string.Empty);
        var model = new MainWindowViewModel(files, new ReviewDialogs(), new AppSettings());

        SingleThreadedAsync.Run(async () =>
        {
            await model.OpenPathsAsync([path]);
            var document = model.SelectedDocument!;
            document.Text = "first";
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            files.Writes = release.Task;
            var first = model.SaveCommand.ExecuteAsync(null);
            await Settle();
            if (edited)
            {
                document.Text = "second";
            }

            var second = model.SaveCommand.ExecuteAsync(null);
            release.SetResult();
            await Bounded(Task.WhenAll(first, second));

            Assert.Equal(writes, files.Count);
            Assert.Equal(document.Text, File.ReadAllText(path));
        });
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ASecondSaveAllKeepsWhatItReliesOnWhenTheFirstStops(bool appended) => RunReview(async stage =>
    {
        var failing = await OpenReviewAsync(stage, stage.Inner);
        var other = await OpenReviewAsync(stage, Path.Combine(stage.Outside, "spare.txt"));
        failing.Text = "mine";
        other.Text = "other";
        var release = stage.Files.HoldWrites();
        var first = stage.Model.SaveAllCommand.ExecuteAsync(null);
        await Settle();
        if (appended)
        {
            failing.Text = "more";
        }

        var second = stage.Model.SaveAllCommand.ExecuteAsync(null);
        File.Delete(stage.Inner);
        Directory.CreateDirectory(stage.Inner);
        release.SetResult();
        await Bounded(Task.WhenAll(first, second));

        Assert.Equal("other", File.ReadAllText(other.FilePath!));
    });

    [Fact]
    public void SavesAskedWhileASaveAsIsPickingAreFoldedTogether() => RunReview(async stage =>
    {
        var document = await OpenReviewAsync(stage, stage.Inner);
        document.Text = "mine";
        File.WriteAllText(stage.Inner, "theirs");
        var picker = new TaskCompletionSource<string?>();
        stage.Dialogs.Pick = () => picker.Task;
        var saveAs = stage.Model.SaveAsCommand.ExecuteAsync(null);
        var saves = Enumerable.Range(0, 3).Select(_ => stage.Model.SaveCommand.ExecuteAsync(null)).ToArray();
        await Settle();

        picker.SetResult(null);
        await Bounded(Task.WhenAll([saveAs, .. saves]));

        Assert.Equal(1, stage.Dialogs.ConfirmCount);
        Assert.Equal("theirs", File.ReadAllText(stage.Inner));
    });

    [Fact]
    public void ADiscardedDocumentIsNotAskedAboutOverwriting() => RunReview(async stage =>
    {
        var document = await OpenReviewAsync(stage, stage.Inner);
        document.Text = "mine";
        File.WriteAllText(stage.Inner, "theirs");
        var turn = new TaskCompletionSource();
        stage.Dialogs.ConfirmTurn = turn.Task;
        stage.Dialogs.Decision = UnsavedDocumentDecision.Discard;
        var save = stage.Model.SaveCommand.ExecuteAsync(null);
        await Settle();
        await Bounded(document.CloseTabCommand.ExecuteAsync(null));
        turn.SetResult();
        await Bounded(save);

        Assert.Equal(0, stage.Dialogs.ConfirmCount);
        Assert.False(document.ConflictsWithDisk);
        Assert.Equal("theirs", File.ReadAllText(stage.Inner));
        Assert.DoesNotContain("保存しませんでした", stage.Model.StatusMessage, StringComparison.Ordinal);
    });

    private sealed record ReviewStage(
        MainWindowViewModel Model,
        GatedFiles Files,
        FakeShellFileService Shell,
        ReviewDialogs Dialogs,
        string Work,
        string Box,
        string Inner,
        string Outside);

    private void RunReview(Func<ReviewStage, Task> body) => fixture.Run(() =>
    {
        using var storage = new TemporaryStorage();
        var work = Directory.CreateDirectory(Path.Combine(storage.Path, "work")).FullName;
        var box = Directory.CreateDirectory(Path.Combine(work, "box")).FullName;
        var outside = Directory.CreateDirectory(Path.Combine(storage.Path, "outside")).FullName;
        var inner = Path.Combine(box, "inner.txt");
        File.WriteAllText(inner, "inner");
        File.WriteAllText(Path.Combine(outside, "inner.txt"), "inner");
        File.WriteAllText(Path.Combine(outside, "spare.txt"), "spare");
        var shell = new FakeShellFileService(Path.Combine(storage.Path, "trash"));
        var files = new GatedFiles();
        var dialogs = new ReviewDialogs();
        var model = new MainWindowViewModel(files, dialogs, new AppSettings(), shellFiles: shell);

        SingleThreadedAsync.Run(() => body(new ReviewStage(model, files, shell, dialogs, work, box, inner, outside)));
    });

    private static async Task<DocumentViewModel> OpenReviewAsync(ReviewStage stage, string path)
    {
        await stage.Model.OpenPathsAsync([path]);
        return stage.Model.Documents.Single(document => document.FilePath == path);
    }

    private sealed class ReviewDialogs : IEditorDialogService
    {
        public string? SavePath { get; set; }
        public Func<Task<string?>>? Pick { get; set; }
        public bool ErrorFails { get; set; }
        public bool Overwrite { get; set; }
        public Queue<bool> Answers { get; } = new();
        public Task ConfirmTurn { get; set; } = Task.CompletedTask;
        public int ConfirmCount { get; private set; }
        public int UnsavedAsked { get; private set; }
        public UnsavedDocumentDecision Decision { get; set; } = UnsavedDocumentDecision.Cancel;
        public Task<IReadOnlyList<string>> PickOpenPathsAsync() => Task.FromResult<IReadOnlyList<string>>([]);
        public Task<string?> PickSavePathAsync(string suggestedFileName) => Pick?.Invoke() ?? Task.FromResult(SavePath);

        public Task<UnsavedDocumentDecision> ConfirmUnsavedAsync(string documentName)
        {
            UnsavedAsked++;
            return Task.FromResult(Decision);
        }

        public Task ShowErrorAsync(string title, string message)
            => ErrorFails ? Task.FromException(new InvalidOperationException(message)) : Task.CompletedTask;

        public Task<int?> PickLineNumberAsync(int currentLine, int maximumLine) => Task.FromResult<int?>(null);
        public Task<GrepQuery?> PickGrepQueryAsync(GrepQuery initial) => Task.FromResult<GrepQuery?>(null);
        public Task<string?> PromptTextAsync(string title, string message, string initialText)
            => Task.FromResult<string?>("renamed");

        public async Task<bool> ConfirmAsync(string title, string message)
        {
            await ConfirmTurn;
            ConfirmCount++;
            return Answers.TryDequeue(out var answer) ? answer : Overwrite;
        }

        public async Task<bool?> ConfirmAsync(string title, string message, Func<bool> stillNeeded)
        {
            await ConfirmTurn;
            return stillNeeded() ? await ConfirmAsync(title, message) : null;
        }

        public Task CheckForUpdatesAsync(bool manually) => Task.CompletedTask;
    }
}
