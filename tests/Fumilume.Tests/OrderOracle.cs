using System.Collections.Concurrent;
using System.Text;
using Fumilume.Models;
using Fumilume.Services;
using Fumilume.ViewModels;

namespace Fumilume.Tests;

internal enum Act
{
    Edit,
    Write,
    Save,
    SaveAs,
    SaveAllMember,
    Reload,
    Close,
    CloseIfClean,
    Notify,
    Macro,
    Rename,
    Delete,
    Move,
    Copy,
    Create,
}

internal sealed class Node
{
    public int Id;
    public Act Act;
    public int Doc = -1;
    public int About = -1;
    public bool OverwriteRefused;
    public string Path = string.Empty;
    public string Folder = string.Empty;
    public string? Answer;
    public string Text = string.Empty;
    public UnsavedDocumentDecision Decision;
    public Node? Group;
    public List<Node> Members = [];
    public List<Node> PendingShells = [];
    public List<ShellTransfer> Transfers = [];
    public Task Task = Task.CompletedTask;
    public bool Wrote;
    public bool Applied;
    public bool ReadDone;
    public bool Reading;
    public bool MacroRan;
    public bool Picked;
    public bool Told;
    public bool Asked;
    public bool Accepted;
    public bool EditedWhileInFlight;
    public bool ReloadBroken;
    public bool ClosedByUser;
    public bool Disturbed;
    public bool PickerRefused;
    public List<int> KeptForSaveAs = [];

    public int Subject => Act == Act.Notify ? About : Doc;

    public bool IsShell => Act is Act.Rename or Act.Delete or Act.Move or Act.Copy or Act.Create;

    public bool Effected => Act is Act.Edit or Act.Write || Wrote || ReadDone || MacroRan || Applied || Task.IsCompleted;

    public override string ToString()
    {
        var name = Doc >= 0 ? $"{Act}:D{Doc}" : Act.ToString();
        var detail = Act switch
        {
            Act.SaveAs or Act.SaveAllMember or Act.Save => Answer is null ? string.Empty : "->" + Answer,
            Act.Close => $"({Decision})",
            Act.Write or Act.Notify => "(" + Path + ")",
            Act.Move or Act.Copy => $"({Path}=>{Folder})",
            Act.Rename or Act.Delete => $"({Path})",
            Act.Create => $"({Folder})",
            _ => string.Empty,
        };
        return $"#{Id} {name}{detail}";
    }
}

internal sealed class Gate(string kind, Node node, int doc)
{
    public string Kind { get; } = kind;

    public Node Node { get; } = node;

    public int Doc { get; } = doc;

    public string Path { get; set; } = string.Empty;

    public TaskCompletionSource Release { get; } = new();

    public override string ToString() => $"{Kind}@{Node.Id}";
}

internal sealed record Outcome(
    IReadOnlyList<string> Violations,
    IReadOnlyList<string> Script,
    IReadOnlyDictionary<string, int> Counts);

internal sealed partial class OrderOracle
{
    private static readonly AsyncLocal<Node?> Current = new();

    private readonly int _seed;
    private readonly bool _held;
    private readonly string _root;
    private readonly bool _backup;
    private readonly bool _confirmOverwrite;
    private readonly bool _confirmReload;
    private readonly bool _confirmExternal;
    private readonly Random _random;
    private readonly List<Gate> _gates = [];
    private readonly List<string> _script = [];
    private readonly List<string> _violations = [];
    private readonly Dictionary<string, int> _counts = [];
    private readonly DocumentFileService _disk = new();
    private readonly List<Node> _all = [];
    private readonly List<string> _log = [];
    private readonly DocumentViewModel[] _docs = new DocumentViewModel[3];
    private MainWindowViewModel _model = null!;
    private Pump _pump = null!;

    private OrderOracle(int seed, bool held, string root)
    {
        _seed = seed;
        _held = held;
        _root = root;
        var traits = new Random(seed * 31 + 7);
        _backup = traits.Next(3) == 0;
        _confirmOverwrite = traits.Next(4) != 0;
        _confirmReload = traits.Next(4) != 0;
        _confirmExternal = traits.Next(3) != 0;
        _random = new Random(seed);
    }

    private void Count(string name) => _counts[name] = _counts.GetValueOrDefault(name) + 1;

    private string Full(string relative) => Path.Combine(_root, relative);

    private string Relative(string path) => Path.GetRelativePath(_root, path);

    public static Outcome Run(HeadlessAppFixture fixture, int seed, IReadOnlyList<int>? keep = null, int steps = 0)
    {
        Outcome? result = null;
        fixture.Run(() =>
        {
            var together = Execute(seed, held: true, oracle => oracle.Drive(keep, steps));
            var violations = new List<string>(together._violations);
            if (together._final is not null && !together._incomparable)
            {
                var plan = together.Plan();
                var expected = Execute(seed, held: false, oracle => oracle.Replay(plan));
                violations.AddRange(expected._violations.Select(item => "reference: " + item));
                if (expected._final != together._final)
                {
                    violations.Add("state differs\n together:\n" + together._final + " expected:\n" + expected._final
                        + " plan: " + string.Join(", ", plan) + "\n errors together: " + string.Join(" / ", together._log)
                        + "\n errors expected: " + string.Join(" / ", expected._log));
                }
            }

            result = new Outcome(violations, together._script, together._counts);
        });
        return result!;
    }

    private string? _final;
    private bool _incomparable;

