using Fumilume.Services;
using Fumilume.ViewModels;

namespace Fumilume.Tests;

public sealed partial class NonBlockingFileOperationTests
{
    public static TheoryData<string, bool, bool> ArrivalCases()
    {
        var data = new TheoryData<string, bool, bool>();
        foreach (var later in new[] { "delete", "rename", "cut" })
        foreach (var move in new[] { true, false })
        foreach (var replace in new[] { true, false })
        {
            data.Add(later, move, replace);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(ArrivalCases))]
    public void AnOperationOnWhatAnEarlierOneFillsStops(string later, bool move, bool replace) => RunStage(async stage =>
    {
        var third = Directory.CreateDirectory(Path.Combine(stage.Work, "third")).FullName;
        var merged = Directory.CreateDirectory(Path.Combine(stage.Destination, "box")).FullName;
        File.WriteAllText(Path.Combine(merged, "old.txt"), "old");
        var target = Path.Combine(stage.Destination, "spare.txt");
        File.WriteAllText(target, "old");
        var source = replace ? Path.Combine(stage.Outside, "spare.txt") : stage.Box;
        var filled = replace ? target : merged;
        stage.Shell.TransferInstead = (_, _) =>
        {
            stage.Shell.TransferInstead = null;
            Action<string, string> transfer = move
                ? (from, to) => File.Move(from, to, overwrite: true)
                : (from, to) => File.Copy(from, to, overwrite: true);
            if (replace)
            {
                transfer(source, target);
                return ShellOperationResult.Success([new(source, target, move)]);
            }

            var child = Path.Combine(merged, "inner.txt");
            transfer(stage.Inner, child);
            return ShellOperationResult.Success([new(stage.Box, merged), new(stage.Inner, child, move)]);
        };
        await stage.Shell.SetFileClipboardAsync([source], isCut: move);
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
        stage.Dialogs.Replies = new Queue<string>(["renamed"]);
        Task waiting;
        if (later == "cut")
        {
            stage.Shell.CopyOutside(filled, isCut: true);
            waiting = stage.Model.PasteIntoFolderAsync(third);
        }
        else
        {
            waiting = later == "delete" ? stage.Model.DeletePathAsync(filled) : stage.Model.RenamePathAsync(filled);
        }

        release.SetResult();
        await Bounded(Task.WhenAll(running, waiting));

        Assert.Contains("先の操作で場所か中身が変わったため中止しました", Assert.Single(stage.Dialogs.Errors), StringComparison.Ordinal);
        Assert.True(File.Exists(filled) || Directory.Exists(filled));
        Assert.Empty(Directory.GetFileSystemEntries(third));
    });

    [Theory]
    [InlineData("delete")]
    [InlineData("move")]
    [InlineData("copy")]
    public void AnOperationOnAFolderRunsAfterARenameInsideIt(string later) => RunStage(async stage =>
    {
        var third = Directory.CreateDirectory(Path.Combine(stage.Work, "third")).FullName;
        var release = new TaskCompletionSource();
        var started = new TaskCompletionSource();
        stage.Shell.Latency = () =>
        {
            started.TrySetResult();
            return release.Task;
        };
        stage.Dialogs.Replies = new Queue<string>(["renamed.txt"]);
        var running = stage.Model.RenamePathAsync(stage.Inner);
        await Bounded(started.Task);
        stage.Shell.Latency = null;
        Task waiting;
        if (later == "delete")
        {
            waiting = stage.Model.DeletePathAsync(stage.Box);
        }
        else
        {
            stage.Shell.CopyOutside(stage.Box, isCut: later == "move");
            waiting = stage.Model.PasteIntoFolderAsync(third);
        }

        release.SetResult();
        await Bounded(Task.WhenAll(running, waiting));

        Assert.Empty(stage.Dialogs.Errors);
        Assert.Equal(later == "copy", Directory.Exists(stage.Box));
        Assert.Equal(later != "delete", File.Exists(Path.Combine(third, "box", "renamed.txt")));
    });

