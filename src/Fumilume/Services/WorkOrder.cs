namespace Fumilume.Services;

internal enum WorkKind
{
    Save,
    SaveAs,
    Reload,
    Read,
    Macro,
    Shell,
}

internal sealed class Work : IDisposable
{
    internal enum Wait
    {
        Turn,
        ShellTurn,
        Start,
        Seat,
    }

    private readonly WorkOrder _order;
    private readonly Func<IEnumerable<string>> _paths;
    private readonly List<string> _added = [];
    private Func<string, Func<string, Task<IReadOnlyList<string>>>?, Task<bool>>? _inspect;

    internal Work(
        WorkOrder order,
        long sequence,
        WorkKind kind,
        string description,
        object? document,
        Func<IEnumerable<string>> paths)
    {
        _order = order;
        _paths = paths;
        Sequence = sequence;
        Kind = kind;
        Description = description;
        Document = document;
    }

    public long Sequence { get; }

    public WorkKind Kind { get; }

    public string Description { get; }

    public object? Document { get; }

    public Func<bool>? WithBackup { get; init; }

    public Func<string, Task<IReadOnlyList<string>>>? Companions { get; init; }

    public Func<Work, string?>? Notice { get; init; }

    public Func<string, Func<string, Task<IReadOnlyList<string>>>?, Task<bool>>? Inspect
    {
        get => _inspect;
        set
        {
            _inspect = value;
            Verdicts.Clear();
            _order.Advance();
        }
    }

    public bool Running { get; internal set; }

    public bool Withdrawn { get; internal set; }

    public bool Superseded { get; internal set; }

    public Func<bool>? HasNewerText { get; set; }

    public bool Joined { get; set; }

    public bool HasTurn { get; internal set; }

    public Task Blocked => BlockedSource.Task;

    public Task Done => DoneSource.Task;