    private static OrderOracle Execute(int seed, bool held, Func<OrderOracle, Task> body)
    {
        using var storage = new TemporaryStorage();
        var root = Path.Combine(storage.Path, "r");
        var oracle = new OrderOracle(seed, held, root);
        using var pump = new Pump();
        oracle._pump = pump;
        try
        {
            pump.Run(async () =>
            {
                await oracle.SetUpAsync();
                await body(oracle);
            });
        }
        catch (Exception ex)
        {
            oracle._violations.Add("exception " + ex.GetType().Name + ": " + ex.Message + "\n" + ex.StackTrace);
        }

        return oracle;
    }

    private async Task SetUpAsync()
    {
        foreach (var folder in new[] { "work/box", "out", "dest", "trash" })
        {
            Directory.CreateDirectory(Full(folder));
        }

        File.WriteAllText(Full(@"work\box\a.txt"), "A0;");
        File.WriteAllText(Full(@"out\b.txt"), "B0;");
        File.WriteAllText(Full(@"work\box\closed.txt"), "C0;");
        var shell = new Shell(this, new FakeShellFileService(Full("trash")));
        _shell = shell;
        _model = new MainWindowViewModel(new Files(this), new Dialogs(this), new AppSettings(), shellFiles: shell);
        _model.Options.CreateBackupOnSave = _backup;
        Attach(_model);
        await _model.OpenPathsAsync([Full(@"work\box\a.txt"), Full(@"out\b.txt")]);
        _docs[0] = _model.Documents.Single(document => document.FilePath == Full(@"work\box\a.txt"));
        _docs[1] = _model.Documents.Single(document => document.FilePath == Full(@"out\b.txt"));
        _model.NewDocumentCommand.Execute(null);
        _docs[2] = (DocumentViewModel)_model.SelectedTab!;
        foreach (var blank in _model.Documents.Except(_docs).ToArray())
        {
            _model.RemoveTabCore(blank);
        }

        for (var index = 0; index < 3; index++)
        {
            _docs[index].EditorDocument.Insert(_docs[index].EditorDocument.TextLength, $"u{index};");
        }

        _model.PlayEditorStep = step =>
        {
            var document = (DocumentViewModel)_model.SelectedTab!;
            document.EditorDocument.Insert(document.EditorDocument.TextLength, step.Text);
            if (Current.Value is { } node)
            {
                node.MacroRan = true;
            }
        };
        _model.PropertyChanged += (_, change) =>
        {
            if (change.PropertyName == nameof(MainWindowViewModel.SelectedTab) && _model.SelectedTab is { } selected)
            {
                DisturbMacros(Array.IndexOf(_docs, selected as DocumentViewModel));
            }
        };
        _model.Tabs.CollectionChanged += (_, change) =>
        {
            if (change.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Remove
                && Current.Value is { } node
                && change.OldItems![0] is DocumentViewModel gone
                && Array.IndexOf(_docs, gone) is var index and >= 0)
            {
                _removers[index] = node;
            }
        };
    }

    private Shell _shell = null!;
    private readonly Node?[] _removers = new Node?[3];

    private bool Open(int doc) => _model.Tabs.Contains(_docs[doc]);

    private readonly List<Node> _plan = [];
    private int _next;

    private Node NewNode(Act act, int doc = -1)
    {
        var node = new Node { Id = ++_next, Act = act, Doc = doc };
        node.PendingShells = [.. _plan.Where(item => item.IsShell && !item.Applied && !item.Task.IsCompleted)];
        return node;
    }

    private async Task<bool> SettleAsync()
    {
        var settled = await _pump.SettleAsync(Quiet);
        if (!settled)
        {
            _violations.Add("did not settle: " + string.Join(", ", _gates) + " | " + DescribeWorks());
        }

        foreach (var node in _all.Where(node => node.Act is Act.Save or Act.SaveAllMember && !node.Wrote && !node.Picked
            && node.Accepted && !HasLiveWork(node) && _gates.Any(gate => gate.Kind == "picker" && gate.Doc == node.Doc)))
        {
            node.PickerRefused = true;
        }

        return settled;
    }

    private async Task<string> ReleaseAsync(Gate gate)
    {
        _gates.Remove(gate);
        if (gate.Kind is "write")
        {
            gate.Node.Disturbed = true;
        }

        gate.Release.TrySetResult();
        await SettleAsync();
        return gate.ToString();
    }

    private async Task Drive(IReadOnlyList<int>? keep, int steps)
    {
        var count = steps > 0 ? steps : 5 + _random.Next(12);
        for (var index = 0; index < count && _violations.Count == 0; index++)
        {
            var state = new Random(_seed * 1009 + index);
            if (keep is null || keep.Contains(index))
            {
                await StepAsync(state, index);
            }
        }

        var random = new Random(_seed * 77 + 5);
        var stuckable = _gates.Where(gate => gate.Kind is "shell" or "write" or "read").ToArray();
        if (stuckable.Length > 0 && random.Next(2) == 0 && _violations.Count == 0)
        {
            var stuck = stuckable[random.Next(stuckable.Length)];
            _script.Add($"hold {stuck} and release the rest");
            for (var round = 0; round < 200 && _gates.Any(gate => gate != stuck); round++)
            {
                await ReleaseAsync(_gates.First(gate => gate != stuck));
            }

            CheckOnlyOverlappingRemain(stuck);
            Count("held-one-to-the-end");
        }

        for (var round = 0; round < 300 && _gates.Count > 0 && _violations.Count == 0; round++)
        {
            await ReleaseAsync(_gates[random.Next(_gates.Count)]);
        }

        if (_violations.Count == 0)
        {
            var unfinished = _all.Where(node => !node.Task.IsCompleted).ToArray();
            if (unfinished.Length > 0)
            {
                _violations.Add("never finished: " + string.Join(", ", unfinished.Select(node => node.ToString())) + " | " + DescribeWorks());
                return;
            }

            CheckTableEmpty();
            CheckWithdrawals();
            _final = Snapshot();
        }
    }

