namespace Fumilume.Services;

internal sealed class PathRemap
{
    private readonly record struct Completion(string Source, string Destination, bool MovedWhole, int Order);

    private readonly record struct Match(string Level, Completion Completion, string Rebased);

    private readonly Dictionary<string, Completion> _exact = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<Completion>> _folded = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<Completion>> _arrivals = new(StringComparer.OrdinalIgnoreCase);

    public PathRemap(IEnumerable<ShellTransfer> changes, FolderCases? cases = null)
    {
        Cases = cases;
        var order = 0;
        foreach (var change in changes)
        {
            var source = FileNameRules.NormalizePath(change.Source);
            var completion = new Completion(source, change.Destination, change.MovedWhole, order++);
            _exact.TryAdd(source, completion);
            Add(_folded, source, completion);
            if (change.Destination.Length > 0)
            {
                Add(_arrivals, FileNameRules.NormalizePath(change.Destination), completion);
            }
        }
    }

    public static PathRemap Removing(IEnumerable<string> paths)
        => new(paths.Select(path => new ShellTransfer(path, string.Empty)));

    public FolderCases? Cases { get; }

    public bool IsEmpty => _exact.Count == 0;

    public bool TryRebase(string path, out string rebased)
    {
        var found = Find(FileNameRules.NormalizePath(path));
        rebased = found?.Rebased ?? string.Empty;
        return found is not null;
    }

    public bool TryFollow(string path, out string rebased)
    {
        var normalized = FileNameRules.NormalizePath(path);
        if (Find(normalized) is { } found && HasMoved(normalized, found))
        {
            rebased = found.Rebased;
            return true;
        }

        rebased = string.Empty;
        return false;
    }

    private static void Add(Dictionary<string, List<Completion>> index, string key, Completion completion)
    {
        if (!index.TryGetValue(key, out var completions))
        {
            index[key] = completions = [];
        }

        completions.Add(completion);
    }

    private bool HasMoved(string path, Match found)
    {
        var completion = found.Completion;
        return (found.Level.Length == path.Length || completion.Destination.Length == 0 || completion.MovedWhole)
            && !IsReplaced(found);
    }

    private bool IsReplaced(Match found)
    {
        if (found.Rebased.Length == 0)
        {
            return false;
        }

        var destination = FileNameRules.NormalizePath(found.Completion.Destination);
        var level = FileNameRules.NormalizePath(found.Rebased);
        var wholeOnly = false;
        while (!HasLaterArrival(level, found.Completion, wholeOnly))
        {
            var parent = Path.GetDirectoryName(level);
            if (parent is not { Length: > 0 }
                || string.Equals(level, destination, StringComparison.OrdinalIgnoreCase)
                || string.Equals(parent, destination, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            level = parent;
            wholeOnly = true;
        }

        return true;
    }

    private bool HasLaterArrival(string level, Completion earlier, bool wholeOnly)
        => _arrivals.TryGetValue(level, out var arrivals)
            && arrivals.Any(later => later.Order > earlier.Order
                && (later.MovedWhole || !wholeOnly)
                && !string.Equals(later.Source, earlier.Source, StringComparison.Ordinal)
                && Cases?.Separates(later.Destination, level) != true);

    private Match? Find(string path)
    {
        for (var current = path; current is { Length: > 0 }; current = Path.GetDirectoryName(current))
        {
            if (FindCompletion(current) is not { } completion)
            {
                continue;
            }

            var destination = completion.Destination;
            var relative = path[current.Length..].TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return new Match(
                current,
                completion,
                destination.Length == 0 || relative.Length == 0 ? destination : Path.Combine(destination, relative));
        }

        return null;
    }

    private Completion? FindCompletion(string path)
    {
        if (_exact.TryGetValue(path, out var exact))
        {
            return exact;
        }

        if (_folded.TryGetValue(path, out var completions))
        {
            foreach (var completion in completions)
            {
                if (Cases?.Separates(path, completion.Source) != true)
                {
                    return completion;
                }
            }
        }

        return null;
    }
}
