using Fumilume.Services;
using Fumilume.ViewModels;

namespace Fumilume.Tests;

internal sealed partial class OrderOracle
{
    private sealed record Verdict(Task<bool> Source, TaskCompletionSource<bool> Delivered, bool Held);

    private readonly Dictionary<Work, Node> _owners = [];
    private readonly List<Verdict> _verdicts = [];

    private void Attach(MainWindowViewModel model)
    {
        model.Order.Accepted = work =>
        {
            if (Current.Value is { } node)
            {
                var owner = node.Members.Count > 0
                    ? Resolve(node, Array.IndexOf(_docs, work.Document as DocumentViewModel))
                    : node;
                owner.Accepted = true;
                _owners[work] = owner;
                ObserveBlocked(work);
                ObserveDone(work, owner);
            }
        };
        model.Order.Verdict = source =>
        {
            var held = _held && Current.Value is { } && _random.NextDouble() < 0.25;
            var verdict = new Verdict(source, new TaskCompletionSource<bool>(), held);
            _verdicts.Add(verdict);
            var pump = _pump;
            _ = source.ContinueWith(_ => pump.Post(_ => { }, null), TaskScheduler.Default);
            if (held && Current.Value is { } node)
            {
                var gate = new Gate("verdict", node, -1);
                _gates.Add(gate);
                _ = AfterAsync(gate.Release.Task, verdict);
            }

            return verdict.Delivered.Task;
        };
        _pump.Deliver = DeliverVerdicts;
    }

    private async Task AfterAsync(Task released, Verdict verdict)
    {
        await released;
        var index = _verdicts.IndexOf(verdict);
        if (index >= 0)
        {
            _verdicts[index] = verdict with { Held = false };
        }

        Count("verdict-held");
    }

    private static async void ObserveDone(Work work, Node node)
    {
        await work.Done;
        node.Applied = true;
    }

    private bool HasLiveWork(Node node) => _model.Order.Works.Any(work => _owners.GetValueOrDefault(work) == node);

    private Task SaveIfUnsaved(DocumentViewModel document)
        => (Task)typeof(MainWindowViewModel)
            .GetMethod("SaveDocumentAsync", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(_model, [document, false, false, true, null])!;

    private async void ObserveBlocked(Work work)
    {
        await work.Blocked;
        Count("deferred");
    }

    private void DeliverVerdicts()
    {
        foreach (var verdict in _verdicts.Where(item => !item.Held && item.Source.IsCompleted).ToArray())
        {
            _verdicts.Remove(verdict);
            verdict.Delivered.TrySetResult(verdict.Source.Result);
        }
    }

    private bool Quiet(TimeSpan idle)
    {
        if (_verdicts.Any(item => !item.Held))
        {
            DeliverVerdicts();
            return false;
        }

        return _model.Order.Works.All(work => work.Request is not null
            || !_owners.TryGetValue(work, out var node)
            || _gates.Any(gate => gate.Node == node || gate.Node == node.Group)
            || node.Group is not null && !work.HasTurn && !work.Running);
    }

    private bool IsSuperseded(Node node) => _owners.Any(pair => pair.Value == node && pair.Key.Superseded);

    private bool IsWithdrawn(Node node)
        => node.Act != Act.Macro && _owners.Any(pair => pair.Value == node && pair.Key.Withdrawn && !pair.Key.Superseded);

    private string DescribeWorks()
        => string.Join("; ", _model.Order.Works.Select(work
            => $"{work.Sequence}:{work.Kind} n{(_owners.TryGetValue(work, out var node) ? node.Id : 0)} run={work.Running} turn={work.HasTurn} waits={(work.Request is null ? "-" : work.Waiting.ToString())}"));

    private void CheckTableEmpty()
    {
        if (!_model.Order.IsIdle || !_model.Order.IsSeatFree)
        {
            _violations.Add($"table not empty: idle={_model.Order.IsIdle} seat={_model.Order.IsSeatFree} {DescribeWorks()}");
        }
    }

    private void CheckWithdrawals()
    {
        foreach (var (work, node) in _owners)
        {
            if (work.Superseded)
            {
                Count("superseded");
                var later = _owners.Any(pair => ReferenceEquals(pair.Key.Document, work.Document)
                    && pair.Key.Kind == WorkKind.SaveAs && pair.Key.Sequence > work.Sequence && pair.Value.Wrote);
                if (work.Running || node.Wrote || !later)
                {
                    _violations.Add($"unjustified supersede of {node}: running={work.Running} wrote={node.Wrote} laterSaveAs={later}");
                }
            }
            else if (work.Withdrawn)
            {
                Count("withdrawn");
                var justified = work.Kind == WorkKind.Macro
                    ? node.Disturbed || _all.Any(other => other.Act == Act.Close && other.Id > node.Id)
                    : node.Group is { } group && group.Members.TakeWhile(member => member != node).Any(member => !member.Wrote);
                if (!justified)
                {
                    _violations.Add($"unjustified withdrawal of {node}");
                }
            }
        }

        foreach (var macro in _all.Where(node => node.Act == Act.Macro && !node.MacroRan && !node.Disturbed))
        {
            if (Open(macro.Doc) && !_all.Any(other => (other.Act == Act.Create || other.Act == Act.Close && other.Id > macro.Id)))
            {
                _violations.Add($"macro dropped without a reason {macro}");
            }
        }
    }

    private void CheckOnlyOverlappingRemain(Gate stuck)
    {
        var works = _model.Order.Works.OrderBy(work => work.Sequence).ToArray();
        var reached = works.Where(work => _owners.TryGetValue(work, out var node)
            && (node == stuck.Node || node.Group == stuck.Node)
            && (stuck.Kind == "shell") == (work.Kind == WorkKind.Shell)).ToHashSet();
        var seat = stuck.Kind is "read" or "write";
        for (var grew = true; grew;)
        {
            grew = false;
            foreach (var work in works.Where(work => !reached.Contains(work)))
            {
                if (seat && work.Kind != WorkKind.Macro
                    || reached.Any(other => (other.Sequence < work.Sequence || other.Running) && Overlapping(work, other)))
                {
                    reached.Add(work);
                    grew = true;
                }
            }
        }

        var free = works.Where(work => !reached.Contains(work) && (work.HasTurn || work.Request is not null)).ToArray();
        if (free.Length > 0 && !_gates.Any(gate => gate.Kind == "picker"))
        {
            _violations.Add($"held up by {stuck} without overlapping it: "
                + string.Join(", ", free.Select(work => _owners.TryGetValue(work, out var node) ? node.ToString() : work.Kind.ToString()))
                + " | " + DescribeWorks());
        }
    }

    private bool Overlapping(Work work, Work other)
    {
        if (work.Kind == WorkKind.Shell && other.Kind == WorkKind.Shell)
        {
            return true;
        }

        if (work.Kind == WorkKind.Shell || other.Kind == WorkKind.Shell)
        {
            var (shell, plain) = work.Kind == WorkKind.Shell ? (work, other) : (other, work);
            var targets = shell.Paths();
            return plain.Paths().Any(path => targets.Any(target => FileNameRules.IsSameOrDescendant(path, target)));
        }

        var escapes = work.Kind == WorkKind.SaveAs && other.Kind is WorkKind.Save or WorkKind.SaveAs && !other.Running;
        return !escapes && work.Document is not null && ReferenceEquals(work.Document, other.Document)
            || work.Paths().Intersect(other.Paths(), StringComparer.OrdinalIgnoreCase).Any();
    }
}
