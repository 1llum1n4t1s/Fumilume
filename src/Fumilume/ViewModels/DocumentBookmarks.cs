using System.Numerics;
using System.Runtime.InteropServices;
using AvaloniaEdit.Document;

namespace Fumilume.ViewModels;

public sealed class DocumentBookmarks
{
    private readonly TextDocument _document;
    private readonly List<int> _lines = [];
    private int[]? _snapshot;
    private LineSpan _pending;
    private LineRules? _rules;
    private bool _notify;
    private bool _deferred;

    public DocumentBookmarks(TextDocument document)
    {
        _document = document;
        _document.Changing += OnDocumentChanging;
        _document.Changed += OnDocumentChanged;
        _document.UpdateFinished += OnUpdateFinished;
    }

    public event EventHandler? Changed;

    public IReadOnlyList<int> Lines => _snapshot ??= [.. _lines];

    public bool Toggle(int lineNumber)
    {
        var line = Math.Clamp(lineNumber, 1, _document.LineCount);
        var index = _lines.BinarySearch(line);
        if (index >= 0)
        {
            _lines.RemoveAt(index);
        }
        else
        {
            _lines.Insert(~index, line);
        }

        Publish();
        return index < 0;
    }

    public void Clear()
    {
        if (_lines.Count == 0)
        {
            return;
        }

        _lines.Clear();
        Publish();
    }

    public void Restore(IEnumerable<int> lines)
    {
        var wanted = lines.Select(line => Math.Clamp(line, 1, _document.LineCount)).Distinct().Order().ToArray();
        _lines.Clear();
        _lines.AddRange(wanted);
        Publish();
    }

    public int MarkMatching(Func<string, bool> predicate)
    {
        var added = new List<int>();
        for (var number = 1; number <= _document.LineCount; number++)
        {
            var line = _document.GetLineByNumber(number);
            if (predicate(_document.GetText(line.Offset, line.Length)) && _lines.BinarySearch(number) < 0)
            {
                added.Add(number);
            }
        }

        if (added.Count > 0)
        {
            Restore([.. _lines, .. added]);
        }

        return added.Count;
    }

    public int? Next(int fromLine)
        => _lines.Count == 0 ? null : _lines.FirstOrDefault(line => line > fromLine, _lines[0]);

    public int? Previous(int fromLine)
        => _lines.Count == 0 ? null : _lines.LastOrDefault(line => line < fromLine, _lines[^1]);

    internal void EditAs(Func<Func<int, int?>> forward, Func<Func<int, int?>> backward, Action edit)
    {
        _rules = new LineRules(forward, backward);
        try
        {
            edit();
        }
        finally
        {
            _rules = null;
        }
    }

    internal void EditRangeAs(
        int first, int last, Func<Func<int, int?>> forward, Func<Func<int, int?>> backward, Action edit)
    {
        var count = _document.LineCount;
        _deferred = true;
        try
        {
            edit();
        }
        finally
        {
            _deferred = false;
        }

        if (!_document.UndoStack.AcceptChanges)
        {
            return;
        }

        var shift = new LineShift(
            this,
            new LineSpan(first, last, count, false, false, false),
            new LineSpan(first, last + _document.LineCount - count, _document.LineCount, false, false, false),
            new LineRules(forward, backward));
        shift.Apply();
        _document.UndoStack.Push(shift);
    }