    private async Task StepAsync(Random random, int index)
    {
        var picking = _gates.Any(gate => gate.Kind == "picker");
        var roll = random.Next(100);
        if (_gates.Count > 0 && roll < (picking ? 80 : 30))
        {
            var released = await ReleaseAsync(_gates[random.Next(_gates.Count)]);
            _script.Add($"{index}: release {released}");
            return;
        }

        var doc = random.Next(3);
        if (picking)
        {
            await ExternalAsync(random, doc, index);
            return;
        }

        if (!Open(doc))
        {
            doc = Enumerable.Range(0, 3).Where(Open).DefaultIfEmpty(-1).First();
            if (doc < 0)
            {
                return;
            }
        }

        var document = _docs[doc];
        switch (random.Next(24))
        {
            case 22:
                await RequestAsync(random.Next(2) == 0 ? Act.Save : Act.SaveAs, doc, random, index);
                if (Open(doc) && _docs[doc].FilePath is { } own && !_gates.Any(gate => gate.Kind == "picker"))
                {
                    await ShellAsync(random.Next(2) == 0 ? Act.Delete : Act.Rename, random, index, Relative(own));
                }

                break;
            case 23:
                await ShellAsync(random.Next(2) == 0 ? Act.Rename : Act.Move, random, index);
                if (Open(doc) && _docs[doc].FilePath is { } held && !_gates.Any(gate => gate.Kind == "picker"))
                {
                    await ShellAsync(random.Next(2) == 0 ? Act.Delete : Act.Rename, random, index, Relative(held));
                    if (Open(doc))
                    {
                        await RequestAsync(random.Next(2) == 0 ? Act.Save : Act.Reload, doc, random, index);
                    }
                }

                break;
            case 20:
                await RequestAsync(Act.Save, doc, random, index);
                if (Open(doc) && !_gates.Any(gate => gate.Kind == "picker"))
                {
                    await RequestAsync(Act.SaveAs, doc, random, index);
                }

                break;
            case 21:
                await ShellAsync(random.Next(2) == 0 ? Act.Rename : Act.Move, random, index);
                if (Open(doc) && !_gates.Any(gate => gate.Kind == "picker"))
                {
                    await RequestAsync(random.Next(2) == 0 ? Act.Save : Act.Macro, doc, random, index);
                }

                break;
            case 0 or 1:
                Edit(doc, index);
                break;
            case 2 or 3:
                await RequestAsync(Act.Save, doc, random, index);
                break;
            case 4 or 5 or 6:
                await RequestAsync(Act.SaveAs, doc, random, index);
                break;
            case 7:
                await SaveAllAsync(random, index);
                break;
            case 8:
                await RequestAsync(Act.Close, doc, random, index);
                break;
            case 9:
                await RequestAsync(Act.Reload, doc, random, index);

                break;
            case 10:
                await RequestAsync(Act.Macro, doc, random, index);
                break;
            case 11:
                await ExternalAsync(random, doc, index);
                break;
            case 12 or 13:
                await ShellAsync(Act.Rename, random, index);
                break;
            case 14:
                await ShellAsync(Act.Delete, random, index);
                break;
            case 15 or 16:
                await ShellAsync(Act.Move, random, index);
                break;
            case 17:
                await ShellAsync(Act.Copy, random, index);
                break;
            case 18:
                await ShellAsync(Act.Create, random, index);
                break;
            default:
                if (random.Next(2) == 0 && _all.Any(node => node.Act == Act.Macro && !node.Task.IsCompleted))
                {
                    _script.Add($"{index}: stop macro");
                    DisturbMacros(-1);
                    _model.StopMacro();
                    await SettleAsync();
                }
                else
                {
                    Edit(doc, index);
                }

                break;
        }
    }

    private void Exclude(string reason)
    {
        _incomparable = true;
        Count(reason);
    }

    private void Edit(int doc, int index)
    {
        if (_all.Any(other => other.Act == Act.Delete && !other.Applied && !other.Task.IsCompleted))
        {
            Exclude("edited-while-a-delete-was-pending");
        }

        var node = NewNode(Act.Edit, doc);
        node.Text = $"e{index};";
        _script.Add($"{index}: edit D{doc}");
        var document = _docs[doc];
        foreach (var other in _all.Where(other => !other.Task.IsCompleted && other.Doc == doc))
        {
            if (other.Act == Act.Reload && other.Reading && !other.ReadDone)
            {
                other.ReloadBroken = true;
            }

            if (other.Act is Act.Close or Act.SaveAs && other.Wrote)
            {
                other.EditedWhileInFlight = true;
            }
        }

        document.EditorDocument.Insert(document.EditorDocument.TextLength, node.Text);
        InsertByTime(node, doc, document.FilePath);
    }

