namespace Fumilume.Services;

public sealed record ShellPathCheck(IReadOnlyList<string> Resolved, string? Missing, string? UnusableName)
{
    public static ShellPathCheck Of(IReadOnlyList<string> paths)
    {
        var resolved = new List<string>(paths.Count);
        foreach (var path in paths)
        {
            var found = FileNameRules.Resolve(path);
            if (OperatingSystem.IsWindows() && found.UnusableName is { } unusable)
            {
                return new ShellPathCheck([], null, unusable);
            }

            if (!File.Exists(path) && !Directory.Exists(path))
            {
                return new ShellPathCheck([], path, null);
            }

            resolved.Add(found.FullPath);
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var path in resolved)
        {
            for (var current = path; current is { Length: > 0 } && seen.Add(current); current = Path.GetDirectoryName(current))
            {
                if (OperatingSystem.IsWindows() && FileNameRules.Resolve(current).UnusableName is { } unusable)
                {
                    return new ShellPathCheck([], null, unusable);
                }
            }
        }

        return new ShellPathCheck(resolved, null, null);
    }
}
