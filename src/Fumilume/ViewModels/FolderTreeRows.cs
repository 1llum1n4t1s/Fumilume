using Avalonia.Collections;
using Fumilume.Services;

namespace Fumilume.ViewModels;

public sealed class FolderTreeRows : AvaloniaList<FolderTreeNode>
{
    private const int MostRangesChangedOneByOne = 32;
    private int _batchDepth;
    private bool _rebuildPending;
    private bool _changing;

    public AvaloniaList<FolderTreeNode> Roots { get; } = [];

    internal event Action? Changing;

    internal event Action? Changed;

    internal Func<FolderTreeNode?>? Pinned { get; set; }

    internal FolderTreeNode[] Merge(
        FolderTreeNode? parent,
        IReadOnlyList<FolderTreeEntry> entries,
        Func<FolderTreeEntry, FolderTreeNode?, FolderTreeNode> create)
    {
        var target = parent?.Children ?? Roots;
        var previous = new Dictionary<string, FolderTreeNode>(target.Count, StringComparer.Ordinal);
        foreach (var child in target)
        {
            if (!child.IsPlaceholder) previous.TryAdd(child.FullPath, child);
        }

        var next = new FolderTreeNode[entries.Count];
        var kept = new HashSet<FolderTreeNode>(ReferenceEqualityComparer.Instance);
        var appeared = new List<FolderTreeNode>();
        for (var index = 0; index < next.Length; index++)
        {
            var entry = entries[index];
            if (previous.Remove(entry.FullPath, out var old) && old.Name == entry.Name
                && old.IsDirectory == entry.IsDirectory && old.IsReparsePoint == entry.IsReparsePoint)
            {
                next[index] = old;
                kept.Add(old);
            }
            else
            {
                next[index] = create(entry, parent);
                if (old is null) appeared.Add(next[index]);
                else old.Replacement = next[index];
            }
        }

        RecognizeCaseOnlyRenames(previous, appeared);

        if (!target.Where(kept.Contains).SequenceEqual(next.Where(kept.Contains))) kept.Clear();
        var ranges = CountRanges(target, kept) + CountRanges(next, kept);
        if (ranges > 0)
        {
            var visible = _batchDepth == 0 && (parent is null || (parent.IsExpanded && IndexOf(parent) >= 0));
            if (ranges > MostRangesChangedOneByOne)
            {
                target.Clear();
                target.AddRange(next);
                if (visible) Rebuild();
            }
            else
            {
                RemoveMissing(target, kept, visible);
                InsertNew(parent, target, next, visible);
            }

            if (_batchDepth > 0) _rebuildPending = true;
        }

        if (parent is not null) parent.HasChildren = next.Length > 0;
        Finish();
        return next;
    }

    internal void Reset()
    {
        Starting();
        Roots.Clear();
        Clear();
        Finish();
    }

    internal void AddRoot(FolderTreeNode root)
    {
        Starting();
        Roots.Add(root);
        InsertRange(Count, Flatten([root]));
        Finish();
    }

    internal bool IsBatching => _batchDepth > 0;

    internal void RunBatch(Action changes)
    {
        _batchDepth++;
        try
        {
            changes();
        }
        finally
        {
            if (--_batchDepth == 0 && _rebuildPending)
            {
                _rebuildPending = false;
                Rebuild();
                Finish();
            }
        }
    }

    internal void OnExpansionChanged(FolderTreeNode node)
    {
        if (_batchDepth > 0)
        {
            _rebuildPending = true;
            return;
        }

        if (!node.CanExpand || node.Children.Count == 0) return;
        var index = IndexOf(node);
        if (index < 0) return;
        var end = SubtreeEnd(index);
        if (!node.IsExpanded && end > index + 1)
        {
            Starting();
            RemoveRange(index + 1, end - index - 1);
        }
        else if (node.IsExpanded && end == index + 1)
        {
            Starting();
            InsertRange(index + 1, Flatten(node.Children));
        }

        Finish();
    }

    internal FolderTreeNode? Current(FolderTreeNode node)
    {
        if (IsAttached(node)) return node;
        if (node.IsPlaceholder) return node.Parent is { } parent ? Current(parent) : null;
        return node.Replacement is { } replacement ? Current(replacement) : null;
    }

    private bool IsAttached(FolderTreeNode node)
    {
        for (; node.Parent is { } parent; node = parent)
        {
            if (!parent.Children.Contains(node)) return false;
        }

        return Roots.Contains(node);
    }

