using Avalonia.Threading;
using Fumilume.ViewModels;
using Xunit;

namespace Fumilume.Tests;

[Collection(HeadlessAppCollection.Name)]
public sealed class FolderListingQueueTests(HeadlessAppFixture fixture)
{
    [Fact]
    public void AStartQueuedDuringASliceLeavesNoEmptySlice() => fixture.Run(() =>
    {
        var queue = new FolderListingQueue();
        var rows = new FolderTreeRows();
        var slow = new TaskCompletionSource<int>();
        var waiting = queue.ApplyListingAsync(rows, slow.Task, _ => { });
        var applied = 0;
        Task? inner = null;
        var outer = queue.ApplyAsync(rows, () => inner = queue.ApplyListingAsync(rows, Task.FromResult(1), _ => applied++));

        Dispatcher.UIThread.RunJobs();

        Assert.True(outer.IsCompletedSuccessfully);
        Assert.True(inner?.IsCompletedSuccessfully);
        Assert.Equal(1, applied);
        slow.SetResult(0);
        Dispatcher.UIThread.RunJobs();
        Assert.True(waiting.IsCompletedSuccessfully);
    });

    [Fact]
    public void AFailureInsideASliceFailsItsTaskAndKeepsTheQueueRunning() => fixture.Run(() =>
    {
        var queue = new FolderListingQueue();
        var rows = new FolderTreeRows();
        var root = new FolderTreeNode(new("C:\\root", "root", true, false), null, rows.OnExpansionChanged);
        rows.AddRoot(root);
        rows.Changed += () => throw new InvalidOperationException("changed");

        var failed = queue.ApplyAsync(rows, () => root.IsExpanded = true);
        Dispatcher.UIThread.RunJobs();
        var next = queue.ApplyAsync(rows, () => { });
        var apply = queue.ApplyAsync(rows, () => throw new InvalidOperationException("apply"));
        Dispatcher.UIThread.RunJobs();

        Assert.Equal("changed", failed.Exception?.InnerException?.Message);
        Assert.True(next.IsCompletedSuccessfully);
        Assert.Equal("apply", apply.Exception?.InnerException?.Message);
    });
}