    [Fact]
    public void ManyWaitingSourcesAreMarkedWithoutAStall() => RunStage(async stage =>
    {
        string[] Named(string folder) => [.. Enumerable.Range(0, 5_000)
            .Select(index =>
            {
                var path = Path.Combine(Directory.CreateDirectory(Path.Combine(stage.Outside, folder)).FullName, $"{index}.txt");
                File.Create(path).Dispose();
                return path;
            })];
        var watch = new System.Diagnostics.Stopwatch();
        stage.Shell.TransferInstead = (moved, into) =>
        {
            stage.Shell.TransferInstead = (_, _) => ShellOperationResult.Success([]);
            ShellTransfer[] changes =
                [.. moved.Select(path => new ShellTransfer(path, Path.Combine(into, Path.GetFileName(path)), true))];
            watch.Start();
            return ShellOperationResult.Success(changes);
        };
        await stage.Shell.SetFileClipboardAsync(Named("from"), isCut: true);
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
        await stage.Shell.SetFileClipboardAsync(Named("other"), isCut: false);
        var waiting = stage.Model.PasteIntoFolderAsync(Path.Combine(stage.Work, "box"));

        release.SetResult();
        await Bounded(running);
        var elapsed = watch.ElapsedMilliseconds;
        await Bounded(waiting);

        Assert.InRange(elapsed, 0, 3000);
    });

    [Fact]
    public void WhatStaysInAParentMovedWithItsChildFollows() => RunStage(async stage =>
    {
        var pdf = Path.Combine(stage.Box, "view.pdf");
        File.WriteAllBytes(pdf, PdfTextSelectionE2ETests.CreateFixturePdf());
        var history = Path.Combine(stage.Box, "history.txt");
        File.WriteAllText(history, "history");
        var document = await OpenDocumentAsync(stage, stage.Closed);
        await Bounded(stage.Model.CloseTabCommand.ExecuteAsync(await OpenDocumentAsync(stage, history)));
        await stage.Model.OpenPathsAsync([pdf]);
        var moved = Path.Combine(stage.Destination, "box");
        var child = Path.Combine(stage.Destination, "inner.txt");
        stage.Shell.TransferInstead = (_, _) =>
        {
            File.Move(stage.Inner, child);
            Directory.Move(stage.Box, moved);
            return ShellOperationResult.Success([new(stage.Inner, child, true), new(stage.Box, moved, true)]);
        };
        await stage.Shell.SetFileClipboardAsync([stage.Inner, stage.Box], isCut: true);

        await Bounded(stage.Model.PasteIntoFolderAsync(stage.Destination));
        var pdfs = stage.Model.Tabs.OfType<PdfDocumentViewModel>().Select(tab => tab.FilePath).ToArray();
        DisposePdfs(stage);

        Assert.Equal(Path.Combine(moved, "closed.txt"), document.FilePath);
        Assert.Equal([Path.Combine(moved, "view.pdf")], pdfs);
        Assert.Equal([Path.Combine(moved, "history.txt")], stage.Model.RecentClosedTabPaths);
    });