    private bool Related(Node other, int doc, string? path)
        => !other.IsShell
            ? other.Doc >= 0 && other.Doc == doc || other.Act == Act.Notify && path is not null && Full(other.Path) == path
            : path is not null && other.Path.Length > 0
                && Rebase(Full(other.Path), other, _all.ToDictionary(item => item.Id * 100 + item.Doc)
                    .Where(pair => pair.Value.IsShell).ToDictionary(pair => pair.Value.Id, pair => pair.Value)) is { } pointed
                && FileNameRules.IsSameOrDescendant(path, pointed);

    private void InsertByTime(Node node, int doc, string? path)
    {
        var at = _plan.FindIndex(other => !other.Effected && Related(other, doc, path));
        _plan.Insert(at < 0 ? _plan.Count : at, node);
    }

    private async Task ExternalAsync(Random random, int doc, int index)
    {
        if (!Open(doc) || _docs[doc].FilePath is not { } path || !File.Exists(path))
        {
            return;
        }

        if (_gates.Any(gate => gate.Kind == "write" && (gate.Path == path || gate.Doc == doc)))
        {
            return;
        }

        if (_all.Any(other => other.Doc == doc && !other.IsShell && !other.Task.IsCompleted
                && other.Act is not (Act.Edit or Act.Write or Act.Notify or Act.SaveAs)))
        {
            Exclude("written-outside-while-the-document-had-a-request");
        }

        var node = NewNode(Act.Write);
        node.Path = Relative(path);
        node.Text = $"x{index};";
        _script.Add($"{index}: external write {node.Path} (D{doc})");
        File.WriteAllText(path, node.Text);
        InsertByTime(node, doc, path);
        var notify = NewNode(Act.Notify);
        notify.Path = node.Path;
        notify.About = doc;
        _plan.Add(notify);
        await StartAsync(notify, () => _model.ProcessExternalFileChangeAsync(path));
    }

    private async Task StartAsync(Node node, Func<Task> start)
    {
        _all.Add(node);
        Current.Value = node;
        try
        {
            node.Task = start();
        }
        finally
        {
            Current.Value = null;
        }

        await SettleAsync();
    }

    private static readonly string[] Targets =
        [@"out\s1.txt", @"work\box\s2.txt", @"out\r-b.txt", @"work\box\made.txt", @"dest\s3.txt"];

    private string? PickTarget(Random random, int doc)
    {
        var roll = random.Next(100);
        if (roll < 12)
        {
            return null;
        }

        var other = _docs[(doc + 1 + random.Next(2)) % 3].FilePath;
        if (roll < 22 && other is not null)
        {
            return Relative(other);
        }

        if (roll < 32 && _docs[doc].FilePath is { } own)
        {
            return Relative(own);
        }

        return Targets[random.Next(Targets.Length)];
    }

    private void DisturbMacros(int selected)
    {
        foreach (var macro in _all.Where(node => node.Act == Act.Macro && !node.Task.IsCompleted && node.Doc != selected))
        {
            macro.Disturbed = true;
        }
    }

    private async Task RequestAsync(Act act, int doc, Random random, int index)
    {
        var document = _docs[doc];
        if (act == Act.Close && _all.Any(other => other.Act == Act.Close && other.Doc == doc && !other.Task.IsCompleted))
        {
            return;
        }

        if (act == Act.Reload && (document.FilePath is null || _model.ReloadCommand.IsRunning))
        {
            return;
        }

        if (act == Act.Macro && _all.Any(other => other.Act == Act.Macro && !other.Task.IsCompleted))
        {
            return;
        }

        var node = NewNode(act, doc);
        node.Answer = PickTarget(random, doc);
        node.Decision = random.Next(10) switch
        {
            < 7 => UnsavedDocumentDecision.Save,
            < 8 => UnsavedDocumentDecision.Cancel,
            _ => UnsavedDocumentDecision.Discard,
        };
        _script.Add($"{index}: {act} D{doc}" + (act is Act.SaveAs or Act.Save or Act.Close ? $" answer={node.Answer ?? "cancel"}" : string.Empty)
            + (act == Act.Close ? " " + node.Decision : string.Empty));
        node.Text = $"m{index};";
        _model.SelectedTab = document;
        DisturbMacros(act == Act.Close ? -1 : doc);
        _plan.Add(node);
        var joinable = act == Act.Save && _model.Order.JoinableSave(document) is not null;
        await StartAsync(node, () => Begin(node, document));
        if (joinable && !node.Accepted)
        {
            _plan.Remove(node);
            Count("joined-save");
        }

        if (act == Act.Close && !Open(doc) && _removers[doc] == node)
        {
            node.ClosedByUser = true;
        }
    }

    private Task Begin(Node node, DocumentViewModel document) => node.Act switch
    {
        Act.Save => _model.SaveCommand.ExecuteAsync(null),
        Act.SaveAs => _model.SaveAsCommand.ExecuteAsync(null),
        Act.Reload => _model.ReloadCommand.ExecuteAsync(null),
        Act.Close => _model.CloseTabCommand.ExecuteAsync(document),
        _ => _model.RunSavedMacroCommand.ExecuteAsync(new KeyboardMacro
        {
            Name = "m",
            Steps = [new MacroStep { Kind = MacroStepKind.InsertText, Text = node.Text }],
        }),
    };

