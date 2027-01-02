using Fumilume.Services;

namespace Fumilume.Tests;

public sealed partial class NonBlockingFileOperationTests
{
    private static string MergeLeavingInnerBehind(Stage stage)
    {
        var merged = Directory.CreateDirectory(Path.Combine(stage.Destination, "box")).FullName;
        File.WriteAllText(Path.Combine(merged, "inner.txt"), "another");
        stage.Shell.TransferInstead = (_, _) =>
        {
            stage.Shell.TransferInstead = null;
            File.Move(stage.Closed, Path.Combine(merged, "closed.txt"));
            return ShellOperationResult.Success(
            [
                new ShellTransfer(stage.Box, merged),
                new ShellTransfer(stage.Closed, Path.Combine(merged, "closed.txt"), MovedWhole: true),
            ]);
        };
        return merged;
    }

    [Theory]
    [InlineData("delete")]
    [InlineData("rename")]
    public void AnOperationAskedBeforeAMergedMoveEndsStops(string asked) => RunStage(async stage =>
    {
        var merged = MergeLeavingInnerBehind(stage);
        var (running, release) = await HoldShellAsync(stage, "move");
        stage.Dialogs.Replies = new Queue<string>(["renamed"]);

        var waiting = asked == "delete"
            ? stage.Model.DeletePathAsync(stage.Box)
            : stage.Model.RenamePathAsync(stage.Box);
        release.SetResult();
        await Bounded(Task.WhenAll(running, waiting));

        Assert.Contains("先の操作で場所か中身が変わったため中止しました", Assert.Single(stage.Dialogs.Errors), StringComparison.Ordinal);
        Assert.Equal("inner", File.ReadAllText(stage.Inner));
        Assert.Equal("another", File.ReadAllText(Path.Combine(merged, "inner.txt")));
        Assert.True(File.Exists(Path.Combine(merged, "closed.txt")));
    });

    [Fact]
    public void ATabSpelledInAnotherCaseFollowsItsOwnFileRatherThanItsFolder() => RunStage(async stage =>
    {
        var document = await OpenDocumentAsync(stage, Path.Combine(stage.Box, "INNER.txt"));
        var merged = Directory.CreateDirectory(Path.Combine(stage.Destination, "box")).FullName;
        File.WriteAllText(Path.Combine(merged, "INNER.txt"), "another");
        var kept = Path.Combine(merged, "inner (2).txt");
        stage.Shell.TransferInstead = (_, _) =>
        {
            File.Move(stage.Inner, kept);
            File.Move(stage.Closed, Path.Combine(merged, "closed.txt"));
            Directory.Delete(stage.Box);
            return ShellOperationResult.Success(
                [new ShellTransfer(stage.Box, merged), new ShellTransfer(stage.Inner, kept, MovedWhole: true)]);
        };
        await stage.Shell.SetFileClipboardAsync([stage.Box], isCut: true);

        await Bounded(stage.Model.PasteIntoFolderAsync(stage.Destination));

        Assert.Equal(kept, document.FilePath);
    });

    [Fact]
    public void APasteReadWhileAMergedMoveEndsStops() => RunStage(async stage =>
    {
        var merged = MergeLeavingInnerBehind(stage);
        var (running, release) = await HoldShellAsync(stage, "move");
        var read = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        stage.Shell.CopyOutside(stage.Inner, isCut: true);
        stage.Shell.ReadLatency = () => read.Task;

        var third = Directory.CreateDirectory(Path.Combine(stage.Work, "third")).FullName;
        var paste = stage.Model.PasteIntoFolderAsync(third);
        release.SetResult();
        await Until(() => File.Exists(Path.Combine(merged, "closed.txt")));
        await Brief();
        read.SetResult();
        await Bounded(Task.WhenAll(running, paste));

        Assert.Contains("先の操作で場所か中身が変わったため中止しました", Assert.Single(stage.Dialogs.Errors), StringComparison.Ordinal);
        Assert.Empty(Directory.GetFileSystemEntries(third));
        Assert.Equal("another", File.ReadAllText(Path.Combine(merged, "inner.txt")));
    });

    [Fact]
    public void ADeleteAskedAfterAMergedMoveDeletesTheFileLeftBehind() => RunStage(async stage =>
    {
        var merged = MergeLeavingInnerBehind(stage);
        await stage.Shell.SetFileClipboardAsync([stage.Box], isCut: true);
        await Bounded(stage.Model.PasteIntoFolderAsync(stage.Destination));

        await Bounded(stage.Model.DeletePathAsync(stage.Inner));

        Assert.False(File.Exists(stage.Inner));
        Assert.Equal("another", File.ReadAllText(Path.Combine(merged, "inner.txt")));
    });