    internal TaskCompletionSource BlockedSource { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal TaskCompletionSource DoneSource { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal TaskCompletionSource<bool>? Request { get; set; }

    internal Wait Waiting { get; set; }

    internal string? Shown { get; set; }

    internal IReadOnlyList<string>? Reached { get; set; }

    internal PathRemap? Texts { get; set; }

    internal Dictionary<(string Path, bool WithCompanions), Task<bool>> Verdicts { get; } = [];

    public IReadOnlyList<string> Paths()
    {
        var paths = _paths().Concat(_added).ToList();
        if (WithBackup?.Invoke() == true)
        {
            paths.AddRange(paths.Select(path => path + ".bak").ToArray());
        }

        return paths;
    }

    public void Add(IEnumerable<string> paths)
    {
        _added.AddRange(paths);
        _order.Advance();
    }

    public void Add(string path) => Add([path]);

    public Task<bool> TurnAsync() => _order.RequestAsync(this, Wait.Turn);

    public Task<bool> ShellTurnAsync() => _order.RequestAsync(this, Wait.ShellTurn);

    public Task<bool> StartAsync() => _order.RequestAsync(this, Wait.Start);

    public void LeaveSeat() => _order.LeaveSeat(this);

    public Task TakeSeatAsync() => _order.RequestAsync(this, Wait.Seat);

    public void Dispose() => _order.Remove(this);
}

internal sealed class WorkOrder
{
    private enum Overlap
    {
        No,
        Yes,
        Unknown,
    }

    private readonly List<Work> _works = [];
    private long _sequence;
    private Work? _seat;
    private bool _advancing;
    private bool _again;

    public Action<string?, string?>? Announce { get; set; }

    internal IReadOnlyList<Work> Works => _works;

    internal Action<Work>? Accepted { get; set; }

    internal Func<Task<bool>, Task<bool>>? Verdict { get; set; }

    public bool IsIdle => _works.Count == 0;

    public bool IsSeatFree => _seat is null;

    public Work Accept(
        WorkKind kind,
        string description,
        object? document,
        Func<IEnumerable<string>> paths,
        Func<bool>? withBackup = null,
        Func<string, Task<IReadOnlyList<string>>>? companions = null,
        Func<Work, string?>? notice = null)
    {
        var work = new Work(this, ++_sequence, kind, description, document, paths)
        {
            WithBackup = withBackup,
            Companions = companions,
            Notice = notice,
        };
        _works.Add(work);
        Accepted?.Invoke(work);
        return work;
    }

    public Task? LatestSave(object document)
        => _works.LastOrDefault(work => ReferenceEquals(work.Document, document) && IsSave(work))?.Done;

    public bool HasPending(object document, WorkKind kind)
        => _works.Any(work => ReferenceEquals(work.Document, document) && work.Kind == kind);

    public bool JoinsPending(object document, WorkKind kind)
    {
        var pending = _works.LastOrDefault(work => ReferenceEquals(work.Document, document) && work.Kind == kind);
        if (pending is null)
        {
            return false;
        }

        pending.Joined = true;
        return true;
    }

    public bool HasPendingWrite(object document)
        => _works.Any(work => ReferenceEquals(work.Document, document) && IsSave(work) && work.Paths().Count > 0);

    public Work? JoinableSave(object document)
        => _works.LastOrDefault(work => ReferenceEquals(work.Document, document) && work.Kind != WorkKind.Read)
            is { Kind: WorkKind.Save } last && last.HasNewerText?.Invoke() != true
            ? last
            : null;

    public bool IsWritingOlderText(object document)
        => _works.Any(work => ReferenceEquals(work.Document, document) && work.HasNewerText?.Invoke() == true);

    public Work? RunningSave => _seat is { } holder && IsSave(holder) ? holder : null;

    public void Supersede(Work saveAs)
    {
        var superseded = _works
            .Where(work => ReferenceEquals(work.Document, saveAs.Document)
                && work.Sequence < saveAs.Sequence
                && !work.Running
                && IsSave(work))
            .ToArray();
        foreach (var work in superseded)
        {
            work.Superseded = true;
        }

        WithdrawAll(superseded);
    }

    public void Withdraw(Work work)
    {
        work.Withdrawn = true;
        Remove(work);
    }

    public void WithdrawWaiting(WorkKind kind)
        => WithdrawAll(_works.Where(work => work.Kind == kind && !work.HasTurn).ToArray());

    public void WithdrawNotStarted(IEnumerable<Work> works)
        => WithdrawAll(works.Where(work => !work.Running).ToArray());

    internal Task<bool> RequestAsync(Work work, Work.Wait wait)
    {
        if (!_works.Contains(work))
        {
            return Task.FromResult(false);
        }

        var request = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        work.Request = request;
        work.Waiting = wait;
        Advance();
        return request.Task;
    }

    internal void LeaveSeat(Work work)
    {
        if (_seat == work)
        {
            _seat = null;
            Advance();
        }
    }

    internal void Remove(Work work)
    {
        if (!_works.Remove(work))
        {
            return;
        }

        if (_seat == work)
        {
            _seat = null;
        }

        if (work.Kind == WorkKind.Shell)
        {
            foreach (var waiting in _works)
            {
                waiting.Verdicts.Clear();
            }
        }

        Show(work, null);
        work.Request?.TrySetResult(false);
        work.Request = null;
        work.DoneSource.TrySetResult();
        Advance();
    }

    internal void Advance()
    {
        if (_advancing)
        {
            _again = true;
            return;
        }

        _advancing = true;
        try
        {
            do
            {
                _again = false;
                foreach (var work in _works.ToArray())
                {
                    Consider(work);
                }
            }
            while (_again);
        }
        finally
        {
            _advancing = false;
        }
    }

    private static bool IsSave(Work work) => work.Kind is WorkKind.Save or WorkKind.SaveAs;

    private static bool NeedsSeat(Work work, Work.Wait wait)
        => work.Kind != WorkKind.Macro && wait is Work.Wait.Start or Work.Wait.Seat;

    private void WithdrawAll(IReadOnlyList<Work> works)
    {
        foreach (var work in works)
        {
            work.Withdrawn = true;
        }

        var outer = _advancing;
        _advancing = true;
        try
        {
            foreach (var work in works)
            {
                Remove(work);
            }
        }
        finally
        {
            _advancing = outer;
            Advance();
        }
    }

    private void Consider(Work work)
    {
        if (work.Request is not { } request || !_works.Contains(work))
        {
            return;
        }

        var wait = work.Waiting;
        if (wait != Work.Wait.Seat)
        {
            var (blocked, unknown, shell) = Blocking(work, shellsOnly: wait == Work.Wait.ShellTurn);
            if (blocked)
            {
                if (shell is not null || !unknown)
                {
                    work.BlockedSource.TrySetResult();
                    Show(work, shell is null ? null : work.Notice?.Invoke(shell));
                }

                return;
            }
        }

        Show(work, null);
        if (NeedsSeat(work, wait))
        {
            if (_seat is not null && _seat != work)
            {
                return;
            }

            _seat = work;
        }

        work.Running |= wait == Work.Wait.Start;
        work.HasTurn = true;
        work.Request = null;
        _again = true;
        request.TrySetResult(true);
    }

    private (bool Blocked, bool Unknown, Work? Shell) Blocking(Work work, bool shellsOnly)
    {
        var blocked = false;
        var unknown = false;
        Work? shell = null;
        foreach (var other in _works)
        {
            if (other == work
                || other.Sequence > work.Sequence && !other.Running
                || shellsOnly && other.Kind != WorkKind.Shell)
            {
                continue;
            }

            var overlap = Overlaps(work, other);
            if (overlap == Overlap.No)
            {
                continue;
            }

            blocked = true;
            unknown |= overlap == Overlap.Unknown;
            if (overlap == Overlap.Yes && other.Kind == WorkKind.Shell)
            {
                shell = other;
            }
        }

        return (blocked, unknown, shell);
    }

    private Overlap Overlaps(Work work, Work other)
    {
        if (work.Kind == WorkKind.Shell)
        {
            return other.Kind == WorkKind.Shell ? Overlap.Yes : Covers(work, other);
        }

        if (other.Kind == WorkKind.Shell)
        {
            return Covers(other, work);
        }

        var escapes = work.Kind == WorkKind.SaveAs && (IsSave(other) || other.Kind == WorkKind.Read) && !other.Running;
        if (!escapes && work.Document is not null && ReferenceEquals(work.Document, other.Document))
        {
            return Overlap.Yes;
        }

        var paths = work.Paths();
        return other.Paths().Any(path => paths.Any(own => FileNameRules.ArePathsEqual(own, path)))
            ? Overlap.Yes
            : Overlap.No;
    }

    private Overlap Covers(Work shell, Work other)
    {
        var paths = other.Paths();
        if (paths.Count == 0)
        {
            return Overlap.No;
        }

        var reached = shell.Paths();
        if (shell.Texts is not { } texts
            || shell.Reached?.SequenceEqual(reached, StringComparer.Ordinal) != true)
        {
            shell.Reached = reached;
            shell.Texts = texts = PathRemap.Removing(reached);
            shell.Verdicts.Clear();
        }

        if (paths.Any(path => texts.TryRebase(path, out _)))
        {
            return Overlap.Yes;
        }

        if (shell.Inspect is not { } inspect)
        {
            return Overlap.No;
        }

        var result = Overlap.No;
        foreach (var path in paths)
        {
            var companions = other.WithBackup?.Invoke() == true ? other.Companions : null;
            var key = (path, companions is not null);
            if (!shell.Verdicts.TryGetValue(key, out var verdict))
            {
                verdict = inspect(path, companions);
                shell.Verdicts[key] = verdict = Verdict is { } delay ? delay(verdict) : verdict;
                if (!verdict.IsCompleted)
                {
                    AdvanceWhenKnown(verdict);
                }
            }

            if (!verdict.IsCompleted)
            {
                result = Overlap.Unknown;
            }
            else if (!verdict.IsCompletedSuccessfully || verdict.Result)
            {
                return Overlap.Yes;
            }
        }

        return result;
    }

    private async void AdvanceWhenKnown(Task verdict)
    {
        await Task.WhenAny(verdict);
        Advance();
    }

    private void Show(Work work, string? notice)
    {
        if (work.Shown == notice)
        {
            return;
        }

        var previous = work.Shown;
        work.Shown = notice;
        Announce?.Invoke(previous, notice);
    }
}