    private async Task SaveAllAsync(Random random, int index)
    {
        if (!_model.SaveAllCommand.CanExecute(null))
        {
            return;
        }

        var group = NewNode(Act.SaveAllMember);
        foreach (var document in _model.Documents.Where(document => document.IsModified))
        {
            var doc = Array.IndexOf(_docs, document);
            if (doc < 0)
            {
                continue;
            }

            if (_model.Order.JoinableSave(document) is not null)
            {
                Count("joined-save");
                continue;
            }

            var member = NewNode(Act.SaveAllMember, doc);
            member.Group = group;
            member.Answer = PickTarget(random, doc);
            group.Members.Add(member);
        }

        _script.Add($"{index}: save all " + string.Join(' ', group.Members.Select(member => $"D{member.Doc}")));
        _plan.AddRange(group.Members);
        _all.AddRange(group.Members);
        Current.Value = group;
        try
        {
            group.Task = _model.SaveAllCommand.ExecuteAsync(null);
        }
        finally
        {
            Current.Value = null;
        }

        foreach (var member in group.Members)
        {
            member.Task = group.Task;
        }

        await SettleAsync();
    }

    private Node Resolve(Node node, int doc)
        => node.Members.Count == 0 ? node : node.Members.FirstOrDefault(member => member.Doc == doc) ?? node;

    private async Task ShellAsync(Act act, Random random, int index, string? aimed = null)
    {
        var node = NewNode(act);
        var files = Enumerable.Range(0, 3)
            .Where(item => Open(item) && _docs[item].FilePath is not null)
            .Select(item => Relative(_docs[item].FilePath!))
            .Concat([@"work\box", @"work\box", @"work\box\closed.txt", Targets[random.Next(Targets.Length)]])
            .ToArray();
        node.Path = act == Act.Create ? string.Empty : files[random.Next(files.Length)];
        node.Path = aimed ?? node.Path;
        if (act is Act.Move or Act.Copy)
        {
            node.Folder = new[] { "dest", "out", @"work\box", "work" }[random.Next(4)];
        }
        else if (act == Act.Create)
        {
            node.Folder = new[] { "out", @"work\box" }[random.Next(2)];
        }

        var pointed = Full(act == Act.Create ? node.Folder : node.Path);
        if (!File.Exists(pointed) && !Directory.Exists(pointed)
            || node.Folder.Length > 0 && !Directory.Exists(Full(node.Folder)))
        {
            return;
        }

        _script.Add($"{index}: {node}");
        DisturbMacros(-2);
        _plan.Add(node);
        await StartAsync(node, () => BeginShell(node, node.Path.Length > 0 ? Full(node.Path) : string.Empty,
            node.Folder.Length > 0 ? Full(node.Folder) : string.Empty));
    }

    private Task BeginShell(Node node, string path, string folder)
    {
        switch (node.Act)
        {
            case Act.Rename:
                return _model.RenamePathAsync(path);
            case Act.Delete:
                return _model.DeletePathAsync(path);
            case Act.Create:
                return _model.CreateItemAsync(folder, isFolder: false);
            default:
                _ = _shell.Inner.SetFileClipboardAsync([path], node.Act == Act.Move);
                return _model.PasteIntoFolderAsync(folder);
        }
    }

    private List<Node> Plan()
    {
        var plan = new List<Node>();
        foreach (var node in _plan)
        {
            if (node.Act == Act.Close)
            {
                if (node.Asked && node.Decision == UnsavedDocumentDecision.Cancel)
                {
                    continue;
                }

                if (IsSuperseded(node))
                {
                    continue;
                }

                plan.Add(node);
                continue;
            }

            if (IsSuperseded(node) || IsWithdrawn(node))
            {
                continue;
            }

            if (node.IsShell && !node.Accepted)
            {
                Count("duplicate-operation-refused");
                continue;
            }

            if (node.Act is Act.Save or Act.SaveAs or Act.SaveAllMember or Act.Reload
                && !node.Wrote && !node.ReadDone && !Open(node.Doc) && _removers[node.Doc] is { ClosedByUser: true })
            {
                Count("tab-gone");
                continue;
            }

            if (node.ReloadBroken)
            {
                Count("reload-broken-by-edit");
                continue;
            }

            if (node.PickerRefused)
            {
                Count("refused-while-picking");
                continue;
            }

            if (node.OverwriteRefused)
            {
                Count("refused-to-overwrite-an-appeared-file");
                continue;
            }

            if (node.Act == Act.Macro && !node.MacroRan)
            {
                Count("macro-aborted");
                continue;
            }

            plan.Add(node);
        }

        foreach (var close in _plan.Where(node => node.Act == Act.Close && IsSuperseded(node)))
        {
            var saveAs = plan.FindIndex(node => node.Act == Act.SaveAs && node.Doc == close.Doc && node.Id > close.Id && node.Wrote);
            if (saveAs >= 0 && plan[saveAs].EditedWhileInFlight)
            {
                continue;
            }

            plan.Insert(saveAs + 1, new Node { Id = close.Id, Act = Act.CloseIfClean, Doc = close.Doc });
        }

        return plan;
    }

    private void OnWrote(Node node, string path)
    {
        if (_held && Path.GetFileName(path) == "made.txt"
            && _all.Any(other => other.Act == Act.Create && other.Id < node.Id && !other.Task.IsCompleted))
        {
            _incomparable = true;
            Count("saved-over-a-created-file-before-it-opened");
        }

        node.Wrote = true;
        if (_plan.Take(_plan.IndexOf(node)).Any(other => !other.Effected))
        {
            Count("overtook");
        }

        if (node.Picked)
        {
            bool Waits(Node other) => !other.Effected
                || other.Id > node.Id && other.Subject == node.Doc && (other.ReadDone || other.MacroRan || other.Wrote);
            var waiting = _plan.Where(other => other != node && Waits(other)).ToArray();
            var done = _plan.Where(other => other != node && !Waits(other)).ToArray();
            _plan.Clear();
            _plan.AddRange(done);
            _plan.Add(node);
            _plan.AddRange(waiting);
        }
    }

