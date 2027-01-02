using Fumilume.Models;
using Fumilume.Services;
using Fumilume.ViewModels;

namespace Fumilume.Tests;

[Collection(HeadlessAppCollection.Name)]
public sealed partial class NonBlockingFileOperationTests(HeadlessAppFixture fixture)
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);

    [Theory]
    [InlineData("rename", FakeShellFileService.RenameOperation)]
    [InlineData("delete", FakeShellFileService.TrashOperation)]
    [InlineData("copy", FakeShellFileService.SetClipboardOperation)]
    [InlineData("paste", FakeShellFileService.TransferOperation)]
    [InlineData("create", FakeShellFileService.CreateFileOperation)]
    [InlineData("reveal", FakeShellFileService.RevealOperation)]
    [InlineData("terminal", FakeShellFileService.OpenTerminalOperation)]
    public void AnUnresponsiveDiskDoesNotHoldTheCallerAndActsOnceOnTheStartingTarget(string operation, string shellCall)
        => fixture.Run(() =>
        {
            using var storage = new TemporaryStorage();
            var work = Directory.CreateDirectory(Path.Combine(storage.Path, "work")).FullName;
            var destination = Directory.CreateDirectory(Path.Combine(storage.Path, "destination")).FullName;
            var target = Path.Combine(work, "target.txt");
            var other = Path.Combine(work, "other.txt");
            File.WriteAllText(target, "target");
            File.WriteAllText(other, "other");
            var shell = new FakeShellFileService(Path.Combine(storage.Path, "trash"));
            var files = new GatedFiles();
            var dialogs = new ReplyingDialogs("renamed.txt");
            var vm = new MainWindowViewModel(files, dialogs, new AppSettings(), shellFiles: shell);

            SingleThreadedAsync.Run(async () =>
            {
                await vm.OpenPathsAsync([target, other]);
                var tab = vm.Documents.Single(document => document.FilePath == target);
                if (operation == "paste")
                {
                    await shell.SetFileClipboardAsync([target], isCut: false);
                    shell.Calls.Clear();
                }

                Func<Task> run = operation switch
                {
                    "rename" => () => vm.RenameTabFileAsync(tab),
                    "delete" => () => vm.DeleteTabFileAsync(tab),
                    "copy" => () => vm.CopyTabFileAsync(tab),
                    "paste" => () => vm.PasteIntoFolderAsync(destination),
                    "create" => () => vm.CreateItemAsync(work, isFolder: false),
                    "reveal" => () => vm.RevealTabFileAsync(tab),
                    _ => () => vm.OpenTerminalForTabAsync(tab),
                };
                var release = files.Close();
                var first = run();
                Assert.Equal(operation == "copy", first.IsCompleted);
                var second = operation is "rename" or "delete" or "paste" or "create" ? run() : Task.CompletedTask;
                vm.SelectedTab = vm.Documents.Single(document => document.FilePath == other);
                release.SetResult();
                await first;
                await second;

                var call = Assert.Single(shell.CallsOf(shellCall));
                Assert.Contains(operation switch { "create" or "terminal" => work, _ => target }, call);
                Assert.True(File.Exists(other));
                Assert.Empty(dialogs.Errors);
            });
        });

    [Fact]
    public void AMissingFileIsReportedWhenTheOperationRuns() => fixture.Run(() =>
    {
        using var storage = new TemporaryStorage();
        var path = Path.Combine(storage.Path, "gone.txt");
        File.WriteAllText(path, "gone");
        var shell = new FakeShellFileService(Path.Combine(storage.Path, "trash"));
        var dialogs = new ReplyingDialogs("renamed.txt");
        var vm = new MainWindowViewModel(new DocumentFileService(), dialogs, new AppSettings(), shellFiles: shell);

        SingleThreadedAsync.Run(async () =>
        {
            await vm.OpenPathsAsync([path]);
            var tab = vm.Documents.Single(document => document.FilePath == path);
            File.Delete(path);

            Assert.True(vm.CanOperateOnTabFile(tab));
            await vm.DeleteTabFileAsync(tab);

            Assert.Empty(shell.Calls);
            Assert.Single(dialogs.Errors);
        });
    });

    [Fact]
    public void APasteRightAfterACopyTakesTheNewContent() => RunWithFolders(async scene =>
    {
        await scene.Shell.SetFileClipboardAsync([scene.Other], isCut: false);
        var release = scene.Files.Close(scene.Work);
        var copy = scene.Model.CopyTabFileAsync(scene.Tab);
        var paste = scene.Model.PasteIntoFolderAsync(scene.Destination);
        release.SetResult();
        await copy;
        await paste;

        Assert.StartsWith(scene.Target + "=>", Assert.Single(scene.Shell.CallsOf(FakeShellFileService.TransferOperation)));
    });

    [Fact]
    public void ACutMadeWhileAPasteWaitsStaysInTheClipboard() => RunWithFolders(async scene =>
    {
        await scene.Shell.SetFileClipboardAsync([scene.Target], isCut: true);
        var release = scene.Files.Close(scene.Destination);
        var paste = scene.Model.PasteIntoFolderAsync(scene.Destination);
        var cut = scene.Model.SetClipboardAsync(scene.Other, isCut: true);
        release.SetResult();
        await paste;
        await cut;

        Assert.StartsWith(scene.Target + "=>", Assert.Single(scene.Shell.CallsOf(FakeShellFileService.TransferOperation)));
        Assert.Equal([scene.Other], scene.Shell.Clipboard!.Paths);
    });

    [Theory]
    [InlineData("same", 1)]
    [InlineData("content", 2)]
    [InlineData("move", 2)]
    [InlineData("folder", 2)]
    public void OnlyAnIdenticalPasteIsDroppedAndItIsReported(string difference, int expected) => RunWithFolders(async scene =>
    {
        var second = difference == "folder"
            ? Directory.CreateDirectory(Path.Combine(scene.Destination, "inner")).FullName
            : scene.Destination;
        await scene.Shell.SetFileClipboardAsync([scene.Target], isCut: false);
        var release = scene.Files.Close(scene.Destination);
        var first = scene.Model.PasteIntoFolderAsync(scene.Destination);
        if (difference is "content" or "move")
        {
            await scene.Shell.SetFileClipboardAsync(
                [difference == "content" ? scene.Other : scene.Target], isCut: difference == "move");
        }

        var other = scene.Model.PasteIntoFolderAsync(second);
        var reported = scene.Model.StatusMessage;
        release.SetResult();
        await first;
        await other;

        var transfers = scene.Shell.CallsOf(FakeShellFileService.TransferOperation).ToArray();
        Assert.Equal(expected, transfers.Length);
        Assert.Equal(expected == 1, reported.Contains("実行中", StringComparison.Ordinal));
        if (difference == "move")
        {
            Assert.Single(scene.Dialogs.Errors);
            Assert.Contains("move=False", transfers[0]);
            Assert.Contains("move=True", transfers[1]);
            Assert.True(File.Exists(scene.Target));
        }
        else
        {
            Assert.Empty(scene.Dialogs.Errors);
        }
    });

    [Theory]
    [InlineData("rename", "source", false)]
    [InlineData("rename", "source", true)]
    [InlineData("delete", "source", false)]
    [InlineData("rename", "destination", false)]
    [InlineData("delete", "destination", false)]
    public void AShellOperationWaitsForAnEarlierOneOnTheSameItems(string operation, string touched, bool cut)
        => RunWithFolders(async scene =>
        {
            await scene.Shell.SetFileClipboardAsync([scene.Target], cut);
            scene.Shell.Calls.Clear();
            var release = scene.Files.Close(touched == "source" ? scene.Destination : scene.Work);
            var paste = scene.Model.PasteIntoFolderAsync(scene.Destination);
            var item = touched == "source" ? scene.Target : scene.Destination;
            var later = operation == "rename"
                ? scene.Model.RenamePathAsync(item)
                : scene.Model.DeletePathAsync(item);
            await Task.Delay(100, TestContext.Current.CancellationToken);
            Assert.Empty(scene.Shell.Calls);
            Assert.False(later.IsCompleted);

            release.SetResult();
            await paste;
            await later;
            var stopped = cut && touched == "source" || touched == "destination";

            Assert.Equal(
                stopped ? [FakeShellFileService.TransferOperation] :
                [
                    FakeShellFileService.TransferOperation,
                    operation == "rename"
                        ? FakeShellFileService.RenameOperation
                        : FakeShellFileService.TrashOperation,
                ],
                scene.Shell.Calls.Select(call => call.Operation));
            Assert.Equal(stopped ? 1 : 0, scene.Dialogs.Errors.Count);
        });

    [Theory]
    [InlineData("cancel")]
    [InlineData("fail")]
    [InlineData("throw")]
    public void TheNextShellOperationRunsAfterAnEarlierOneEndsWithoutSuccess(string ending)
        => RunWithFolders(async scene =>
        {
            await scene.Shell.SetFileClipboardAsync([scene.Target], isCut: false);
            if (ending == "fail")
            {
                scene.Shell.Inject(FakeShellFileService.TransferOperation, ShellOperationOutcome.Failed);
            }

            var release = scene.Files.Close(scene.Destination);
            var first = ending == "cancel"
                ? scene.Model.CreateItemAsync(scene.Destination, isFolder: false)
                : scene.Model.PasteIntoFolderAsync(scene.Destination);
            var later = scene.Model.DeletePathAsync(ending == "cancel" ? scene.Destination : scene.Target);
            if (ending == "throw")
            {
                release.SetException(new IOException("応答がありません。"));
                await Assert.ThrowsAsync<IOException>(() => first);
                scene.Files.Close(scene.Work).SetResult();
            }
            else
            {
                release.SetResult();
                await first;
            }

            await later.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

            Assert.Single(scene.Shell.CallsOf(FakeShellFileService.TrashOperation));
            Assert.Empty(scene.Shell.CallsOf(FakeShellFileService.CreateFileOperation));
        }, "..");

    [Theory]
    [InlineData(false, true, 1, 1)]
    [InlineData(false, false, 1, 0)]
    [InlineData(true, true, 1, 1)]
    [InlineData(true, false, 0, 1)]
    public void NewItemsAreDroppedOnlyWhenTheSameKindIsRepeated(
        bool firstIsFolder, bool mixed, int files, int folders) => RunWithFolders(async scene =>
    {
        var release = scene.Files.Close(scene.Work);
        var first = scene.Model.CreateItemAsync(scene.Work, firstIsFolder);
        var second = scene.Model.CreateItemAsync(scene.Work, mixed ? !firstIsFolder : firstIsFolder);
        var reported = scene.Model.StatusMessage;
        release.SetResult();
        await first;
        await second;

        Assert.Equal(files, scene.Shell.CallsOf(FakeShellFileService.CreateFileOperation).Count());
        Assert.Equal(folders, scene.Shell.CallsOf(FakeShellFileService.CreateFolderOperation).Count());
        Assert.Equal(!mixed, reported.Contains("実行中", StringComparison.Ordinal));
    }, "item.txt");

    [Fact]
    public void ASecondNewItemIsRefusedUntilTheFirstHasBeenCreated() => fixture.Run(() =>
    {
        using var storage = new TemporaryStorage();
        var dialogs = new ReplyingDialogs("x") { Replies = new Queue<string>(["one.txt", "two.txt"]) };
        var shell = new FakeShellFileService(Path.Combine(storage.Path, "trash"));
        var vm = new MainWindowViewModel(new DocumentFileService(), dialogs, new AppSettings(), shellFiles: shell);

        SingleThreadedAsync.Run(async () =>
        {
            var release = new TaskCompletionSource<ShellOperationResult>();
            var busy = vm.RunShellOperationAsync([], () => release.Task, detachPdfs: false);
            var first = vm.CreateItemAsync(storage.Path, isFolder: false);
            for (var attempt = 0; attempt < 500 && dialogs.Replies.Count == 2; attempt++)
            {
                await Task.Delay(10, TestContext.Current.CancellationToken);
            }

            await Task.Delay(100, TestContext.Current.CancellationToken);
            Assert.False(first.IsCompleted);
            await vm.CreateItemAsync(storage.Path, isFolder: false);
            Assert.Contains("実行中", vm.StatusMessage, StringComparison.Ordinal);
            release.SetResult(ShellOperationResult.Success());
            await busy;
            await first;
            await vm.CreateItemAsync(storage.Path, isFolder: false);

            Assert.True(File.Exists(Path.Combine(storage.Path, "one.txt")));
            Assert.True(File.Exists(Path.Combine(storage.Path, "two.txt")));
        });
    });

    [Fact]
    public void ShellExistenceChecksDoNotRunOnTheUiThread() => fixture.Run(() =>
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows のシェル実装を確かめる。");
        var threads = new System.Collections.Concurrent.ConcurrentBag<int>();
        var service = new WindowsShellFileService(null, suppressShellUi: true)
        {
            PathExists = _ =>
            {
                threads.Add(Environment.CurrentManagedThreadId);
                return false;
            },
            FolderExists = path =>
            {
                threads.Add(Environment.CurrentManagedThreadId);
                return true;
            },
        };
        var parent = Path.Combine(Path.GetTempPath(), "fumilume-none");
        var ui = Environment.CurrentManagedThreadId;

        SingleThreadedAsync.Run(async () =>
        {
            await service.RenameAsync(Path.Combine(parent, "a.txt"), "b.txt");
            await service.TransferAsync([parent], Path.Combine(parent, "inner"), move: false, renameOnCollision: false);
        });

        Assert.Equal(3, threads.Count);
        Assert.DoesNotContain(ui, threads);
    });

    [Theory]
    [InlineData("open")]
    [InlineData("forward")]
    public void ALaterRequestFinishesFirstAndKeepsItsSelection(string route) => RunWithFolders(async scene =>
    {
        var slow = Path.Combine(scene.Destination, "slow.txt");
        var local = Path.Combine(scene.Work, "local.txt");
        File.WriteAllText(slow, "slow");
        File.WriteAllText(local, "local");
        Task Open(string path) => route == "open"
            ? scene.Model.OpenPathsAsync([path])
            : scene.Model.OpenForwardedPathsAsync([path]);
        var release = scene.Files.Close(scene.Destination);
        var waiting = Open(slow);
        await Open(local);
        scene.Tab.Text = "edited";
        scene.Model.SelectedTab = scene.Tab;
        await scene.Model.SaveCommand.ExecuteAsync(null);
        Assert.False(waiting.IsCompleted);
        release.SetResult();
        await waiting;

        Assert.Same(scene.Tab, scene.Model.SelectedTab);
        Assert.Equal("edited", File.ReadAllText(scene.Target));
        Assert.Contains(scene.Model.Documents, document => document.FilePath == slow);
        Assert.Contains(scene.Model.Documents, document => document.FilePath == local);
    });

    [Fact]
    public void MissingNamesAmongForwardedFilesAreReportedTogether() => fixture.Run(() =>
    {
        using var storage = new TemporaryStorage();
        var present = Path.Combine(storage.Path, "present.txt");
        File.WriteAllText(present, "present");
        var dialogs = new ReplyingDialogs("x");
        var vm = new MainWindowViewModel(new DocumentFileService(), dialogs, new AppSettings());

        SingleThreadedAsync.Run(async () =>
        {
            await vm.OpenForwardedPathsAsync(
                [Path.Combine(storage.Path, "absent.txt"), present, Path.Combine(storage.Path, "lost.txt")]);

            var message = Assert.Single(dialogs.Errors);
            Assert.Contains("absent.txt", message, StringComparison.Ordinal);
            Assert.Contains("lost.txt", message, StringComparison.Ordinal);
            Assert.DoesNotContain("present.txt", message, StringComparison.Ordinal);
            Assert.Equal(present, Assert.Single(vm.Documents).FilePath);
        });
    });

    [Fact]
    public void ASaveOfAnotherTabIsAcceptedWhileOneIsBeingWritten() => RunWithFolders(async scene =>
    {
        var other = scene.Model.Documents.Single(document => document.FilePath == scene.Other);
        scene.Tab.Text = "first edit";
        other.Text = "second edit";
        scene.Model.SelectedTab = scene.Tab;
        var release = scene.Files.HoldWrites();
        var first = scene.Model.SaveCommand.ExecuteAsync(null);
        scene.Model.SelectedTab = other;
        Assert.True(scene.Model.SaveCommand.CanExecute(null));
        var second = scene.Model.SaveCommand.ExecuteAsync(null);
        scene.Model.NewDocumentCommand.Execute(null);
        var chosen = scene.Model.SelectedTab;
        release.SetResult();
        await first;
        await second;

        Assert.Equal("first edit", File.ReadAllText(scene.Target));
        Assert.Equal("second edit", File.ReadAllText(scene.Other));
        Assert.Same(chosen, scene.Model.SelectedTab);
    });

    [Theory]
    [InlineData("document")]
    [InlineData("pdf")]
    [InlineData("all")]
    public void ATabClosedWhileTheSessionIsRestoredIsNotShownAgain(string closing) => fixture.Run(() =>
    {
        using var storage = new TemporaryStorage();
        var work = Directory.CreateDirectory(Path.Combine(storage.Path, "work")).FullName;
        var slow = Directory.CreateDirectory(Path.Combine(storage.Path, "slow")).FullName;
        var first = Path.Combine(work, closing == "pdf" ? "first.pdf" : "first.txt");
        var second = Path.Combine(slow, "second.txt");
        if (closing == "pdf")
        {
            File.WriteAllBytes(first, PdfTextSelectionE2ETests.CreateFixturePdf());
        }
        else
        {
            File.WriteAllText(first, "first");
        }

        if (closing != "all")
        {
            File.WriteAllText(second, "second");
        }

        SessionStateService.Save(new SessionState
        {
            SelectedTabIndex = 0,
            Tabs =
            [
                new SessionTabState
                {
                    Kind = closing == "pdf" ? SessionTabKinds.Pdf : SessionTabKinds.Document,
                    FilePath = first,
                },
                new SessionTabState { Kind = SessionTabKinds.Document, FilePath = second },
            ],
        });
        var files = new GatedFiles();
        var vm = new MainWindowViewModel(files, new ReplyingDialogs("x"), new AppSettings { RestoreSession = true });

        SingleThreadedAsync.Run(async () =>
        {
            var release = files.Close(slow);
            var restore = vm.InitializeAsync([]);
            WorkspaceTabViewModel? Restored() => vm.Tabs.FirstOrDefault(tab
                => (tab as DocumentViewModel)?.FilePath == first || (tab as PdfDocumentViewModel)?.FilePath == first);
            for (var attempt = 0; attempt < 500 && Restored() is null; attempt++)
            {
                await Task.Delay(10, TestContext.Current.CancellationToken);
            }

            var closed = Restored()!;
            await closed.CloseTabCommand.ExecuteAsync(null);
            release.SetResult();
            await restore;

            Assert.DoesNotContain(closed, vm.Tabs);
            Assert.Contains(vm.SelectedTab!, vm.Tabs);
        });
    });

    [Theory]
    [InlineData("save")]
    [InlineData("saveas")]
    [InlineData("reload")]
    [InlineData("external")]
    [InlineData("renamed")]
    public void AShortNameAliasIsNotOverwrittenWithoutAsking(string route) => fixture.Run(() =>
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "短い名前は Windows だけにある。");
        using var storage = new TemporaryStorage();
        var literal = Path.Combine(storage.Path, "report~1.txt");
        var opened = route == "renamed" ? Path.Combine(storage.Path, "plain.txt") : literal;
        File.WriteAllText(opened, "mine");
        var dialogs = new ReplyingDialogs("report~1.txt") { Confirms = false, SavePath = literal };
        var shell = new FakeShellFileService(Path.Combine(storage.Path, "trash"));
        var vm = new MainWindowViewModel(new DocumentFileService(), dialogs, new AppSettings(), shellFiles: shell);

        SingleThreadedAsync.Run(async () =>
        {
            await vm.OpenPathsAsync([opened]);
            var tab = vm.SelectedDocument!;
            if (route == "renamed")
            {
                await vm.RenameTabFileAsync(tab);
                Assert.Equal(literal, tab.FilePath);
            }

            tab.Text = "edited";
            File.Delete(literal);
            var other = Path.Combine(storage.Path, "report of another matter.txt");
            File.WriteAllText(other, "theirs");
            Assert.SkipUnless(File.Exists(literal), "このボリュームは短い名前を作らない。");

            switch (route)
            {
                case "saveas":
                    await vm.SaveAsCommand.ExecuteAsync(null);
                    Assert.Equal(other, tab.FilePath);
                    return;
                case "reload":
                    await vm.ReloadCommand.ExecuteAsync(null);
                    Assert.Equal("edited", tab.Text);
                    break;
                case "external":
                    await vm.ProcessExternalFileChangeAsync(literal);
                    Assert.Equal("edited", tab.Text);
                    break;
                default:
                    await vm.SaveCommand.ExecuteAsync(null);
                    break;
            }

            Assert.Equal("theirs", File.ReadAllText(other));
            Assert.Equal(1, dialogs.ConfirmCount);
        });
    });

    [Theory]
    [InlineData("delete", "moved")]
    [InlineData("rename", "moved")]
    [InlineData("delete", "closed")]
    [InlineData("rename", "closed")]
    public void AnOperationWaitingForTheDiskKeepsToItsOwnItem(string operation, string meanwhile)
        => RunWithFolders(async scene =>
    {
        var release = new TaskCompletionSource();
        Task earlier;
        if (meanwhile == "moved")
        {
            earlier = scene.Model.RunShellOperationAsync(
                [scene.Target],
                async () =>
                {
                    await release.Task;
                    var moved = await scene.Shell.RenameAsync(scene.Target, "moved.txt");
                    File.WriteAllText(scene.Target, "newcomer");
                    scene.Shell.Calls.Clear();
                    return moved;
                },
                detachPdfs: false);
        }
        else
        {
            await scene.Shell.SetFileClipboardAsync([scene.Other], isCut: false);
            release = scene.Files.Close(scene.Work);
            earlier = scene.Model.PasteIntoFolderAsync(scene.Destination);
        }

        var pending = operation == "delete"
            ? scene.Model.DeleteTabFileAsync(scene.Tab)
            : scene.Model.RenameTabFileAsync(scene.Tab);
        if (meanwhile == "closed")
        {
            await scene.Tab.CloseTabCommand.ExecuteAsync(null);
        }

        release.SetResult();
        await earlier;
        await pending;

        var calls = scene.Shell.CallsOf(operation == "delete"
            ? FakeShellFileService.TrashOperation
            : FakeShellFileService.RenameOperation);
        if (meanwhile == "moved")
        {
            Assert.Empty(calls);
            Assert.Contains("先の操作で場所か中身が変わったため中止しました", Assert.Single(scene.Dialogs.Errors), StringComparison.Ordinal);
            Assert.Equal("newcomer", File.ReadAllText(scene.Target));
        }
        else
        {
            Assert.Contains("target.txt", Assert.Single(calls), StringComparison.Ordinal);
        }

        Assert.Equal("other", File.ReadAllText(scene.Other));
    });

    [Fact]
    public void ALocalFileOpensWhileAShareDoesNotAnswerAndKeepsTheSelection() => RunWithFolders(async scene =>
    {
        var slow = Path.Combine(scene.Destination, "slow.txt");
        var local = Path.Combine(scene.Work, "local.txt");
        File.WriteAllText(slow, "slow");
        File.WriteAllText(local, "local");
        var release = scene.Files.Close(scene.Destination);
        var waiting = scene.Model.OpenPathsAsync([slow]);
        await scene.Model.OpenPathsAsync([local]);
        scene.Tab.Text = "edited";
        await scene.Model.SaveAllCommand.ExecuteAsync(null);
        var selected = scene.Model.SelectedTab;
        Assert.False(waiting.IsCompleted);
        release.SetResult();
        await waiting;

        Assert.Same(selected, scene.Model.SelectedTab);
        Assert.Contains(scene.Model.Documents, document => document.FilePath == slow);
    });

    [Fact]
    public void AGrepMatchMovesTheCaretOnlyInItsOwnDocument() => RunWithFolders(async scene =>
    {
        var found = Path.Combine(scene.Destination, "found.txt");
        File.WriteAllText(found, "zero\none\n");
        var other = scene.Model.Documents.Single(document => document.FilePath == scene.Other);
        var release = scene.Files.Close(scene.Destination);
        var method = typeof(MainWindowViewModel).GetMethod(
            "OpenGrepMatchAsync", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        var pending = (Task)method.Invoke(scene.Model, [new GrepMatch(found, 2, 1, "one")])!;
        scene.Model.SelectedTab = other;
        release.SetResult();
        await pending;

        Assert.Equal(0, other.SelectionLength);
        Assert.Equal(3, scene.Model.Documents.Single(document => document.FilePath == found).SelectionLength);
    });

    [Fact]
    public void RepeatedReopeningTakesSeparateEntriesAndAFailureKeepsTheEntry() => RunWithFolders(async scene =>
    {
        var other = scene.Model.Documents.Single(document => document.FilePath == scene.Other);
        await scene.Tab.CloseTabCommand.ExecuteAsync(null);
        await other.CloseTabCommand.ExecuteAsync(null);
        var release = scene.Files.Close();
        var first = scene.Model.ReopenClosedTabAsync();
        var second = scene.Model.ReopenClosedTabAsync();
        release.SetResult();
        await first;
        await second;

        Assert.Contains(scene.Model.Documents, document => document.FilePath == scene.Target);
        Assert.Contains(scene.Model.Documents, document => document.FilePath == scene.Other);
        Assert.Empty(scene.Model.RecentClosedTabPaths);

        await scene.Model.Documents.Single(document => document.FilePath == scene.Target)
            .CloseTabCommand.ExecuteAsync(null);
        File.WriteAllBytes(scene.Target, [0xFF, 0xFE, 0x00]);
        using (new FileStream(scene.Target, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            await scene.Model.ReopenClosedTabAsync();
        }

        Assert.Equal([scene.Target], scene.Model.RecentClosedTabPaths);
    });

    [Fact]
    public void AMissingPassedFileIsReportedOnceByName() => fixture.Run(() =>
    {
        using var storage = new TemporaryStorage();
        var dialogs = new ReplyingDialogs("x");
        var vm = new MainWindowViewModel(new DocumentFileService(), dialogs, new AppSettings());

        SingleThreadedAsync.Run(async () =>
        {
            await vm.OpenForwardedPathsAsync([Path.Combine(storage.Path, "absent.txt"), "--unknown-switch"]);

            var message = Assert.Single(dialogs.Errors);
            Assert.Contains("absent.txt", message, StringComparison.Ordinal);
            Assert.DoesNotContain("unknown-switch", message, StringComparison.Ordinal);
        });
    });

    [Theory]
    [InlineData("open")]
    [InlineData("saveas")]
    [InlineData("rename")]
    [InlineData("tree")]
    [InlineData("pinned")]
    [InlineData("restore")]
    [InlineData("delete")]
    [InlineData("move")]
    [InlineData("caserename")]
    [InlineData("pdfopen")]
    [InlineData("pdfdelete")]
    [InlineData("queued")]
    public void ItemsThatDifferOnlyInCaseAreNeverMixedUp(string operation) => fixture.Run(() =>
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "大文字小文字を区別するフォルダーは fsutil で作る。");
        using var storage = new TemporaryStorage();
        var root = Directory.CreateDirectory(Path.Combine(storage.Path, "cased")).FullName;
        using (var fsutil = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
            "cmd.exe", ["/c", "fsutil", "file", "setCaseSensitiveInfo", root, "enable"]) { CreateNoWindow = true })!)
        {
            fsutil.WaitForExit();
        }

        var lower = Path.Combine(root, "a.txt");
        var upper = Path.Combine(root, "A.txt");
        var own = Path.Combine(storage.Path, "own.txt");
        File.WriteAllText(lower, "lower");
        File.WriteAllText(upper, "upper");
        File.WriteAllText(own, "own");
        Assert.SkipUnless(File.ReadAllText(lower) == "lower", "区別を有効にできない。");
        var lowerPdf = Path.Combine(root, "p.pdf");
        var upperPdf = Path.Combine(root, "P.pdf");
        File.WriteAllBytes(lowerPdf, PdfTextSelectionE2ETests.CreateFixturePdf());
        File.WriteAllBytes(upperPdf, PdfTextSelectionE2ETests.CreateFixturePdf());
        var dialogs = new ReplyingDialogs(operation == "queued" ? "A.txt.renamed" : "A.txt") { SavePath = upper };
        var shell = new FakeShellFileService(Path.Combine(storage.Path, "trash"));
        var vm = new MainWindowViewModel(
            new DocumentFileService(), dialogs, new AppSettings { RestoreSession = true }, shellFiles: shell);
        if (operation == "restore")
        {
            SessionStateService.Save(new SessionState
            {
                Tabs =
                [
                    new SessionTabState { Kind = SessionTabKinds.Document, FilePath = lower },
                    new SessionTabState { Kind = SessionTabKinds.Document, FilePath = upper },
                ],
            });
        }

        SingleThreadedAsync.Run(async () =>
        {
            if (operation == "restore")
            {
                await vm.InitializeAsync([]);

                Assert.Contains(upper, Assert.Single(dialogs.Errors), StringComparison.Ordinal);
                Assert.Equal(lower, Assert.Single(vm.Documents).FilePath);
                return;
            }

            await vm.OpenPathsAsync([lower, own]);
            var lowerTab = vm.Documents.Single(document => document.FilePath == lower);
            if (operation is "tree" or "pinned")
            {
                if (operation == "tree")
                {
                    await vm.OpenFolderFileAsync(upper, permanent: true);
                }
                else
                {
                    await vm.OpenFolderNodePinnedAsync(
                        new FolderTreeNode(new FolderTreeEntry(upper, "A.txt", false, false), null, _ => { }));
                }

                Assert.Single(dialogs.Errors);
                Assert.Equal(2, vm.Documents.Count());
                Assert.False(lowerTab.IsPinned);
            }
            else if (operation is "delete" or "move")
            {
                var elsewhere = Directory.CreateDirectory(Path.Combine(storage.Path, "elsewhere")).FullName;
                await vm.RunShellOperationAsync(
                    [upper],
                    () => operation == "delete"
                        ? shell.MoveToTrashAsync([upper])
                        : shell.TransferAsync([upper], elsewhere, move: true, renameOnCollision: false),
                    detachPdfs: false);

                Assert.False(File.Exists(upper));
                Assert.Equal(lower, lowerTab.FilePath);
                Assert.False(lowerTab.IsModified);
            }
            else if (operation == "queued")
            {
                var release = new TaskCompletionSource();
                shell.Latency = () => release.Task;
                var first = vm.RenamePathAsync(upper);
                var second = vm.DeletePathAsync(lower);
                release.SetResult();
                await first;
                await second;

                Assert.False(File.Exists(lower));
                Assert.Equal("upper", File.ReadAllText(Path.Combine(root, "A.txt.renamed")));
            }
            else if (operation == "caserename")
            {
                await vm.RenameTabFileAsync(lowerTab);

                Assert.Single(dialogs.Errors);
                Assert.Equal("lower", File.ReadAllText(lower));
                Assert.Equal("upper", File.ReadAllText(upper));
                Assert.Equal(lower, lowerTab.FilePath);
            }
            else if (operation is "pdfopen" or "pdfdelete")
            {
                await vm.OpenPathsAsync([lowerPdf]);
                if (operation == "pdfopen")
                {
                    await vm.OpenPathsAsync([upperPdf]);
                    Assert.Single(dialogs.Errors);
                }
                else
                {
                    await vm.RunShellOperationAsync(
                        [upperPdf], () => shell.MoveToTrashAsync([upperPdf]), detachPdfs: true);
                }

                Assert.Equal(lowerPdf, Assert.Single(vm.Tabs.OfType<PdfDocumentViewModel>()).FilePath);
            }
            else if (operation == "open")
            {
                await vm.OpenPathsAsync([upper]);

                Assert.Single(dialogs.Errors);
                Assert.Equal(2, vm.Documents.Count());
            }
            else if (operation == "saveas")
            {
                vm.SelectedTab = vm.Documents.Single(document => document.FilePath == own);
                await vm.SaveAsCommand.ExecuteAsync(null);

                Assert.Equal("upper", File.ReadAllText(upper));
                Assert.Single(dialogs.Errors);
            }
            else
            {
                await vm.RunShellOperationAsync(
                    [upper], () => shell.RenameAsync(upper, "b.txt"), detachPdfs: false);

                Assert.Contains(vm.Documents, document => document.FilePath == lower);
            }
        });
    });

    public static TheoryData<string, string> OperationsAndOthers()
    {
        var data = new TheoryData<string, string>();
        foreach (var operation in new[] { "rename", "delete", "move", "copy", "create" })
        foreach (var other in new[] { "save", "saveas", "open", "tree", "reload", "external" })
        {
            data.Add(operation, other);
        }

        return data;
    }

    private sealed record Stage(
        MainWindowViewModel Model,
        GatedFiles Files,
        FakeShellFileService Shell,
        ReplyingDialogs Dialogs,
        string Work,
        string Box,
        string Inner,
        string Closed,
        string Destination,
        string Outside);

    private void RunStage(Func<Stage, Task> body) => fixture.Run(() =>
    {
        using var storage = new TemporaryStorage();
        var work = Directory.CreateDirectory(Path.Combine(storage.Path, "work")).FullName;
        var box = Directory.CreateDirectory(Path.Combine(work, "box")).FullName;
        var destination = Directory.CreateDirectory(Path.Combine(storage.Path, "destination")).FullName;
        var outside = Directory.CreateDirectory(Path.Combine(storage.Path, "outside")).FullName;
        var inner = Path.Combine(box, "inner.txt");
        var closed = Path.Combine(box, "closed.txt");
        foreach (var path in new[] { inner, closed, Path.Combine(outside, "inner.txt"), Path.Combine(outside, "closed.txt"), Path.Combine(outside, "spare.txt") })
        {
            File.WriteAllText(path, Path.GetFileNameWithoutExtension(path));
        }

        var shell = new FakeShellFileService(Path.Combine(storage.Path, "trash"));
        var files = new GatedFiles();
        var dialogs = new ReplyingDialogs("renamed");
        var vm = new MainWindowViewModel(files, dialogs, new AppSettings(), shellFiles: shell);

        SingleThreadedAsync.Run(() => body(new Stage(vm, files, shell, dialogs, work, box, inner, closed, destination, outside)));
    });

    private static async Task<(Task Operation, TaskCompletionSource Release)> HoldShellAsync(Stage stage, string operation)
    {
        if (operation is "move" or "copy")
        {
            await stage.Shell.SetFileClipboardAsync([stage.Box], isCut: operation == "move");
        }

        var release = new TaskCompletionSource();
        var started = new TaskCompletionSource();
        stage.Shell.Latency = () =>
        {
            started.TrySetResult();
            return release.Task;
        };
        if (operation == "create")
        {
            stage.Dialogs.Replies = new Queue<string>(["made.txt"]);
        }

        var running = operation switch
        {
            "rename" => stage.Model.RenamePathAsync(stage.Box),
            "delete" => stage.Model.DeletePathAsync(stage.Box),
            "move" or "copy" => stage.Model.PasteIntoFolderAsync(stage.Destination),
            _ => stage.Model.CreateItemAsync(stage.Work, isFolder: false),
        };
        await started.Task.WaitAsync(Limit, TestContext.Current.CancellationToken);
        return (running, release);
    }

    private static async Task<DocumentViewModel> OpenDocumentAsync(Stage stage, string path)
    {
        await stage.Model.OpenPathsAsync([path]);
        return stage.Model.Documents.Single(document => document.FilePath == path);
    }

    private static async Task<Func<Task>> PrepareOtherAsync(Stage stage, string other, string path)
    {
        switch (other)
        {
            case "save":
            {
                var document = await OpenDocumentAsync(stage, path);
                document.Text = "edited";
                return () => SelectAndRunAsync(stage, document, stage.Model.SaveCommand);
            }

            case "saveas":
            {
                var document = await OpenDocumentAsync(stage, Path.Combine(stage.Outside, "spare.txt"));
                document.Text = "edited";
                return () =>
                {
                    stage.Dialogs.SavePath = path;
                    return SelectAndRunAsync(stage, document, stage.Model.SaveAsCommand);
                };
            }

            case "reload":
            {
                var document = await OpenDocumentAsync(stage, path);
                return () => SelectAndRunAsync(stage, document, stage.Model.ReloadCommand);
            }

            case "external":
            {
                await OpenDocumentAsync(stage, path);
                return () =>
                {
                    if (File.Exists(path))
                    {
                        File.WriteAllText(path, "changed");
                    }

                    return stage.Model.ProcessExternalFileChangeAsync(path);
                };
            }

            case "tree":
                return () => stage.Model.OpenFolderFileAsync(path, permanent: true);

            default:
                return () => stage.Model.OpenPathsAsync([path]);
        }
    }

    private static Task SelectAndRunAsync(Stage stage, DocumentViewModel document, CommunityToolkit.Mvvm.Input.IAsyncRelayCommand command)
    {
        stage.Model.SelectedTab = document;
        return command.ExecuteAsync(null);
    }

    [Theory]
    [MemberData(nameof(OperationsAndOthers))]
    public void AnUnrelatedPathFinishesWhileTheShellIsStillWorking(string operation, string other) => RunStage(async stage =>
    {
        var path = Path.Combine(stage.Outside, other switch
        {
            "open" or "tree" => "closed.txt",
            "saveas" => "fresh.txt",
            _ => "inner.txt",
        });
        var act = await PrepareOtherAsync(stage, other, path);
        var (running, release) = await HoldShellAsync(stage, operation);
        try
        {
            await act().WaitAsync(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);

            Assert.False(running.IsCompleted);
            if (other is "save" or "saveas")
            {
                Assert.Equal("edited", File.ReadAllText(path));
            }
        }
        finally
        {
            release.SetResult();
            await running.WaitAsync(Limit, TestContext.Current.CancellationToken);
        }
    });

    [Fact]
    public void AMissingPasteSourceIsReportedAndNothingIsTransferred() => RunStage(async stage =>
    {
        var gone = Path.Combine(stage.Outside, "gone.txt");
        await stage.Shell.SetFileClipboardAsync([Path.Combine(stage.Outside, "inner.txt"), gone], isCut: false);

        await stage.Model.PasteIntoFolderAsync(stage.Destination);

        Assert.Contains("gone.txt", Assert.Single(stage.Dialogs.Errors), StringComparison.Ordinal);
        Assert.Empty(stage.Shell.CallsOf(FakeShellFileService.TransferOperation));
    });

    [Theory]
    [InlineData("delete")]
    [InlineData("paste")]
    public void AWaitingItemSpelledInAnotherCaseStopsAfterTheRename(string then) => RunStage(async stage =>
    {
        var upper = Path.Combine(stage.Work, "BOX", "inner.txt");
        Assert.SkipUnless(File.Exists(upper), "大文字小文字を区別する場所では表記が合わない。");
        if (then == "paste")
        {
            await stage.Shell.SetFileClipboardAsync([upper], isCut: false);
        }

        var (running, release) = await HoldShellAsync(stage, "rename");
        var next = then == "delete"
            ? stage.Model.DeletePathAsync(upper)
            : stage.Model.PasteIntoFolderAsync(stage.Destination);
        release.SetResult();
        await running;
        await next.WaitAsync(Limit, TestContext.Current.CancellationToken);

        Assert.Contains("先の操作で場所か中身が変わったため中止しました", Assert.Single(stage.Dialogs.Errors), StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(stage.Work, "renamed", "inner.txt")));
        Assert.Empty(Directory.GetFileSystemEntries(stage.Destination));
    });

    [Fact]
    public void ACaretRecordMovedByARenameWinsOverAStaleOne() => fixture.Run(() =>
    {
        using var storage = new TemporaryStorage();
        var old = Path.Combine(storage.Path, "a.txt");
        var renamed = Path.Combine(storage.Path, "b.txt");
        File.WriteAllText(old, "0123456789");
        var shell = new FakeShellFileService(Path.Combine(storage.Path, "trash"));
        var settings = new AppSettings();
        settings.CaretPositions[old] = 5;
        settings.CaretPositions[renamed] = 9;
        var vm = new MainWindowViewModel(new DocumentFileService(), new ReplyingDialogs("x"), settings, shellFiles: shell);

        SingleThreadedAsync.Run(async () =>
        {
            await vm.RunShellOperationAsync([old], () => shell.RenameAsync(old, "b.txt"), detachPdfs: false);

            Assert.Equal(5, settings.CaretPositions[renamed]);
            Assert.False(settings.CaretPositions.ContainsKey(old));
        });
    });

    [Theory]
    [InlineData("rename")]
    [InlineData("delete")]
    public void ACreatedFileFollowsTheOperationAcceptedRightAfterIt(string then) => RunStage(async stage =>
    {
        var release = new TaskCompletionSource();
        var started = new TaskCompletionSource();
        stage.Shell.Latency = () =>
        {
            started.TrySetResult();
            return release.Task;
        };
        stage.Dialogs.Replies = new Queue<string>(["made.txt", "moved.txt"]);
        var made = Path.Combine(stage.Work, "made.txt");
        var create = stage.Model.CreateItemAsync(stage.Work, isFolder: false);
        await started.Task;
        var next = then == "rename" ? stage.Model.RenamePathAsync(made) : stage.Model.DeletePathAsync(made);
        release.SetResult();
        await create.WaitAsync(Limit, TestContext.Current.CancellationToken);
        await next.WaitAsync(Limit, TestContext.Current.CancellationToken);

        Assert.Empty(stage.Dialogs.Errors);
        Assert.DoesNotContain(stage.Model.Documents, document => document.FilePath == made);
        Assert.False(File.Exists(made));
        Assert.Equal(then == "rename", File.Exists(Path.Combine(stage.Work, "moved.txt")));
    });

    [Fact]
    public void ManyPasteSourcesAreCheckedTogether() => RunStage(async stage =>
    {
        var sources = Enumerable.Range(0, 200).Select(index => Path.Combine(stage.Outside, $"many{index}.txt")).ToArray();
        foreach (var source in sources)
        {
            File.WriteAllText(source, "many");
        }

        await stage.Shell.SetFileClipboardAsync(sources, isCut: false);
        var resolved = stage.Files.Resolutions;

        await stage.Model.PasteIntoFolderAsync(stage.Destination);

        Assert.Equal(200, Directory.GetFiles(stage.Destination).Length);
        Assert.InRange(stage.Files.Resolutions - resolved, 0, 3);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ARenamedTreeItemIsSelectedUnlessAnotherWasPicked(bool picksAnother) => RunStage(async stage =>
    {
        await stage.Model.OpenFolderPathAsync(stage.Work);
        var root = Assert.Single(stage.Model.FolderRoots);
        root.IsExpanded = true;
        File.WriteAllText(Path.Combine(stage.Work, "stay.txt"), "stay");
        await stage.Model.RefreshFolderCommand.ExecuteAsync(null);
        stage.Model.SelectedTreeNode = root.Children.Single(node => node.Name == "box");
        var (running, release) = await HoldShellAsync(stage, "rename");
        if (picksAnother)
        {
            stage.Model.SelectedTreeNode = root.Children.Single(node => node.Name == "stay.txt");
        }

        release.SetResult();
        await running;

        Assert.Equal(picksAnother ? "stay.txt" : "renamed", stage.Model.SelectedTreeNode?.Name);
    });

    public static TheoryData<string, string, string> Waiting()
    {
        var data = new TheoryData<string, string, string>();
        foreach (var operation in new[] { "rename", "delete", "move", "copy" })
        foreach (var other in new[] { "save", "saveas", "open", "tree", "reload", "external" })
        {
            data.Add(operation, other, "inside");
        }

        foreach (var operation in new[] { "rename", "move", "copy" })
        foreach (var other in new[] { "saveas", "open", "tree" })
        {
            data.Add(operation, other, "destination");
        }

        foreach (var other in new[] { "saveas", "open", "tree" })
        {
            data.Add("create", other, "destination");
        }

        return data;
    }

    private static string WaitingPath(Stage stage, string operation, string other, string relation)
    {
        if (operation == "create")
        {
            return Path.Combine(stage.Work, "made.txt");
        }

        var name = other switch
        {
            "open" or "tree" => "closed.txt",
            "saveas" => "fresh.txt",
            _ => "inner.txt",
        };
        if (relation == "inside")
        {
            return Path.Combine(stage.Box, name);
        }

        return operation == "rename"
            ? Path.Combine(stage.Work, "renamed", name)
            : Path.Combine(stage.Destination, "box", name);
    }

    private static Action CreatePartialOutput(string path)
    {
        var folder = Path.GetDirectoryName(path)!;
        var madeFolder = !Directory.Exists(folder);
        Directory.CreateDirectory(folder);
        File.WriteAllText(path, "partial");
        return () =>
        {
            File.Delete(path);
            if (madeFolder)
            {
                Directory.Delete(folder);
            }
        };
    }

    private static Task Settle() => Task.Delay(TimeSpan.FromMilliseconds(250), TestContext.Current.CancellationToken);

    [Theory]
    [MemberData(nameof(Waiting))]
    public void APathTheOperationTouchesWaitsForIt(string operation, string other, string relation) => RunStage(async stage =>
    {
        var path = WaitingPath(stage, operation, other, relation);
        var act = await PrepareOtherAsync(stage, other, path);
        var (running, release) = await HoldShellAsync(stage, operation);
        var partial = relation == "destination" && other is "open" or "tree";
        var created = partial ? CreatePartialOutput(path) : null;
        var waiting = act();
        await Settle();

        Assert.False(waiting.IsCompleted);
        created?.Invoke();
        release.SetResult();
        await running.WaitAsync(Limit, TestContext.Current.CancellationToken);
        await waiting.WaitAsync(Limit, TestContext.Current.CancellationToken);

        if (other == "save" && operation is "rename" or "move")
        {
            var moved = operation == "rename"
                ? Path.Combine(stage.Work, "renamed", "inner.txt")
                : Path.Combine(stage.Destination, "box", "inner.txt");
            Assert.Equal("edited", File.ReadAllText(moved));
            Assert.False(File.Exists(path));
        }
    });

    [Theory]
    [InlineData("case", false)]
    [InlineData("case", true)]
    [InlineData("junction", false)]
    [InlineData("junction", true)]
    [InlineData("share", false)]
    [InlineData("share", true)]
    [InlineData("short", false)]
    [InlineData("short", true)]
    public void AnotherSpellingOfAnAffectedFileWaits(string spelling, bool alreadyMoved) => RunStage(async stage =>
    {
        var box = Directory.CreateDirectory(Path.Combine(stage.Work, "a long folder name")).FullName;
        var file = Path.Combine(box, "inner.txt");
        File.WriteAllText(file, "inner");
        var alias = file;
        if (spelling == "case")
        {
            alias = file.ToUpperInvariant();
        }
        else if (spelling == "junction")
        {
            var link = Path.Combine(stage.Outside, "link");
            TestLinks.CreateDirectoryLink(link, box);
            alias = Path.Combine(link, "inner.txt");
        }
        else if (spelling == "share")
        {
            alias = $@"\\localhost\{file[0]}$\{file[3..]}";
        }
        else if (spelling == "short")
        {
            alias = ShortName(file);
            Assert.SkipUnless(alias.Contains('~'), "8.3 名が作られないボリューム。");
        }

        Assert.SkipUnless(File.Exists(alias), "この表記はこの環境で使えない。");
        var document = await OpenDocumentAsync(stage, spelling == "short" ? file : alias);
        document.Text = "edited";
        var renamed = Path.Combine(stage.Work, "renamed");
        var release = new TaskCompletionSource();
        var started = new TaskCompletionSource();
        var running = stage.Model.RunShellOperationAsync([box], async () =>
        {
            if (alreadyMoved)
            {
                Directory.Move(box, renamed);
            }

            started.SetResult();
            await release.Task;
            if (!alreadyMoved)
            {
                Directory.Move(box, renamed);
            }

            return ShellOperationResult.Success([new ShellTransfer(box, renamed, MovedWhole: true)]);
        }, detachPdfs: false, destinations: [renamed]);
        await started.Task;
        if (spelling == "short")
        {
            stage.Dialogs.SavePath = alias;
        }

        stage.Model.SelectedTab = document;
        var save = spelling == "short"
            ? stage.Model.SaveAsCommand.ExecuteAsync(null)
            : stage.Model.SaveCommand.ExecuteAsync(null);
        await Settle();

        Assert.False(save.IsCompleted);
        release.SetResult();
        await running;
        await save.WaitAsync(Limit, TestContext.Current.CancellationToken);
        if (spelling == "case")
        {
            Assert.Equal("edited", File.ReadAllText(Path.Combine(renamed, "inner.txt")));
            Assert.False(Directory.Exists(box));
        }
    });

    private static string ShortName(string path)
    {
        var start = new System.Diagnostics.ProcessStartInfo("cmd.exe")
        {
            Arguments = $"/c for %I in (\"{path}\") do @echo %~sI",
            RedirectStandardOutput = true,
            CreateNoWindow = true,
        };
        using var process = System.Diagnostics.Process.Start(start)!;
        var text = process.StandardOutput.ReadToEnd().Trim();
        process.WaitForExit();
        return text;
    }

    [Theory]
    [InlineData("hung")]
    [InlineData("unknown")]
    [InlineData("unrelated")]
    public void AnUnconfirmedPathWaitsUnlessTheCheckClearsIt(string check) => RunStage(async stage =>
    {
        var document = await OpenDocumentAsync(stage, Path.Combine(stage.Outside, "inner.txt"));
        document.Text = "edited";
        var (running, release) = await HoldShellAsync(stage, "rename");
        var original = ShellPathScope.EntriesOf;
        using var blocked = new ManualResetEventSlim();
        ShellPathScope.EntriesOf = (path, volumes) =>
        {
            if (check == "hung")
            {
                blocked.Wait(Limit);
            }

            return check == "unknown" ? null : original(path, volumes);
        };
        try
        {
            stage.Model.SelectedTab = document;
            var save = stage.Model.SaveCommand.ExecuteAsync(null);
            if (check == "unrelated")
            {
                await save.WaitAsync(Limit, TestContext.Current.CancellationToken);
            }
            else
            {
                await Settle();
                Assert.False(save.IsCompleted);
            }
            release.SetResult();
            await running.WaitAsync(Limit, TestContext.Current.CancellationToken);
            await save.WaitAsync(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);
            Assert.Equal("edited", File.ReadAllText(document.FilePath!));
        }
        finally
        {
            blocked.Set();
            ShellPathScope.EntriesOf = original;
        }
    });

    [Theory]
    [InlineData("rename")]
    [InlineData("delete")]
    [InlineData("move")]
    [InlineData("copy")]
    public void SavingAnAffectedDocumentToAnUnrelatedPathDoesNotWait(string operation) => RunStage(async stage =>
    {
        var document = await OpenDocumentAsync(stage, stage.Inner);
        document.Text = "edited";
        var (running, release) = await HoldShellAsync(stage, operation);
        var elsewhere = Path.Combine(stage.Outside, "fresh.txt");
        stage.Dialogs.SavePath = elsewhere;
        stage.Model.SelectedTab = document;

        await stage.Model.SaveAsCommand.ExecuteAsync(null).WaitAsync(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);

        Assert.Equal("edited", File.ReadAllText(elsewhere));
        release.SetResult();
        await running.WaitAsync(Limit, TestContext.Current.CancellationToken);
        Assert.Equal(elsewhere, document.FilePath);
    });

    [Fact]
    public void TheShellStartsOnlyAfterTheSaveInProgress() => RunStage(async stage =>
    {
        var document = await OpenDocumentAsync(stage, stage.Inner);
        document.Text = "edited";
        var writes = stage.Files.HoldWrites();
        stage.Model.SelectedTab = document;
        var save = stage.Model.SaveCommand.ExecuteAsync(null);
        var rename = stage.Model.RenamePathAsync(stage.Box);
        await Settle();

        Assert.Empty(stage.Shell.CallsOf(FakeShellFileService.RenameOperation));
        writes.SetResult();
        await save;
        await rename.WaitAsync(Limit, TestContext.Current.CancellationToken);
        Assert.Equal("edited", File.ReadAllText(Path.Combine(stage.Work, "renamed", "inner.txt")));
    });

    [Theory]
    [InlineData("cancelled")]
    [InlineData("failed")]
    [InlineData("partial")]
    [InlineData("thrown")]
    public void AnOperationThatDoesNotSucceedStillReleasesTheWaitingSave(string outcome) => RunStage(async stage =>
    {
        var document = await OpenDocumentAsync(stage, stage.Inner);
        document.Text = "edited";
        var release = new TaskCompletionSource();
        var started = new TaskCompletionSource();
        var running = stage.Model.RunShellOperationAsync([stage.Box], async () =>
        {
            started.SetResult();
            await release.Task;
            return outcome switch
            {
                "cancelled" => ShellOperationResult.Cancelled(),
                "failed" => ShellOperationResult.Failed("failed"),
                "partial" => ShellOperationResult.Failed("partial", [new ShellTransfer(stage.Closed, stage.Closed + ".moved")]),
                _ => throw new InvalidOperationException("thrown"),
            };
        }, detachPdfs: false);
        await started.Task;
        stage.Model.SelectedTab = document;
        var save = stage.Model.SaveCommand.ExecuteAsync(null);
        await Settle();

        Assert.False(save.IsCompleted);
        release.SetResult();
        await running;
        await save.WaitAsync(Limit, TestContext.Current.CancellationToken);
        Assert.Equal("edited", File.ReadAllText(stage.Inner));
    });

    [Theory]
    [InlineData("select")]
    [InlineData("open")]
    [InlineData("pdf")]
    public void TheTabChosenDuringTheOperationStaysChosen(string what) => RunStage(async stage =>
    {
        var other = await OpenDocumentAsync(stage, Path.Combine(stage.Outside, "inner.txt"));
        await stage.Model.OpenPathsAsync([Path.Combine(stage.Outside, "spare.txt")]);
        var pdfPath = Path.Combine(stage.Box, "p.pdf");
        File.WriteAllBytes(pdfPath, PdfTextSelectionE2ETests.CreateFixturePdf());
        await stage.Model.OpenPathsAsync([pdfPath]);
        var (running, release) = await HoldShellAsync(stage, "rename");
        if (what == "select")
        {
            stage.Model.SelectedTab = other;
        }
        else if (what == "open")
        {
            await stage.Model.OpenPathsAsync([Path.Combine(stage.Outside, "closed.txt")]);
        }

        var chosen = stage.Model.SelectedTab;
        release.SetResult();
        await running.WaitAsync(Limit, TestContext.Current.CancellationToken);

        if (what == "pdf")
        {
            Assert.Equal(
                Path.Combine(stage.Work, "renamed", "p.pdf"),
                Assert.IsType<PdfDocumentViewModel>(stage.Model.SelectedTab).FilePath);
        }
        else
        {
            Assert.Same(chosen, stage.Model.SelectedTab);
        }
    });

    [Theory]
    [InlineData("discard", true, false)]
    [InlineData("discard", false, false)]
    [InlineData("save", true, true)]
    [InlineData("save", false, false)]
    [InlineData("exit-keeping", true, false)]
    [InlineData("exit-keeping", false, false)]
    [InlineData("exit-saving", true, true)]
    [InlineData("exit-saving", false, false)]
    public void ClosingWaitsOnlyWhenItSavesAnAffectedFile(string how, bool affected, bool waits) => RunStage(async stage =>
    {
        var document = await OpenDocumentAsync(stage, affected ? stage.Inner : Path.Combine(stage.Outside, "inner.txt"));
        document.Text = "edited";
        stage.Model.Options.Settings.RestoreSession = how == "exit-keeping";
        stage.Dialogs.Decision = how == "discard" ? UnsavedDocumentDecision.Discard : UnsavedDocumentDecision.Save;
        var (running, release) = await HoldShellAsync(stage, "rename");
        var closing = how.StartsWith("exit", StringComparison.Ordinal)
            ? stage.Model.CanCloseAsync()
            : stage.Model.CloseTabCommand.ExecuteAsync(document);
        if (waits)
        {
            await Settle();
            Assert.False(closing.IsCompleted);
        }
        else
        {
            await closing.WaitAsync(Limit, TestContext.Current.CancellationToken);
        }

        release.SetResult();
        await running.WaitAsync(Limit, TestContext.Current.CancellationToken);
        await closing.WaitAsync(Limit, TestContext.Current.CancellationToken);
    });

    [Fact]
    public void TwoOperationsKeepTheirOrderWhileAnUnrelatedSaveGoesThrough() => RunStage(async stage =>
    {
        var document = await OpenDocumentAsync(stage, stage.Inner);
        var other = await OpenDocumentAsync(stage, Path.Combine(stage.Outside, "inner.txt"));
        document.Text = "edited";
        other.Text = "unrelated";
        var (first, release) = await HoldShellAsync(stage, "rename");
        var renamed = Path.Combine(stage.Work, "renamed", "inner.txt");
        stage.Dialogs.Replies = new Queue<string>(["second.txt"]);
        var second = stage.Model.RenamePathAsync(stage.Inner);
        stage.Model.SelectedTab = other;
        await stage.Model.SaveCommand.ExecuteAsync(null).WaitAsync(Limit, TestContext.Current.CancellationToken);
        stage.Model.SelectedTab = document;
        var save = stage.Model.SaveCommand.ExecuteAsync(null);
        await Settle();

        Assert.False(save.IsCompleted);
        Assert.False(second.IsCompleted);
        release.SetResult();
        await first;
        await second.WaitAsync(Limit, TestContext.Current.CancellationToken);
        await save.WaitAsync(Limit, TestContext.Current.CancellationToken);

        Assert.Contains("先の操作で場所か中身が変わったため中止しました", Assert.Single(stage.Dialogs.Errors), StringComparison.Ordinal);
        Assert.Equal(renamed, document.FilePath);
        Assert.Equal("edited", File.ReadAllText(renamed));
        Assert.False(File.Exists(stage.Inner));
    });

    private sealed record Scene(
        MainWindowViewModel Model,
        GatedFiles Files,
        FakeShellFileService Shell,
        DocumentViewModel Tab,
        string Work,
        string Destination,
        string Target,
        string Other,
        ReplyingDialogs Dialogs);

    private void RunWithFolders(Func<Scene, Task> body, string reply = "renamed.txt") => fixture.Run(() =>
    {
        using var storage = new TemporaryStorage();
        var work = Directory.CreateDirectory(Path.Combine(storage.Path, "work")).FullName;
        var destination = Directory.CreateDirectory(Path.Combine(storage.Path, "destination")).FullName;
        var target = Path.Combine(work, "target.txt");
        var other = Path.Combine(storage.Path, "other.txt");
        File.WriteAllText(target, "target");
        File.WriteAllText(other, "other");
        var shell = new FakeShellFileService(Path.Combine(storage.Path, "trash"));
        var files = new GatedFiles();
        var dialogs = new ReplyingDialogs(reply);
        var vm = new MainWindowViewModel(files, dialogs, new AppSettings(), shellFiles: shell);

        SingleThreadedAsync.Run(async () =>
        {
            await vm.OpenPathsAsync([target, other]);
            var tab = vm.Documents.Single(document => document.FilePath == target);
            await body(new Scene(vm, files, shell, tab, work, destination, target, other, dialogs));
        });
    });

    internal sealed class GatedFiles : IDocumentFileService
    {
        private readonly DocumentFileService _inner = new();
        private Task _gate = Task.CompletedTask;
        private string? _under;

        public TaskCompletionSource Close(string? under = null)
        {
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _gate = release.Task;
            _under = under;
            return release;
        }

        public Func<Task>? Latency { get; set; }

        public int Resolutions { get; private set; }

        private async Task GateOf(string path)
        {
            if (Latency is { } latency)
            {
                await latency();
            }

            if (_under is null || FileNameRules.IsSameOrDescendant(path, _under))
            {
                await _gate;
            }
        }

        public async Task<TextDocumentContent> ReadAsync(string path, CancellationToken cancellationToken = default)
        {
            await GateOf(path);
            return await _inner.ReadAsync(path, cancellationToken);
        }

        public async Task<long?> GetLengthAsync(string path, CancellationToken cancellationToken = default)
        {
            await GateOf(path);
            return await _inner.GetLengthAsync(path, cancellationToken);
        }

        public Task<bool> DiskDiffersAsync(
            string path, string? diskHash, DiskStamp? recorded, CancellationToken cancellationToken = default)
            => _inner.DiskDiffersAsync(path, diskHash, recorded, cancellationToken);

        private Task _writes = Task.CompletedTask;

        public TaskCompletionSource HoldWrites()
        {
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _writes = release.Task;
            return release;
        }

        public async Task WriteAsync(
            string path, TextDocumentContent content, bool createBackup, CancellationToken cancellationToken = default)
        {
            await _writes;
            await _inner.WriteAsync(path, content, createBackup, cancellationToken);
        }

        public async Task<PathResolution> ResolvePathAsync(string path)
        {
            Resolutions++;
            await GateOf(path);
            return FileNameRules.Resolve(path);
        }

        public async Task<ShellPathCheck> CheckShellPathsAsync(IReadOnlyList<string> paths)
        {
            Resolutions++;
            foreach (var path in paths)
            {
                await GateOf(path);
            }

            return ShellPathCheck.Of(paths);
        }

        public async Task<bool> FileExistsAsync(string path, CancellationToken cancellationToken = default)
        {
            await GateOf(path);
            return File.Exists(path);
        }

        public async Task<bool> DirectoryExistsAsync(string path, CancellationToken cancellationToken = default)
        {
            await GateOf(path);
            return Directory.Exists(path);
        }
    }

    private sealed class ReplyingDialogs(string reply) : IEditorDialogService
    {
        public List<string> Errors { get; } = [];
        public Task<IReadOnlyList<string>> PickOpenPathsAsync() => Task.FromResult<IReadOnlyList<string>>([]);
        public string? SavePath { get; set; }
        public Func<string?>? NextSavePath { get; set; }
        public Task<string?> PickSavePathAsync(string suggestedFileName)
            => Task.FromResult(NextSavePath is { } next ? next() : SavePath);
        public Task HoldText { get; set; } = Task.CompletedTask;
        public Task CopyTextAsync(string text) => HoldText;
        public UnsavedDocumentDecision Decision { get; set; } = UnsavedDocumentDecision.Discard;
        public Task<UnsavedDocumentDecision> ConfirmUnsavedAsync(string documentName)
            => Task.FromResult(Decision);
        public Task ShowErrorAsync(string title, string message)
        {
            Errors.Add(message);
            return Task.CompletedTask;
        }

        public Task<int?> PickLineNumberAsync(int currentLine, int maximumLine) => Task.FromResult<int?>(null);
        public Task<GrepQuery?> PickGrepQueryAsync(GrepQuery initial) => Task.FromResult<GrepQuery?>(null);
        public Task<string?> PromptTextAsync(string title, string message, string initialText)
            => Task.FromResult<string?>(Replies?.Dequeue()
                ?? (title.Contains("フォルダ", StringComparison.Ordinal) ? "folder-" + reply : reply));
        public Queue<string>? Replies { get; set; }
        public bool Confirms { get; init; } = true;
        public int ConfirmCount { get; private set; }
        public Task<bool> ConfirmAsync(string title, string message)
        {
            ConfirmCount++;
            return Task.FromResult(Confirms);
        }
        public Task CheckForUpdatesAsync(bool manually) => Task.CompletedTask;
    }
}