    [Fact]
    public void AFileGoneBeforeTheMoveDoesNotTakeTheOneThatCameFromAnotherFolderOfTheSameName() => RunStage(async stage =>
    {
        var first = Directory.CreateDirectory(Path.Combine(stage.Outside, "a", "d", "sub")).Parent!.FullName;
        var second = Directory.CreateDirectory(Path.Combine(stage.Outside, "b", "d", "sub")).Parent!.FullName;
        var gone = Path.Combine(first, "sub", "g.txt");
        File.WriteAllText(gone, "gone");
        File.WriteAllText(Path.Combine(second, "sub", "g.txt"), "another");
        var document = await OpenDocumentAsync(stage, gone);
        File.Delete(gone);
        Directory.Delete(Path.Combine(first, "sub"));
        var moved = Path.Combine(stage.Destination, "d");
        stage.Shell.TransferInstead = (_, _) =>
        {
            Directory.Move(first, moved);
            Directory.Move(Path.Combine(second, "sub"), Path.Combine(moved, "sub"));
            return ShellOperationResult.Success(
            [
                new(first, moved, true),
                new(second, moved),
                new(Path.Combine(second, "sub"), Path.Combine(moved, "sub"), true),
            ]);
        };
        await stage.Shell.SetFileClipboardAsync([first, second], isCut: true);

        await Bounded(stage.Model.PasteIntoFolderAsync(stage.Destination));

        Assert.Equal(gone, document.FilePath);
    });

    [Fact]
    public void AFileInASubfolderFollowsWhenAnotherFolderOfTheSameNameMergesIn() => RunStage(async stage =>
    {
        var first = Directory.CreateDirectory(Path.Combine(stage.Outside, "a", "d", "sub")).Parent!.FullName;
        var second = Directory.CreateDirectory(Path.Combine(stage.Outside, "b", "d", "sub")).Parent!.FullName;
        var kept = Path.Combine(first, "sub", "g.txt");
        File.WriteAllText(kept, "first");
        var added = Path.Combine(second, "sub", "h.txt");
        File.WriteAllText(added, "second");
        var document = await OpenDocumentAsync(stage, kept);
        var moved = Path.Combine(stage.Destination, "d");
        var child = Path.Combine(moved, "sub", "h.txt");
        stage.Shell.TransferInstead = (_, _) =>
        {
            Directory.Move(first, moved);
            File.Move(added, child);
            return ShellOperationResult.Success(
            [
                new(first, moved, true),
                new(second, moved),
                new(Path.Combine(second, "sub"), Path.Combine(moved, "sub")),
                new(added, child, true),
            ]);
        };
        await stage.Shell.SetFileClipboardAsync([first, second], isCut: true);

        await Bounded(stage.Model.PasteIntoFolderAsync(stage.Destination));

        Assert.Equal(Path.Combine(moved, "sub", "g.txt"), document.FilePath);
    });

    [Fact]
    public void TheSessionHoldsTheNewPathAsSoonAsTheMoveEnds() => RunStage(async stage =>
    {
        var document = await OpenDocumentAsync(stage, stage.Inner);
        var (running, release) = await HoldShellAsync(stage, "move");
        var blocked = new TaskCompletionSource();
        stage.Files.Latency = () => blocked.Task;

        release.SetResult();
        await Brief();
        var paths = stage.Model.CaptureSession().Tabs.Select(tab => tab.FilePath).ToArray();
        stage.Files.Latency = null;
        blocked.SetResult();
        await Bounded(running);

        Assert.Contains(Path.Combine(stage.Destination, "box", "inner.txt"), paths);
    });

    [Fact]
    public void ACreatedFileOpensWhereItsFolderWentBeforeItCouldBeOpened() => RunStage(async stage =>
    {
        var release = new TaskCompletionSource();
        var started = new TaskCompletionSource();
        stage.Shell.Latency = () =>
        {
            started.TrySetResult();
            return release.Task;
        };
        stage.Dialogs.Replies = new Queue<string>(["made.txt"]);
        var running = stage.Model.CreateItemAsync(stage.Box, isFolder: false);
        await Bounded(started.Task);
        stage.Shell.Latency = null;
        stage.Dialogs.Replies = new Queue<string>(["renamed"]);
        var rename = stage.Model.RenamePathAsync(stage.Box);

        release.SetResult();
        await Bounded(Task.WhenAll(running, rename));

        var made = Path.Combine(stage.Work, "renamed", "made.txt");
        Assert.Contains(stage.Model.Documents, document => document.FilePath == made);
        Assert.Empty(stage.Dialogs.Errors);
    });
}