    private async Task Replay(List<Node> plan)
    {
        var ran = new Dictionary<int, Node>();
        foreach (var node in plan)
        {
            var document = node.Doc >= 0 ? _docs[node.Doc] : null;
            var copy = new Node
            {
                Id = node.Id,
                Act = node.Act,
                Doc = node.Doc,
                Path = node.Path,
                Folder = node.Folder,
                Answer = node.Answer,
                Decision = node.Decision,
                Text = node.Text,
            };
            ran[node.Id] = copy;
            if (document is not null && !Open(node.Doc))
            {
                continue;
            }

            Current.Value = copy;
            Task task = Task.CompletedTask;
            switch (node.Act)
            {
                case Act.Edit:
                    document!.EditorDocument.Insert(document.EditorDocument.TextLength, node.Text);
                    break;
                case Act.Write:
                    Directory.CreateDirectory(Path.GetDirectoryName(Full(node.Path))!);
                    File.WriteAllText(Full(node.Path), node.Text);
                    break;
                case Act.Notify:
                    task = _model.ProcessExternalFileChangeAsync(Full(node.Path));
                    break;
                case Act.SaveAllMember:
                    task = SaveIfUnsaved(document!);
                    break;
                case Act.CloseIfClean:
                    if (!document!.IsModified)
                    {
                        task = _model.CloseTabCommand.ExecuteAsync(document);
                    }

                    break;
                case Act.Close when node.EditedWhileInFlight:
                    task = SaveIfUnsaved(document!);
                    break;
                case Act.Save or Act.SaveAs or Act.Reload or Act.Close or Act.Macro:
                    _model.SelectedTab = document;
                    if (node.Act != Act.Reload || document!.FilePath is not null)
                    {
                        task = Begin(copy, document!);
                    }

                    break;
                default:
                    var path = Rebase(node.Path.Length > 0 ? Full(node.Path) : string.Empty, node, ran);
                    var folder = Rebase(node.Folder.Length > 0 ? Full(node.Folder) : string.Empty, node, ran);
                    if (path is not null && folder is not null)
                    {
                        var kept = node.KeptForSaveAs
                            .Select(doc => _model.Order.Accept(WorkKind.SaveAs, "kept", _docs[doc], () => []))
                            .ToArray();
                        if (kept.Length > 0)
                        {
                            Count("kept-for-a-pending-save-as");
                        }

                        task = BeginShell(copy, path, folder);
                        if (!await _pump.FinishAsync(task))
                        {
                            _violations.Add($"reference stalled at {node} | {DescribeWorks()}");
                            return;
                        }

                        Array.ForEach(kept, work => work.Dispose());
                    }

                    break;
            }

            Current.Value = null;
            if (!await _pump.FinishAsync(task))
            {
                _violations.Add($"reference stalled at {node} | {DescribeWorks()}");
                return;
            }
        }

        CheckTableEmpty();
        _final = Snapshot();
    }

    private string? Rebase(string path, Node node, Dictionary<int, Node> ran)
    {
        if (path.Length == 0)
        {
            return path;
        }

        foreach (var shell in node.PendingShells)
        {
            if (!ran.TryGetValue(shell.Id, out var done) || done.Act == Act.Copy)
            {
                continue;
            }

            foreach (var transfer in done.Transfers)
            {
                if (transfer.Source != transfer.Destination && FileNameRules.IsSameOrDescendant(path, transfer.Source))
                {
                    return null;
                }
            }
        }

        return path;
    }

    private string Snapshot()
    {
        var text = new StringBuilder();
        foreach (var folder in new[] { "work", "out", "dest", "trash" })
        {
            foreach (var path in Directory.EnumerateFileSystemEntries(Full(folder), "*", SearchOption.AllDirectories)
                .Order(StringComparer.Ordinal))
            {
                text.Append("  ").Append(Relative(path));
                if (File.Exists(path))
                {
                    text.Append('=').Append(File.ReadAllText(path));
                }

                text.Append('\n');
            }
        }

        foreach (var tab in _model.Tabs)
        {
            var document = tab as DocumentViewModel;
            var which = document is null ? -1 : Array.IndexOf(_docs, document);
            text.Append("  tab D").Append(which).Append(' ')
                .Append(document?.FilePath is { } path ? Relative(path) : which >= 0 ? "untitled" : "new")
                .Append(" modified=").Append(document?.IsModified)
                .Append(" text=").Append(document?.Text)
                .Append('\n');
        }

        return text.ToString();
    }

    private sealed class Pump : SynchronizationContext, IDisposable
    {
        private readonly BlockingCollection<(SendOrPostCallback Callback, object? State)> _queue = [];

        public override void Post(SendOrPostCallback d, object? state) => _queue.Add((d, state));

        public void Dispose()
        {
        }

