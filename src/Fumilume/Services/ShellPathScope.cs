namespace Fumilume.Services;

internal sealed class ShellPathScope
{
    private readonly PathRemap _texts;
    private readonly Dictionary<FileIdentity, HashSet<string>> _entries;
    private readonly HashSet<ulong> _volumes;
    private readonly bool _unverifiable;
    private readonly Dictionary<string, Task<bool>> _verdicts = new(StringComparer.Ordinal);

    private ShellPathScope(PathRemap texts, Dictionary<FileIdentity, HashSet<string>> entries, bool unverifiable)
    {
        _texts = texts;
        _entries = entries;
        _volumes = [.. entries.Keys.Select(parent => parent.Volume)];
        _unverifiable = unverifiable;
    }

    internal static Func<string, IReadOnlySet<ulong>, IReadOnlyList<(FileIdentity Parent, string Name)>?> EntriesOf { get; set; }
        = FileIdentity.EntriesOf;

    public FolderCases? Cases { get; private init; }

    public static Task<ShellPathScope> CaptureAsync(
        IReadOnlyList<string> paths,
        IReadOnlyList<string>? sources = null,
        IReadOnlyList<string>? compared = null)
        => Task.Run(() => Capture(paths, FolderCases.Of(sources ?? [], compared: compared)));

    public async Task<bool> MayTouchAsync(string path)
    {
        try
        {
            if (_texts.TryRebase(path, out _))
            {
                return true;
            }

            if (_unverifiable || _entries.Count == 0)
            {
                return _unverifiable;
            }

            if (!_verdicts.TryGetValue(path, out var verdict))
            {
                var read = EntriesOf;
                _verdicts[path] = verdict = Task.Run(() => read(path, _volumes) is not { } found
                    || found.Any(entry => _entries.TryGetValue(entry.Parent, out var names) && names.Contains(entry.Name)));
            }

            return await verdict;
        }
        catch (Exception ex)
        {
            AppLogger.For<ShellPathScope>().Warn($"操作の範囲を確かめられませんでした: {path}", ex);
            return true;
        }
    }

    private static ShellPathScope Capture(IReadOnlyList<string> paths, FolderCases cases)
    {
        var entries = new Dictionary<FileIdentity, HashSet<string>>();
        var texts = new List<string>(paths.Count);
        try
        {
            var parents = new Dictionary<string, FileIdentity?>(StringComparer.Ordinal);
            var unverifiable = false;
            foreach (var path in paths)
            {
                texts.Add(path);
                if (path.Contains('~'))
                {
                    texts.Add(FileNameRules.Resolve(path).FullPath);
                }
            }

            foreach (var path in texts)
            {
                var trimmed = Path.TrimEndingDirectorySeparator(path);
                if (Path.GetDirectoryName(trimmed) is not { Length: > 0 } parent)
                {
                    unverifiable = true;
                    continue;
                }

                if (!parents.TryGetValue(parent, out var identity))
                {
                    parents[parent] = identity = FileIdentity.TryRead(Path.EndsInDirectorySeparator(parent)
                        ? parent
                        : parent + Path.DirectorySeparatorChar);
                }

                if (identity is not { } known)
                {
                    unverifiable = true;
                }
                else
                {
                    if (!entries.TryGetValue(known, out var names))
                    {
                        entries[known] = names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    }

                    names.Add(Path.GetFileName(trimmed));
                }
            }

            return new ShellPathScope(new PathRemap([.. Removals(texts)]), entries, unverifiable) { Cases = cases };
        }
        catch (Exception ex)
        {
            AppLogger.For<ShellPathScope>().Warn("操作の範囲を確かめられませんでした。", ex);
            return new ShellPathScope(new PathRemap([]), entries, unverifiable: true) { Cases = cases };
        }
    }

    private static IEnumerable<ShellTransfer> Removals(IEnumerable<string> paths)
        => paths.Select(path => new ShellTransfer(path, string.Empty));
}