    private static void RecognizeCaseOnlyRenames(
        Dictionary<string, FolderTreeNode> gone, List<FolderTreeNode> appeared)
    {
        if (gone.Count == 0) return;
        var added = new Dictionary<string, FolderTreeNode>(StringComparer.OrdinalIgnoreCase);
        foreach (var node in appeared) added.TryAdd(node.FullPath, node);

        foreach (var old in gone.Values)
        {
            if (added.Remove(old.FullPath, out var renamed) && renamed.IsDirectory == old.IsDirectory)
            {
                old.Replacement = renamed;
            }
        }
    }

    private void Starting()
    {
        if (_changing) return;
        _changing = true;
        Changing?.Invoke();
    }

    private void Finish()
    {
        if (!_changing) return;
        _changing = false;
        Changed?.Invoke();
    }

    private void Rebuild()
    {
        var next = Flatten(Roots);
        if (Pinned?.Invoke() is { } pinned && IndexOf(pinned) is >= 0 and var from && next.IndexOf(pinned) is >= 0 and var to)
        {
            Splice(0, from, next.GetRange(0, to));
            Splice(to + 1, Count - to - 1, next.GetRange(to + 1, next.Count - to - 1));
        }
        else
        {
            Splice(0, Count, next);
        }
    }

    private void Splice(int start, int length, List<FolderTreeNode> items)
    {
        var prefix = 0;
        while (prefix < length && prefix < items.Count && ReferenceEquals(this[start + prefix], items[prefix])) prefix++;
        var suffix = 0;
        while (suffix < length - prefix && suffix < items.Count - prefix
            && ReferenceEquals(this[start + length - 1 - suffix], items[items.Count - 1 - suffix])) suffix++;
        var removed = length - prefix - suffix;
        var added = items.Count - prefix - suffix;
        if (removed == 0 && added == 0) return;
        Starting();
        if (removed > 0) RemoveRange(start + prefix, removed);
        if (added > 0) InsertRange(start + prefix, items.GetRange(prefix, added));
    }

    private static int CountRanges(IReadOnlyList<FolderTreeNode> nodes, HashSet<FolderTreeNode> kept)
    {
        var ranges = 0;
        var inRange = false;
        foreach (var node in nodes)
        {
            var changed = !kept.Contains(node);
            if (changed && !inRange) ranges++;
            inRange = changed;
        }

        return ranges;
    }

    private void RemoveMissing(AvaloniaList<FolderTreeNode> target, HashSet<FolderTreeNode> kept, bool visible)
    {
        for (var end = target.Count; end > 0;)
        {
            if (kept.Contains(target[end - 1]))
            {
                end--;
                continue;
            }

            var start = end - 1;
            while (start > 0 && !kept.Contains(target[start - 1])) start--;
            if (visible)
            {
                var first = IndexOf(target[start]);
                Starting();
                RemoveRange(first, SubtreeEnd(IndexOf(target[end - 1])) - first);
            }

            target.RemoveRange(start, end - start);
            end = start;
        }
    }

    private void InsertNew(
        FolderTreeNode? parent, AvaloniaList<FolderTreeNode> target, FolderTreeNode[] next, bool visible)
    {
        for (var index = 0; index < next.Length;)
        {
            if (index < target.Count && ReferenceEquals(target[index], next[index]))
            {
                index++;
                continue;
            }

            var end = index + 1;
            while (end < next.Length && !(index < target.Count && ReferenceEquals(target[index], next[end]))) end++;
            var added = next[index..end];
            if (visible)
            {
                var row = index < target.Count ? IndexOf(target[index])
                    : parent is null ? Count : SubtreeEnd(IndexOf(parent));
                Starting();
                InsertRange(row, Flatten(added));
            }

            target.InsertRange(index, added);
            index = end;
        }
    }

    private int SubtreeEnd(int index)
    {
        var level = this[index].Level;
        var end = index + 1;
        while (end < Count && this[end].Level > level) end++;
        return end;
    }

    private static List<FolderTreeNode> Flatten(IReadOnlyList<FolderTreeNode> nodes)
    {
        var rows = new List<FolderTreeNode>(nodes.Count);
        Append(nodes);
        return rows;

        void Append(IReadOnlyList<FolderTreeNode> children)
        {
            foreach (var child in children)
            {
                rows.Add(child);
                if (child.CanExpand && child.IsExpanded) Append(child.Children);
            }
        }
    }
}
