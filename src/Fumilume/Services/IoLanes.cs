namespace Fumilume.Services;

internal sealed class IoLanes(int maximumThreads)
{
    private static readonly TimeSpan IdleLifetime = TimeSpan.FromSeconds(2);

    private readonly object _gate = new();
    private readonly Dictionary<string, Lane> _lanes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Queue<string> _ready = new();
    private TaskCompletionSource? _settled;
    private int _threads;
    private int _idle;
    private int _outstanding;

    public Task Settled
    {
        get
        {
            lock (_gate)
            {
                return _outstanding == 0
                    ? Task.CompletedTask
                    : (_settled ??= new(TaskCreationOptions.RunContinuationsAsynchronously)).Task;
            }
        }
    }

    public void Post(string name, string key, Action work)
    {
        lock (_gate)
        {
            if (!_lanes.TryGetValue(name, out var lane))
            {
                _lanes[name] = lane = new();
            }

            if (!lane.Queued.Add(key))
            {
                return;
            }

            lane.Jobs.Enqueue((key, work));
            _outstanding++;
            if (!lane.Busy && lane.Jobs.Count == 1)
            {
                _ready.Enqueue(name);
            }

            if (_ready.Count > _idle && _threads < maximumThreads)
            {
                _threads++;
                new Thread(Run) { IsBackground = true, Name = "Fumilume.FileIo" }.Start();
            }
            else
            {
                Monitor.Pulse(_gate);
            }
        }
    }

    private void Run()
    {
        while (TryTake(out var lane, out var work))
        {
            try
            {
                work();
            }
            catch (Exception ex)
            {
                AppLogger.For<IoLanes>().Warn("ファイルの確認に失敗しました。", ex);
            }

            Complete(lane);
        }
    }

    private bool TryTake(out string name, out Action work)
    {
        lock (_gate)
        {
            while (_ready.Count == 0)
            {
                _idle++;
                var signaled = Monitor.Wait(_gate, IdleLifetime);
                _idle--;
                if (!signaled && _ready.Count == 0)
                {
                    _threads--;
                    name = string.Empty;
                    work = static () => { };
                    return false;
                }
            }

            name = _ready.Dequeue();
            var lane = _lanes[name];
            lane.Busy = true;
            var job = lane.Jobs.Dequeue();
            lane.Queued.Remove(job.Key);
            work = job.Work;
            return true;
        }
    }

    private void Complete(string name)
    {
        TaskCompletionSource? settled = null;
        lock (_gate)
        {
            var lane = _lanes[name];
            lane.Busy = false;
            if (lane.Jobs.Count > 0)
            {
                _ready.Enqueue(name);
            }
            else
            {
                _lanes.Remove(name);
            }

            if (--_outstanding == 0)
            {
                (settled, _settled) = (_settled, null);
            }
        }

        settled?.TrySetResult();
    }

    private sealed class Lane
    {
        public Queue<(string Key, Action Work)> Jobs { get; } = new();

        public HashSet<string> Queued { get; } = new(StringComparer.OrdinalIgnoreCase);

        public bool Busy { get; set; }
    }
}
