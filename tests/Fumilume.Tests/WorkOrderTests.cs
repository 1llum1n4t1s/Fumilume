using Fumilume.Services;

namespace Fumilume.Tests;

public sealed class WorkOrderTests
{
    private const int FirstSeed = 0;
    private const int Runs = 600;
    private const int Steps = 80;

    [Fact]
    public void RandomRequestsNeverOverlapNeverReorderAndAlwaysDrain()
    {
        var context = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(null);
        try
        {
            var violations = new List<string>();
            for (var seed = FirstSeed; seed < FirstSeed + Runs; seed++)
            {
                if (new Scenario(seed).Run(Steps) is { } violation)
                {
                    violations.Add($"seed {seed}: {violation}");
                }
            }

            Assert.True(violations.Count == 0, $"{violations.Count}\n{string.Join('\n', violations.Take(5))}");
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(context);
        }
    }

    [Theory]
    [InlineData("Save", null, true)]
    [InlineData("Save", false, true)]
    [InlineData("Save", true, false)]
    [InlineData("Save,Read", null, true)]
    [InlineData("Save,SaveAs", null, false)]
    [InlineData("Save,Reload", null, false)]
    [InlineData("Save,Macro", null, false)]
    [InlineData("SaveAs", null, false)]
    [InlineData("SaveAs,Save", null, true)]
    public void ASaveIsJoinedOnlyWhileNothingButReadsAndNoNewerTextFollowIt(string kinds, bool? newer, bool joinable)
    {
        var order = new WorkOrder();
        var document = new object();
        var works = kinds.Split(',')
            .Select(kind => order.Accept(Enum.Parse<WorkKind>(kind), kind, document, () => []))
            .ToArray();
        var save = works.Last(work => work.Kind is WorkKind.Save or WorkKind.SaveAs);
        if (newer is { } value)
        {
            save.HasNewerText = () => value;
        }

        Assert.Equal(joinable ? save : null, order.JoinableSave(document));
        Assert.Null(order.JoinableSave(new object()));
        Assert.Equal(newer == true, order.IsWritingOlderText(document));
    }

    [Theory]
    [InlineData("followed")]
    [InlineData("earlier-shell-ended")]
    public void AShellIsComparedAgainWhenWhatItWasComparedWithChanges(string change)
    {
        var order = new WorkOrder();
        var target = Path.GetFullPath("first");
        var other = Path.GetFullPath("other");
        var earlier = order.Accept(WorkKind.Shell, "earlier", null, () => []);
        var shell = order.Accept(WorkKind.Shell, "shell", null, () => [target]);
        var asked = 0;
        shell.Inspect = (_, _) =>
        {
            asked++;
            return Task.FromResult(false);
        };
        var running = order.Accept(WorkKind.Save, "probe", new object(), () => [other]);
        _ = running.TurnAsync();
        Assert.Equal(1, asked);

        if (change == "followed")
        {
            target = Path.GetFullPath("second");
        }
        else
        {
            earlier.Dispose();
        }

        var save = order.Accept(WorkKind.Save, "save", new object(), () => [other]);
        _ = save.TurnAsync();

        Assert.Equal(2, asked);
    }

    private sealed class Request
    {
        public required Work Work { get; init; }

        public required List<string> Paths { get; init; }

        public Task<bool>? Start { get; set; }

        public bool Started { get; set; }

        public bool Stalled { get; init; }

        public bool LeftSeat { get; set; }

        public Task? Seat { get; set; }

        public Dictionary<string, TaskCompletionSource<bool>> Verdicts { get; } = new(StringComparer.Ordinal);

        public HashSet<string> Aliases { get; } = new(StringComparer.Ordinal);
    }

    private sealed class Scenario(int seed)
    {
        private static readonly string Root = Path.Combine(Path.GetTempPath(), "work-order");

        private static readonly string[] Files =
        [
            Path.Combine(Root, "a.txt"),
            Path.Combine(Root, "b.txt"),
            Path.Combine(Root, "box", "c.txt"),
            Path.Combine(Root, "box", "d.txt"),
            Path.Combine(Root, "link", "e.txt"),
        ];

        private static readonly string Box = Path.Combine(Root, "box");

        private readonly Random _random = new(seed);
        private readonly WorkOrder _order = new();
        private readonly List<Request> _requests = [];
        private readonly object[] _documents = [new(), new(), new()];