    private void Publish()
    {
        _snapshot = null;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void OnDocumentChanging(object? sender, DocumentChangeEventArgs args)
    {
        if (_deferred || !_document.UndoStack.AcceptChanges)
        {
            return;
        }

        _pending = SpanOf(args.Offset, args.RemovalLength, args.InsertionLength);
    }

    private void OnDocumentChanged(object? sender, DocumentChangeEventArgs args)
    {
        if (_deferred || !_document.UndoStack.AcceptChanges)
        {
            return;
        }

        var span = _pending;
        var rules = _rules;
        _rules = null;
        if (_document.LineCount == span.LineCount && rules is null)
        {
            return;
        }

        var shift = new LineShift(this, span, SpanOf(args.Offset, args.InsertionLength, args.RemovalLength), rules);
        shift.Apply();
        _document.UndoStack.Push(shift);
    }

    private LineSpan SpanOf(int offset, int removal, int insertion)
    {
        var end = offset + removal;
        var first = _document.GetLineByOffset(offset);
        var last = _document.GetLineByOffset(end);
        var startsLine = offset == first.Offset;
        var severalLines = last.LineNumber > first.LineNumber;
        return new LineSpan(
            first.LineNumber,
            last.LineNumber,
            _document.LineCount,
            FirstRemoved: startsLine && severalLines && insertion == 0,
            LastRemoved: severalLines && insertion == 0 && last.Length > 0 && end == last.EndOffset,
            ContentMovesDown: startsLine && !severalLines && (removal == 0 || end < first.EndOffset));
    }

    private int IndexFrom(int line)
    {
        var index = _lines.BinarySearch(line);
        return index < 0 ? ~index : index;
    }

    private int[] MarksIn(int first, int last)
    {
        var start = IndexFrom(first);
        return [.. CollectionsMarshal.AsSpan(_lines)[start..IndexFrom(last + 1)]];
    }

    private void Exchange(int first, int last, int[] replacement, int delta)
    {
        var start = IndexFrom(first);
        var count = IndexFrom(last + 1) - start;
        var same = CollectionsMarshal.AsSpan(_lines).Slice(start, count).SequenceEqual(replacement);
        if (same && (delta == 0 || start + count == _lines.Count))
        {
            return;
        }

        if (!same)
        {
            _lines.RemoveRange(start, count);
            _lines.InsertRange(start, replacement);
        }

        Shift(CollectionsMarshal.AsSpan(_lines)[(start + replacement.Length)..], delta);
        _snapshot = null;
        _notify = true;
    }

    private static void Shift(Span<int> lines, int delta)
    {
        var blocks = MemoryMarshal.Cast<int, Vector<int>>(lines);
        var step = new Vector<int>(delta);
        foreach (ref var block in blocks)
        {
            block += step;
        }

        foreach (ref var line in lines[(blocks.Length * Vector<int>.Count)..])
        {
            line += delta;
        }
    }

    private void OnUpdateFinished(object? sender, EventArgs args)
    {
        if (_notify)
        {
            _notify = false;
            Publish();
        }
    }

    private sealed record LineRules(Func<Func<int, int?>> Forward, Func<Func<int, int?>> Backward);

    private readonly record struct LineSpan(
        int First, int Last, int LineCount, bool FirstRemoved, bool LastRemoved, bool ContentMovesDown)
    {
        public int? Map(int line, int end)
        {
            var kept = line == First ? !FirstRemoved : line < First || (line == Last && !LastRemoved);
            return !kept ? null : line > First || (line == First && ContentMovesDown) ? end : line;
        }
    }

    private sealed class LineShift(DocumentBookmarks owner, LineSpan forward, LineSpan backward, LineRules? rules)
        : IUndoableOperation
    {
        private readonly int _delta = backward.LineCount - forward.LineCount;
        private int[] _before = [];
        private int[] _after = [];

        private int OldEnd => forward.Last;

        private int NewEnd => forward.Last + _delta;

        private int First => Math.Min(forward.First, NewEnd);

        public void Apply()
        {
            _before = owner.MarksIn(First, OldEnd);
            _after = _before.Length == 0 ? [] : Normalize(_before.Select(Forward()).OfType<int>());
            owner.Exchange(First, OldEnd, _after, _delta);
        }

        public void Undo()
        {
            var current = owner.MarksIn(First, NewEnd);
            if (!current.AsSpan().SequenceEqual(_after))
            {
                _before = Carry(_before, Pairs().ToLookup(pair => pair.Old, pair => pair.New), _after, current, Backward());
                _after = current;
            }

            owner.Exchange(First, NewEnd, _before, -_delta);
        }

        public void Redo()
        {
            var current = owner.MarksIn(First, OldEnd);
            if (!current.AsSpan().SequenceEqual(_before))
            {
                _after = Carry(_after, Pairs().ToLookup(pair => pair.New, pair => pair.Old), _before, current, Forward());
                _before = current;
            }

            owner.Exchange(First, OldEnd, _after, _delta);
        }

        private List<(int Old, int New)> Pairs()
        {
            var old = _before.ToHashSet();
            var rest = _after.ToHashSet();
            var map = Forward();
            var pairs = _before.Select(line => (Old: line, New: map(line) ?? 0))
                .Where(pair => rest.Contains(pair.New))
                .ToList();
            rest.ExceptWith(pairs.Select(pair => pair.New));
            if (rest.Count > 0)
            {
                var back = Backward();
                pairs.AddRange(rest.Select(line => (Old: back(line) ?? 0, New: line)).Where(pair => old.Contains(pair.Old)));
            }

            return pairs;
        }

        private static int[] Carry(
            int[] target, ILookup<int, int> partners, int[] known, int[] current, Func<int, int?> map)
        {
            var present = current.ToHashSet();
            return Normalize(target.Where(line => !partners[line].Any() || partners[line].Any(present.Contains))
                .Concat(current.Except(known).Select(map).OfType<int>()));
        }

        private static int[] Normalize(IEnumerable<int> lines) => [.. lines.Distinct().Order()];

        private Func<int, int?> Forward()
        {
            var map = rules?.Forward() ?? (line => forward.Map(line, NewEnd));
            return line => map(line) is { } mapped ? Math.Clamp(mapped, First, NewEnd) : null;
        }

        private Func<int, int?> Backward()
        {
            var map = rules?.Backward() ?? (line => backward.Map(line, OldEnd));
            return line => map(line) is { } mapped ? Math.Clamp(mapped, First, OldEnd) : null;
        }
    }
}
