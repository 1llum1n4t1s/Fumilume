using System.Collections.Concurrent;

namespace Fumilume.Tests;

public static class SingleThreadedAsync
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    public static void Run(Func<Task> body)
    {
        var previous = SynchronizationContext.Current;
        var context = new QueueSynchronizationContext();
        SynchronizationContext.SetSynchronizationContext(context);
        try
        {
            var task = body();
            context.DrainUntil(task);
            task.GetAwaiter().GetResult();
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    }

    private sealed class QueueSynchronizationContext : SynchronizationContext
    {
        private readonly BlockingCollection<(SendOrPostCallback Callback, object? State)> _queue = [];

        public override void Post(SendOrPostCallback d, object? state) => _queue.Add((d, state));

        public override void Send(SendOrPostCallback d, object? state)
        {
            if (Current == this)
            {
                d(state);
                return;
            }

            throw new NotSupportedException("別スレッドからの同期呼び出しには対応していません。");
        }

        public void DrainUntil(Task task)
        {
            while (!task.IsCompleted)
            {
                if (!_queue.TryTake(out var work, Timeout))
                {
                    throw new TimeoutException("非同期処理が終わりませんでした。");
                }

                work.Callback(work.State);
            }

            while (_queue.TryTake(out var remaining, TimeSpan.Zero))
            {
                remaining.Callback(remaining.State);
            }
        }
    }
}
