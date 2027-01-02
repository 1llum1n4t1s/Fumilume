using System.Diagnostics;
using Avalonia.Threading;

namespace Fumilume.ViewModels;

internal sealed class FolderListingQueue
{
    private static readonly TimeSpan SliceBudget = TimeSpan.FromMilliseconds(8);
    private readonly Queue<(FolderTreeRows Rows, Action Apply, TaskCompletionSource Done)> _pending = new();

    private int _listing;
    private bool _scheduled;

    internal async Task ApplyListingAsync<T>(FolderTreeRows rows, Task<T> listing, Action<T> apply)
    {
        _listing++;
        T result;
        try
        {
            result = await listing;
        }
        finally
        {
            _listing--;
        }

        if (_listing == 0 && _pending.Count == 0) apply(result);
        else await ApplyAsync(rows, () => apply(result));
    }

    internal Task ApplyAsync(FolderTreeRows rows, Action apply)
    {
        var done = new TaskCompletionSource();
        _pending.Enqueue((rows, apply, done));
        Schedule();
        return done.Task;
    }

    private void Schedule()
    {
        if (_scheduled) return;
        _scheduled = true;
        Dispatcher.UIThread.Post(ApplySlice, DispatcherPriority.Background);
    }

    private void ApplySlice()
    {
        _scheduled = false;
        if (!_pending.TryPeek(out var first)) return;
        var rows = first.Rows;
        var applied = new List<(TaskCompletionSource Done, Exception? Failure)>();
        var started = Stopwatch.GetTimestamp();
        Exception? batchFailure = null;
        try
        {
            rows.RunBatch(() =>
            {
                do
                {
                    var (_, apply, done) = _pending.Dequeue();
                    try
                    {
                        apply();
                        applied.Add((done, null));
                    }
                    catch (Exception ex)
                    {
                        applied.Add((done, ex));
                    }
                }
                while (_pending.TryPeek(out var next) && ReferenceEquals(next.Rows, rows)
                    && Stopwatch.GetElapsedTime(started) < SliceBudget);
            });
        }
        catch (Exception ex)
        {
            batchFailure = ex;
        }

        if (_pending.Count > 0) Schedule();
        foreach (var (done, failure) in applied)
        {
            if ((failure ?? batchFailure) is { } error) done.SetException(error);
            else done.SetResult();
        }
    }
}