    [Fact]
    public void ARenameWithManyKnownPathsDoesNotCheckTheDisk() => RunStage(async stage =>
    {
        var positions = stage.Model.Options.Settings.CaretPositions;
        for (var index = 0; index < 190; index++)
        {
            positions[Path.Combine(stage.Box, $"known{index}.txt")] = index;
        }

        var (running, release) = await HoldShellAsync(stage, "rename");
        var checks = 0;
        stage.Files.Latency = () =>
        {
            Interlocked.Increment(ref checks);
            return Task.CompletedTask;
        };
        release.SetResult();
        await Bounded(running);

        var renamed = Path.Combine(stage.Work, "renamed") + Path.DirectorySeparatorChar;
        Assert.All(
            stage.Model.Options.Settings.CaretPositions.Keys,
            path => Assert.StartsWith(renamed, path, StringComparison.Ordinal));
        Assert.Equal(0, checks);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CutAndPasteBetweenFoldersThatDifferOnlyInCaseMovesTheFile(bool opened) => RunStage(async stage =>
    {
        var folder = CaseSensitiveFolder(stage.Work);
        var lower = Directory.CreateDirectory(Path.Combine(folder, "dir")).FullName;
        var upper = Directory.CreateDirectory(Path.Combine(folder, "DIR")).FullName;
        var source = Path.Combine(lower, "a.txt");
        File.WriteAllText(source, "a");
        if (opened)
        {
            await stage.Model.OpenPathsAsync([source]);
        }

        stage.Shell.TransferInstead = (_, _) =>
        {
            File.Move(source, Path.Combine(upper, "a.txt"));
            return ShellOperationResult.Success([new ShellTransfer(source, Path.Combine(upper, "a.txt"))]);
        };
        await stage.Shell.SetFileClipboardAsync([source], isCut: true);

        await Bounded(stage.Model.PasteIntoFolderAsync(upper));

        Assert.Empty(stage.Dialogs.Errors);
        Assert.True(File.Exists(Path.Combine(upper, "a.txt")));
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ASkippedItemIsNotMadeUpForByTheItemsInsideAMergedFolder(bool everything)
    {
        var folder = Path.Combine(Path.GetTempPath(), "box");
        var other = Path.Combine(Path.GetTempPath(), "other.txt");
        ShellTransfer[] completed =
        [
            new(Path.Combine(folder, "a.txt"), "1"),
            new(Path.Combine(folder, "b.txt"), "2"),
            new(folder.ToUpperInvariant(), "3"),
            .. everything ? [new ShellTransfer(other, "4")] : Array.Empty<ShellTransfer>(),
        ];

        Assert.Equal(everything, WindowsShellFileService.CoversAll(completed, [folder, other]));
    }

    [Theory]
    [InlineData("delete")]
    [InlineData("rename")]
    [InlineData("copy")]
    [InlineData("cut")]
    public void AnOperationWaitingOnAFolderDoesNotFollowItIntoAnExistingFolder(string asked) => RunStage(async stage =>
    {
        var merged = Directory.CreateDirectory(Path.Combine(stage.Destination, "box")).FullName;
        var original = Path.Combine(merged, "original.txt");
        File.WriteAllText(original, "original");
        var third = Directory.CreateDirectory(Path.Combine(stage.Work, "third")).FullName;
        stage.Shell.TransferInstead = (_, _) =>
        {
            stage.Shell.TransferInstead = null;
            File.Move(stage.Inner, Path.Combine(merged, "inner.txt"));
            File.Move(stage.Closed, Path.Combine(merged, "closed.txt"));
            Directory.Delete(stage.Box);
            return ShellOperationResult.Success(
            [
                new ShellTransfer(stage.Box, merged),
                new ShellTransfer(stage.Inner, Path.Combine(merged, "inner.txt"), MovedWhole: true),
                new ShellTransfer(stage.Closed, Path.Combine(merged, "closed.txt"), MovedWhole: true),
            ]);
        };
        var (running, release) = await HoldShellAsync(stage, "move");

        Task waiting;
        if (asked == "delete")
        {
            waiting = stage.Model.DeletePathAsync(stage.Box);
        }
        else if (asked == "rename")
        {
            waiting = stage.Model.RenamePathAsync(stage.Box);
        }
        else
        {
            stage.Shell.CopyOutside(stage.Box, isCut: asked == "cut");
            waiting = stage.Model.PasteIntoFolderAsync(third);
        }

        release.SetResult();
        await Bounded(Task.WhenAll(running, waiting));

        Assert.Equal("original", File.ReadAllText(original));
        Assert.Empty(Directory.GetFileSystemEntries(third));
    });

    [Theory]
    [InlineData("move")]
    [InlineData("rename")]
    [InlineData("Box")]
    public void ADeleteWaitingOnAFolderThatMovedStops(string operation) => RunStage(async stage =>
    {
        stage.Dialogs.Replies = new Queue<string>([operation == "Box" ? "Box" : "renamed"]);
        var (running, release) = await HoldShellAsync(stage, operation == "move" ? "move" : "rename");

        var delete = stage.Model.DeletePathAsync(stage.Box);
        release.SetResult();
        await Bounded(Task.WhenAll(running, delete));

        Assert.Contains("先の操作で場所か中身が変わったため中止しました", Assert.Single(stage.Dialogs.Errors), StringComparison.Ordinal);
        var moved = operation == "move" ? Path.Combine(stage.Destination, "box") : Path.Combine(stage.Work, operation == "Box" ? "Box" : "renamed");
        Assert.True(File.Exists(Path.Combine(moved, "inner.txt")));
    });

    [Fact]
    public void APasteReadAcrossTwoOperationsStopsAndSaysSo() => RunStage(async stage =>
    {
        var third = Directory.CreateDirectory(Path.Combine(stage.Work, "third")).FullName;
        var spare = Path.Combine(stage.Outside, "spare.txt");
        var renamed = Path.Combine(stage.Outside, "renamed");
        var (running, release) = await HoldShellAsync(stage, "move");
        var rename = stage.Model.RenamePathAsync(spare);
        var read = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        stage.Shell.CopyOutside(spare);
        stage.Shell.ReadLatency = () => read.Task;
        var paste = stage.Model.PasteIntoFolderAsync(third);

        release.SetResult();
        await Until(() => File.Exists(renamed));
        await Brief();
        read.SetResult();
        await Bounded(Task.WhenAll(running, rename, paste));

        Assert.Contains("先の操作で場所か中身が変わったため中止しました", Assert.Single(stage.Dialogs.Errors), StringComparison.Ordinal);
        Assert.Empty(Directory.GetFileSystemEntries(third));
    });

    [Fact]
    public async Task ATwinThatDiffersOnlyInCaseIsNotRefusedAsTheFolderItself()
    {
        using var storage = new TemporaryStorage();
        var folder = CaseSensitiveFolder(storage.Path);
        var lower = Directory.CreateDirectory(Path.Combine(folder, "dir")).FullName;
        var upper = Directory.CreateDirectory(Path.Combine(folder, "DIR")).FullName;
        File.WriteAllText(Path.Combine(lower, "a.txt"), "a");
        var shell = new WindowsShellFileService(null, suppressShellUi: true);

        var result = await shell.TransferAsync([lower], upper, move: true, renameOnCollision: false);

        Assert.Null(result.ErrorMessage);
        Assert.Single(Directory.GetFiles(folder, "a.txt", SearchOption.AllDirectories));
        var inside = Directory.CreateDirectory(Path.Combine(lower, "inside")).FullName;
        Assert.True((await shell.TransferAsync([lower], inside, move: true, renameOnCollision: false)).IsFailed);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ADeleteDoesNotFollowAFolderIntoOneThatTookInAnother(bool twins) => RunStage(async stage =>
    {
        var merged = Path.Combine(stage.Destination, "box");
        var twin = Directory.CreateDirectory(Path.Combine(stage.Outside, "box")).FullName;
        File.WriteAllText(Path.Combine(twin, "twin.txt"), "twin");
        var kept = Path.Combine(merged, "twin.txt");
        stage.Shell.TransferInstead = (_, _) =>
        {
            stage.Shell.TransferInstead = null;
            List<ShellTransfer> done = [];
            if (twins)
            {
                Directory.Move(stage.Box, merged);
                File.Move(Path.Combine(twin, "twin.txt"), kept);
                done.Add(new(stage.Box, merged, MovedWhole: true));
                done.Add(new(twin, merged));
                done.Add(new(Path.Combine(twin, "twin.txt"), kept, MovedWhole: true));
            }
            else
            {
                Directory.CreateDirectory(merged);
                File.WriteAllText(kept, "twin");
                File.Move(stage.Inner, Path.Combine(merged, "inner.txt"));
                done.Add(new(stage.Box, merged));
                done.Add(new(stage.Inner, Path.Combine(merged, "inner.txt"), MovedWhole: true));
            }

            return ShellOperationResult.Success(done);
        };
        await stage.Shell.SetFileClipboardAsync(twins ? [stage.Box, twin] : [stage.Box], isCut: true);
        var release = new TaskCompletionSource();
        var started = new TaskCompletionSource();
        stage.Shell.Latency = () =>
        {
            started.TrySetResult();
            return release.Task;
        };
        var running = stage.Model.PasteIntoFolderAsync(stage.Destination);
        await Bounded(started.Task);
        stage.Shell.Latency = null;

        var delete = stage.Model.DeletePathAsync(stage.Box);
        release.SetResult();
        await Bounded(Task.WhenAll(running, delete));

        Assert.Contains("先の操作で場所か中身が変わったため中止しました", Assert.Single(stage.Dialogs.Errors), StringComparison.Ordinal);
        Assert.Equal("twin", File.ReadAllText(kept));
        Assert.True(File.Exists(Path.Combine(merged, "inner.txt")));
    });

    [Fact]
    public void ATabOfAFileGoneBeforeAMergeDoesNotTakeTheSameNameInTheOtherFolder() => RunStage(async stage =>
    {
        var merged = MergeLeavingInnerBehind(stage);
        var gone = Path.Combine(stage.Box, "gone.txt");
        File.WriteAllText(gone, "gone");
        var document = await OpenDocumentAsync(stage, gone);
        stage.Model.Options.Settings.RecentFiles = [gone];
        File.Delete(gone);
        File.WriteAllText(Path.Combine(merged, "gone.txt"), "another");
        await stage.Shell.SetFileClipboardAsync([stage.Box], isCut: true);

        await Bounded(stage.Model.PasteIntoFolderAsync(stage.Destination));

        Assert.Equal(gone, document.FilePath);
        Assert.Equal([gone], stage.Model.Options.Settings.RecentFiles);
    });

    [Fact]
    public void ATabDoesNotTakeTheFileThatReplacedItsOwnAtTheDestination() => RunStage(async stage =>
    {
        var merged = Path.Combine(stage.Destination, "box");
        var target = Path.Combine(merged, "inner.txt");
        var later = Path.Combine(stage.Outside, "inner.txt");
        var document = await OpenDocumentAsync(stage, stage.Inner);
        stage.Shell.TransferInstead = (_, _) =>
        {
            Directory.Move(stage.Box, merged);
            File.Move(later, target, overwrite: true);
            return ShellOperationResult.Success([new(stage.Box, merged, MovedWhole: true), new(later, target, MovedWhole: true)]);
        };
        await stage.Shell.SetFileClipboardAsync([stage.Box, later], isCut: true);

        await Bounded(stage.Model.PasteIntoFolderAsync(stage.Destination));

        Assert.NotEqual(target, document.FilePath);
    });

    [Theory]
    [InlineData("files")]
    [InlineData("merged")]
    [InlineData("left")]
    [InlineData("nested")]
    [InlineData("stayed")]
    public void ManyKnownPathsAreNotCheckedOneByOneAfterAMove(string shape) => RunStage(async stage =>
    {
        var merged = Directory.CreateDirectory(Path.Combine(stage.Destination, "box")).FullName;
        var positions = stage.Model.Options.Settings.CaretPositions;
        var sources = new string[190];
        for (var index = 0; index < sources.Length; index++)
        {
            var folder = shape == "nested" ? Path.Combine(stage.Box, $"sub{index % 10}") : stage.Box;
            Directory.CreateDirectory(folder);
            sources[index] = Path.Combine(folder, $"known{index}.txt");
            File.WriteAllText(sources[index], "known");
            positions[sources[index]] = index;
        }

        var moved = shape switch { "left" => sources[1..], "stayed" => [], _ => sources };
        stage.Shell.TransferInstead = (_, _) =>
        {
            List<ShellTransfer> done = [];
            if (shape != "files")
            {
                done.Add(new(stage.Box, merged));
            }

            if (shape == "nested")
            {
                foreach (var folder in Directory.GetDirectories(stage.Box, "sub*"))
                {
                    var target = Path.Combine(merged, Path.GetFileName(folder));
                    Directory.Move(folder, target);
                    done.Add(new(folder, target, MovedWhole: true));
                }

                return ShellOperationResult.Success(done);
            }

            foreach (var source in moved)
            {
                var target = Path.Combine(merged, Path.GetFileName(source));
                File.Move(source, target);
                done.Add(new(source, target, MovedWhole: true));
            }

            return ShellOperationResult.Success(done);
        };
        await stage.Shell.SetFileClipboardAsync(shape == "files" ? sources : [stage.Box], isCut: true);
        var release = new TaskCompletionSource();
        var started = new TaskCompletionSource();
        stage.Shell.Latency = () =>
        {
            started.TrySetResult();
            return release.Task;
        };
        var running = stage.Model.PasteIntoFolderAsync(stage.Destination);
        await Bounded(started.Task);
        var checks = 0;
        stage.Files.Latency = () =>
        {
            Interlocked.Increment(ref checks);
            return Task.CompletedTask;
        };
        release.SetResult();
        await Bounded(running);

        Assert.Equal(0, checks);
        Assert.Equal(moved.Length, stage.Model.Options.Settings.CaretPositions.Keys.Count(path => path.StartsWith(merged, StringComparison.Ordinal)));
    });
}