        public string? Run(int steps)
        {
            for (var step = 0; step < steps; step++)
            {
                Act();
                if (Check() is { } violation)
                {
                    return $"step {step}: {violation}";
                }
            }

            for (var turn = 0; turn < steps * 20; turn++)
            {
                var progress = false;
                foreach (var request in _requests.ToArray())
                {
                    foreach (var verdict in request.Verdicts)
                    {
                        progress |= verdict.Value.TrySetResult(request.Aliases.Contains(verdict.Key));
                    }

                    if (!request.Stalled && request.Started && request.Seat?.IsCompleted != false)
                    {
                        progress |= Advance(request);
                    }
                }

                if (Check() is { } violation)
                {
                    return $"drain: {violation}";
                }

                if (!progress)
                {
                    break;
                }
            }

            if (_requests.FirstOrDefault(request => !request.Started && !WaitsForStalled(request)) is { } stuck)
            {
                return $"stuck {stuck.Work.Kind} {stuck.Work.Sequence}";
            }

            foreach (var request in _requests.ToArray())
            {
                Finish(request);
            }

            return _order.IsIdle && _order.IsSeatFree ? null : "not empty at the end";
        }

        private void Act()
        {
            switch (_random.Next(10))
            {
                case 0 or 1 or 2:
                    Accept();
                    break;
                case 3 or 4:
                    if (Pick(request => request.Started && !request.Stalled && request.Seat?.IsCompleted != false) is { } running)
                    {
                        Advance(running);
                    }

                    break;
                case 5:
                    if (Pick(request => !request.Started) is { } waiting && _random.Next(3) == 0)
                    {
                        _order.Withdraw(waiting.Work);
                        _requests.Remove(waiting);
                    }

                    break;
                case 6 or 7:
                    if (Pick(request => request.Verdicts.Values.Any(verdict => !verdict.Task.IsCompleted)) is { } shell)
                    {
                        var verdict = shell.Verdicts.First(item => !item.Value.Task.IsCompleted);
                        verdict.Value.SetResult(shell.Aliases.Contains(verdict.Key));
                    }

                    break;
                case 8:
                    if (Pick(request => !request.Started && request.Work.Kind == WorkKind.SaveAs && request.Start is null) is { } picking)
                    {
                        var path = Files[_random.Next(Files.Length)];
                        picking.Paths.Add(path);
                        picking.Work.Add(path);
                        picking.Start = picking.Work.StartAsync();
                    }

                    break;
                default:
                    if (Pick(request => request.Started && request.Work.Kind == WorkKind.SaveAs && !request.Stalled) is { } saved)
                    {
                        _order.Supersede(saved.Work);
                        _requests.RemoveAll(request => request.Work.Superseded);
                        Finish(saved);
                    }

                    break;
            }
        }

        private Request? Pick(Func<Request, bool> predicate)
        {
            var found = _requests.Where(predicate).ToArray();
            return found.Length == 0 ? null : found[_random.Next(found.Length)];
        }

        private void Accept()
        {
            var kind = (WorkKind)_random.Next(6);
            var document = kind is WorkKind.Shell or WorkKind.Read ? null : _documents[_random.Next(_documents.Length)];
            var paths = kind switch
            {
                WorkKind.SaveAs => [],
                WorkKind.Shell => [_random.Next(3) == 0 ? Box : Files[_random.Next(Files.Length)]],
                WorkKind.Read => _random.Next(5) == 0 ? new List<string>() : [Files[_random.Next(Files.Length)]],
                _ => [Files[_random.Next(Files.Length)]],
            };
            var initial = paths.ToArray();
            var request = new Request
            {
                Work = _order.Accept(kind, "work", document, () => initial),
                Paths = paths,
                Stalled = _random.Next(15) == 0,
            };
            _requests.Add(request);
            if (kind == WorkKind.Shell)
            {
                if (_random.Next(2) == 0)
                {
                    request.Aliases.Add(Files[_random.Next(Files.Length)]);
                }

                request.Work.Inspect = (path, _) =>
                {
                    var verdict = new TaskCompletionSource<bool>();
                    request.Verdicts[path] = verdict;
                    if (_random.Next(2) == 0)
                    {
                        verdict.SetResult(request.Aliases.Contains(path));
                    }

                    return verdict.Task;
                };
            }

            if (kind != WorkKind.SaveAs)
            {
                request.Start = request.Work.StartAsync();
            }
        }