        public void Run(Func<Task> body)
        {
            var previous = Current;
            SetSynchronizationContext(this);
            try
            {
                var task = body();
                var waited = System.Diagnostics.Stopwatch.StartNew();
                while (!task.IsCompleted)
                {
                    if (_queue.TryTake(out var work, 100))
                    {
                        work.Callback(work.State);
                    }
                    else if (waited.Elapsed > TimeSpan.FromSeconds(30))
                    {
                        throw new TimeoutException("the driver did not finish");
                    }
                }

                task.GetAwaiter().GetResult();
            }
            finally
            {
                SetSynchronizationContext(previous);
            }
        }

        private void Drain()
        {
            var flow = ExecutionContext.Capture()!;
            while (_queue.TryTake(out var work))
            {
                ExecutionContext.Run(flow, _ => work.Callback(work.State), null);
            }
        }

        public Task<bool> SettleAsync(Func<TimeSpan, bool> quiet)
        {
            var waited = System.Diagnostics.Stopwatch.StartNew();
            var idle = System.Diagnostics.Stopwatch.StartNew();
            while (waited.Elapsed < TimeSpan.FromSeconds(8))
            {
                if (_queue.Count > 0)
                {
                    Drain();
                    idle.Restart();
                }

                if (_queue.Count == 0 && quiet(idle.Elapsed) && _queue.Count == 0)
                {
                    return Task.FromResult(true);
                }

                if (_queue.TryTake(out var work, 1))
                {
                    work.Callback(work.State);
                    idle.Restart();
                }
            }

            return Task.FromResult(false);
        }

        public Task<bool> FinishAsync(Task task)
        {
            var waited = System.Diagnostics.Stopwatch.StartNew();
            while (!task.IsCompleted)
            {
                Deliver?.Invoke();
                if (_queue.TryTake(out var work, 1))
                {
                    work.Callback(work.State);
                }
                else if (waited.Elapsed > TimeSpan.FromSeconds(8))
                {
                    return Task.FromResult(false);
                }
            }

            Drain();
            task.GetAwaiter().GetResult();
            return Task.FromResult(true);
        }

        public Action? Deliver { get; set; }
    }

    private Task Hold(string kind, double chance, string path = "")
    {
        if (!_held || Current.Value is not { } node || _random.NextDouble() >= chance)
        {
            return Task.CompletedTask;
        }

        var doc = node.Members.Count > 0 ? -1 : node.Doc;
        var gate = new Gate(kind, node, doc) { Path = path };
        _gates.Add(gate);
        return gate.Release.Task;
    }

    private sealed class Files(OrderOracle owner) : IDocumentFileService
    {
        private static T Blocking<T>(Func<Task<T>> run) => Task.Run(run).GetAwaiter().GetResult();

        private Node? Node(string? text = null)
        {
            var node = OrderOracle.Current.Value;
            if (node is null || node.Members.Count == 0 || text is null)
            {
                return node;
            }

            return node.Members.FirstOrDefault(member => owner._docs[member.Doc].Text == text) ?? node;
        }

        public async Task<TextDocumentContent> ReadAsync(string path, CancellationToken cancellationToken = default)
        {
            var node = Node();
            if (node is not null)
            {
                node.Reading = true;
            }

            await owner.Hold("read", 0.6, path);
            var content = Blocking(() => owner._disk.ReadAsync(path));
            if (node is not null)
            {
                node.ReadDone = true;
            }

            return content;
        }

        public async Task<TextDocumentContent> WriteStampedAsync(
            string path, TextDocumentContent content, bool createBackup = false, CancellationToken cancellationToken = default)
        {
            var node = Node(content.Text);
            if (node is not null)
            {
                owner.OnWrote(node, path);
            }

            await owner.Hold("write", 0.6, path);
            return Blocking(() => owner._disk.WriteStampedAsync(path, content, createBackup));
        }

        public Task WriteAsync(
            string path, TextDocumentContent content, bool createBackup = false, CancellationToken cancellationToken = default)
            => WriteStampedAsync(path, content, createBackup, cancellationToken);

        public Task<bool> DiskDiffersAsync(
            string path, string? diskHash, DiskStamp? recorded, CancellationToken cancellationToken = default)
            => Task.FromResult(Blocking(() => owner._disk.DiskDiffersAsync(path, diskHash, recorded)));

        public Task<ShellPathCheck> CheckShellPathsAsync(IReadOnlyList<string> paths)
            => Task.FromResult(ShellPathCheck.Of(paths));

        public Task<string?> FindContainingAsync(string path, IReadOnlyList<string> folders)
            => Task.FromResult(folders.FirstOrDefault(
                folder => Directory.Exists(folder) && FileIdentity.IsSameOrInside(path, folder)));

        public Task<IReadOnlyList<string>> BackupPathsAsync(string path)
            => Task.FromResult<IReadOnlyList<string>>([path + ".bak"]);

        public Task<PathResolution> ResolvePathAsync(string path) => Task.FromResult(FileNameRules.Resolve(path));
    }

    private sealed class Dialogs(OrderOracle owner) : IEditorDialogService
    {
        public Task<IReadOnlyList<string>> PickOpenPathsAsync() => Task.FromResult<IReadOnlyList<string>>([]);

        public async Task<string?> PickSavePathAsync(string suggestedFileName)
        {
            var node = OrderOracle.Current.Value!;
            if (node.Members.Count > 0)
            {
                node = owner.Resolve(node, Array.FindIndex(owner._docs, item => item.DisplayName == suggestedFileName));
            }

            node.Picked = true;
            if (owner._held)
            {
                var gate = new Gate("picker", node, node.Doc);
                owner._gates.Add(gate);
                await gate.Release.Task;
            }

            node.Told = true;
            return node.Answer is null ? null : owner.Full(node.Answer);
        }

