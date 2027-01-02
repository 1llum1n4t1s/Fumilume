namespace Fumilume.Services;

internal sealed class FolderCases
{
    private readonly record struct Folder(bool Sensitive, HashSet<string>? Twins)
    {
        public bool Separates(string name) => Twins?.Contains(name) ?? Sensitive;
    }

    private readonly Dictionary<string, Folder> _exact = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Folder> _folded = new(StringComparer.OrdinalIgnoreCase);

    public static FolderCases Of(
        IReadOnlyList<string> sources,
        Func<string, bool?>? probe = null,
        IReadOnlyList<string>? compared = null)
    {
        var cases = new FolderCases();
        probe ??= FileIdentity.IsCaseSensitive;
        var differing = compared is null ? null : FoldersWithAnotherSpelling(sources, compared);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var source in sources)
        {
            for (var folder = Path.GetDirectoryName(FileNameRules.NormalizePath(source));
                 folder is { Length: > 0 } && seen.Add(folder);
                 folder = Path.GetDirectoryName(folder))
            {
                cases.Add(folder, Examine(folder, probe, differing?.Contains(folder) != false));
            }
        }

        return cases;
    }

    private static HashSet<string> FoldersWithAnotherSpelling(
        IReadOnlyList<string> sources, IReadOnlyList<string> compared)
    {
        var spellings = compared
            .SelectMany(path => SelfAndAncestors(FileNameRules.NormalizePath(path)))
            .Distinct(StringComparer.Ordinal)
            .ToLookup(path => path, StringComparer.OrdinalIgnoreCase);
        var folders = new HashSet<string>(StringComparer.Ordinal);
        foreach (var source in sources)
        {
            foreach (var path in SelfAndAncestors(FileNameRules.NormalizePath(source)))
            {
                if (Path.GetDirectoryName(path) is { Length: > 0 } folder
                    && spellings[path].Any(other => !string.Equals(
                        Path.GetFileName(other), Path.GetFileName(path), StringComparison.Ordinal)))
                {
                    folders.Add(folder);
                }
            }
        }

        return folders;
    }

    private static IEnumerable<string> SelfAndAncestors(string path)
    {
        for (var current = path; current is { Length: > 0 }; current = Path.GetDirectoryName(current))
        {
            yield return current;
        }
    }

    public bool Separates(string path, string source)
    {
        while (Path.GetDirectoryName(source) is { Length: > 0 } sourceParent
            && Path.GetDirectoryName(path) is { Length: > 0 } pathParent)
        {
            var name = Path.GetFileName(source);
            if (!string.Equals(Path.GetFileName(path), name, StringComparison.Ordinal) && Separates(sourceParent, path, name))
            {
                return true;
            }

            path = pathParent;
            source = sourceParent;
        }

        return false;
    }

    private bool Separates(string folder, string path, string name)
    {
        for (var current = folder; current is { Length: > 0 }; current = Path.GetDirectoryName(current))
        {
            if (_exact.TryGetValue(current, out var found) || _folded.TryGetValue(current, out found))
            {
                return current == folder ? found.Separates(name) : found.Sensitive;
            }
        }

        return false;
    }

    private void Add(string folder, Folder found)
    {
        _exact[folder] = found;
        if (found.Sensitive || found.Twins is { Count: > 0 } || !_folded.ContainsKey(folder))
        {
            _folded[folder] = found;
        }
    }

    private static Folder Examine(string folder, Func<string, bool?> probe, bool listsWhenUnknown)
    {
        var opened = Path.EndsInDirectorySeparator(folder) ? folder : folder + Path.DirectorySeparatorChar;
        if (probe(opened) is { } sensitive)
        {
            return new Folder(sensitive, null);
        }

        return listsWhenUnknown && TwinNamesIn(opened) is { } twins
            ? new Folder(false, twins)
            : new Folder(true, null);
    }

    private static HashSet<string>? TwinNamesIn(string folder)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var twins = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var options = new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = false };
        try
        {
            foreach (var entry in Directory.EnumerateFileSystemEntries(folder, "*", options))
            {
                var name = Path.GetFileName(entry);
                if (!seen.Add(name))
                {
                    twins.Add(name);
                }
            }

            return twins;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }
}