        private bool Advance(Request request)
        {
            if (request.Work.Kind == WorkKind.Shell && !request.LeftSeat)
            {
                request.Work.LeaveSeat();
                request.LeftSeat = true;
                return true;
            }

            if (request.Work.Kind == WorkKind.Shell && request.Seat is null)
            {
                request.Seat = request.Work.TakeSeatAsync();
                return true;
            }

            Finish(request);
            return true;
        }

        private void Finish(Request request)
        {
            request.Work.Dispose();
            _requests.Remove(request);
        }

        private string? Check()
        {
            var granted = _requests.Where(request => !request.Started && request.Start?.IsCompleted == true).ToArray();
            foreach (var request in granted)
            {
                request.Started = true;
            }

            foreach (var first in _requests.Where(request => request.Started))
            {
                if (_requests.FirstOrDefault(second => second != first && second.Started && Overlap(first, second))
                    is { } second)
                {
                    return $"{first.Work.Kind} {first.Work.Sequence} runs with {second.Work.Kind} {second.Work.Sequence}";
                }
            }

            foreach (var request in granted)
            {
                if (_requests.FirstOrDefault(earlier => !earlier.Started
                        && earlier.Work.Sequence < request.Work.Sequence
                        && Overlap(request, earlier)
                        && !Escapes(request, earlier)) is { } passed)
                {
                    return $"{request.Work.Kind} {request.Work.Sequence} passed {passed.Work.Kind} {passed.Work.Sequence}";
                }
            }

            var holders = _requests.Count(HoldsSeat);
            if (holders > 1)
            {
                return "two hold the seat";
            }

            foreach (var request in _requests)
            {
                var waitsForSeat = request.Seat is { IsCompleted: false };
                var waitsToStart = !request.Started && request.Start is not null;
                if ((waitsForSeat || waitsToStart)
                    && holders == 0
                    && (waitsForSeat || Blockers(request).Length == 0))
                {
                    return $"{request.Work.Kind} {request.Work.Sequence} waits for nothing";
                }
            }

            return null;
        }

        private static bool HoldsSeat(Request request)
            => request.Started && request.Work.Kind switch
            {
                WorkKind.Macro => false,
                WorkKind.Shell => !request.LeftSeat || request.Seat is { IsCompleted: true },
                _ => true,
            };

        private Request[] Blockers(Request request)
            => [.. _requests.Where(other => other != request
                && (other.Work.Sequence < request.Work.Sequence || other.Started)
                && (Overlap(request, other) && !Escapes(request, other) || Unknown(request, other)))];

        private bool WaitsForStalled(Request request, HashSet<Request>? seen = null)
        {
            seen ??= [];
            if (request.Stalled || request.Work.Kind == WorkKind.SaveAs && request.Start is null)
            {
                return true;
            }

            return seen.Add(request)
                && (Blockers(request).Any(other => WaitsForStalled(other, seen))
                    || _requests.Any(other => HoldsSeat(other) && WaitsForStalled(other, seen)));
        }

        private static bool Unknown(Request first, Request second)
            => (first.Work.Kind == WorkKind.Shell) != (second.Work.Kind == WorkKind.Shell)
                && (first.Work.Kind == WorkKind.Shell ? first : second).Verdicts.Values
                    .Any(verdict => !verdict.Task.IsCompleted);

        private static bool Escapes(Request request, Request other)
            => request.Work.Kind == WorkKind.SaveAs
                && other.Work.Kind is WorkKind.Save or WorkKind.SaveAs
                && !other.Started
                && ReferenceEquals(request.Work.Document, other.Work.Document)
                && !request.Paths.Intersect(other.Paths, StringComparer.OrdinalIgnoreCase).Any();

        private static bool Overlap(Request first, Request second)
        {
            if (first.Work.Kind == WorkKind.Shell && second.Work.Kind == WorkKind.Shell)
            {
                return true;
            }

            if (second.Work.Kind == WorkKind.Shell)
            {
                (first, second) = (second, first);
            }

            if (first.Work.Kind == WorkKind.Shell)
            {
                return second.Paths.Any(path => first.Aliases.Contains(path)
                    || first.Paths.Any(root => path == root || path.StartsWith(root + Path.DirectorySeparatorChar)));
            }

            return first.Work.Document is not null && ReferenceEquals(first.Work.Document, second.Work.Document)
                || first.Paths.Intersect(second.Paths, StringComparer.OrdinalIgnoreCase).Any();
        }
    }
}