        public Task<UnsavedDocumentDecision> ConfirmUnsavedAsync(string documentName)
        {
            var node = OrderOracle.Current.Value!;
            node.Asked = true;
            return Task.FromResult(node.Decision);
        }

        public Task<bool> ConfirmAsync(string title, string message)
        {
            if (title == "同じ名前のファイルがあります" && !owner._confirmOverwrite && Current.Value is { } node)
            {
                (node.Members.FirstOrDefault(member => member.Picked && !member.Wrote) ?? node).OverwriteRefused = true;
            }

            return Task.FromResult(message.Contains("上書きして保存", StringComparison.Ordinal) ? owner._confirmOverwrite
                : title.Contains("開き直す", StringComparison.Ordinal) ? owner._confirmReload
                : owner._confirmExternal);
        }

        public Task ShowErrorAsync(string title, string message)
        {
            var node = OrderOracle.Current.Value;
            owner._log.Add($"#{node?.Id} {title}");
            if (title == "保存先は既に開かれています")
            {
                owner.DisturbMacros(Array.IndexOf(owner._docs, owner._model.SelectedTab as DocumentViewModel));
            }

            if (owner._held && node is { IsShell: true } && node.Transfers.Count == 0
                && owner._model.Documents.Any(document => document.FilePath is { } path && !File.Exists(path)
                    && owner._model.Order.HasPending(document, WorkKind.SaveAs)))
            {
                owner._incomparable = true;
                owner.Count("refused-for-a-name-a-pending-save-as-still-holds");
            }

            if (node is { IsShell: true } && node.Transfers.Count == 0 && node.Asked)
            {
                owner.Count("shell-refused-after-input");
            }

            return Task.CompletedTask;
        }

        public Task<int?> PickLineNumberAsync(int currentLine, int maximumLine) => Task.FromResult<int?>(null);

        public Task<GrepQuery?> PickGrepQueryAsync(GrepQuery initial) => Task.FromResult<GrepQuery?>(null);

        public Task<string?> PromptTextAsync(string title, string message, string initialText)
        {
            if (OrderOracle.Current.Value is { } node)
            {
                node.Asked = true;
            }

            return Task.FromResult<string?>(title == "名前の変更" ? "r-" + initialText : "made.txt");
        }

        public Task CheckForUpdatesAsync(bool manually) => Task.CompletedTask;
    }

    private sealed class Shell(OrderOracle owner, FakeShellFileService inner) : IShellFileService
    {
        public FakeShellFileService Inner => inner;

        private async Task<ShellOperationResult> Record(Func<Task<ShellOperationResult>> run)
        {
            var node = OrderOracle.Current.Value;
            await owner.Hold("shell", 0.85);
            var result = await run();
            if (node is not null)
            {
                node.Transfers.AddRange(result.Completed);
                node.Applied = true;
                if (owner._all.Any(other => other.Id < node.Id && !other.Told && !other.Wrote && !other.Task.IsCompleted
                        && (other.Act == Act.SaveAs
                            || other.Act is Act.Save or Act.SaveAllMember or Act.Close && other.Doc >= 0
                                && owner._docs[other.Doc].FilePath is null)))
                {
                    owner.Exclude("shell-applied-before-an-earlier-target-was-told");
                }

                node.KeptForSaveAs = [.. Enumerable.Range(0, 3)
                    .Where(doc => owner._model.Order.HasPending(owner._docs[doc], WorkKind.SaveAs))];
                if (owner._plan.TakeWhile(item => item.Id != node.Id).Any(item => !item.Effected))
                {
                    owner.Count("shell-overtook");
                }
            }

            return result;
        }

        public bool CanShowProperties => false;

        public Task<ShellOperationResult> RenameAsync(string path, string newName)
            => Record(() => inner.RenameAsync(path, newName));

        public Task<ShellOperationResult> MoveToTrashAsync(IReadOnlyList<string> paths)
            => Record(() => inner.MoveToTrashAsync(paths));

        public Task<ShellOperationResult> TransferAsync(
            IReadOnlyList<string> sources, string destinationFolder, bool move, bool renameOnCollision)
            => Record(() => inner.TransferAsync(sources, destinationFolder, move, renameOnCollision));

        public Task<ShellOperationResult> CreateFileAsync(string path) => Record(() => inner.CreateFileAsync(path));

        public Task<ShellOperationResult> CreateFolderAsync(string path) => Record(() => inner.CreateFolderAsync(path));

        public Task<bool> SetFileClipboardAsync(IReadOnlyList<string> paths, bool isCut)
            => inner.SetFileClipboardAsync(paths, isCut);

        public long ClipboardSequence => inner.ClipboardSequence;

        public Task<FileClipboardContent?> GetFileClipboardAsync() => inner.GetFileClipboardAsync();

        public Task<bool> HasFileClipboardAsync() => inner.HasFileClipboardAsync();

        public Task<bool> ClearFileClipboardIfUnchangedAsync(long token) => inner.ClearFileClipboardIfUnchangedAsync(token);

        public ShellOperationResult Reveal(string path) => inner.Reveal(path);

        public ShellOperationResult OpenFolder(string folder) => inner.OpenFolder(folder);

        public ShellOperationResult OpenTerminal(string folder) => inner.OpenTerminal(folder);

        public ShellOperationResult ShowProperties(string path) => inner.ShowProperties(path);
    }
}
