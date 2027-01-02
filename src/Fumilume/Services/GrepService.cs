using System.Text.RegularExpressions;
using Fumilume.Models;

namespace Fumilume.Services;

public sealed record GrepQuery(
    string Pattern,
    string Folder,
    string FileMask,
    bool IncludeSubfolders,
    bool MatchCase,
    bool UseRegex)
{
    public string Describe() => $"{Pattern} — {Folder}（{FileMask}）";
}

public sealed record GrepMatch(string FilePath, int LineNumber, int Column, string LineText);

public sealed record GrepResult(
    IReadOnlyList<GrepMatch> Matches,
    int SearchedFiles,
    int SkippedFiles,
    bool ReachedLimit)
{
    public static GrepResult Empty { get; } = new([], 0, 0, false);

    public string? Notice { get; init; }
}

public interface IGrepService
{
    Task<GrepResult> SearchAsync(GrepQuery query, CancellationToken cancellationToken = default);
}

public sealed class GrepService(IDocumentFileService files) : IGrepService
{
    internal const long MaximumFileBytes = 16L * 1024 * 1024;

    internal const int MaximumMatches = 5000;

    private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(2);

    public async Task<GrepResult> SearchAsync(GrepQuery query, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrEmpty(query.Pattern))
        {
            return GrepResult.Empty;
        }

        var folder = FileNameRules.Resolve(query.Folder);
        if (folder.UnusableName is { } unusableFolder)
        {
            return GrepResult.Empty with { Notice = FileNameRules.UnusableNameMessage(unusableFolder) };
        }

        if (!Directory.Exists(query.Folder))
        {
            return GrepResult.Empty;
        }

        var masks = SplitMasks(query.FileMask);
        var outside = masks.Where(Path.IsPathRooted).ToArray();

        var matcher = CreateMatcher(query);
        var matches = new List<GrepMatch>();
        var searched = 0;
        var skipped = 0;
        var reachedLimit = false;

        foreach (var path in EnumerateFiles(query, masks.Except(outside), cancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (FileNameRules.FindUnusableName(path) is not null || !ShouldSearch(path))
            {
                skipped++;
                continue;
            }

            string text;
            try
            {
                text = (await files.ReadAsync(path, cancellationToken)).Text;
            }
            catch (Exception ex) when (ex is IOException
                                           or UnauthorizedAccessException
                                           or InvalidDataException
                                           or NotSupportedException)
            {
                skipped++;
                continue;
            }

            searched++;
            if (CollectMatches(path, text, matcher, matches, cancellationToken))
            {
                reachedLimit = true;
                break;
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        return new GrepResult(matches, searched, skipped, reachedLimit)
        {
            Notice = outside.Length == 0 ? null : OutsideMaskMessage(outside),
        };
    }

    private static string OutsideMaskMessage(IEnumerable<string> masks)
        => $"「{string.Join(';', masks)}」はドライブやルートからの指定のため検索していません。場所は検索するフォルダーで指定してください。";

    private static Func<ReadOnlySpan<char>, int?> CreateMatcher(GrepQuery query)
    {
        if (query.UseRegex)
        {
            var options = RegexOptions.None;
            if (!query.MatchCase)
            {
                options |= RegexOptions.IgnoreCase;
            }

            var regex = new Regex(query.Pattern, options, RegexTimeout);
            return line =>
            {
                try
                {
                    var found = regex.EnumerateMatches(line);
                    return found.MoveNext() ? found.Current.Index + 1 : null;
                }
                catch (RegexMatchTimeoutException)
                {
                    return null;
                }
            };
        }

        var comparison = query.MatchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        return line =>
        {
            var index = line.IndexOf(query.Pattern.AsSpan(), comparison);
            return index < 0 ? null : index + 1;
        };
    }

    private static bool CollectMatches(
        string path,
        string text,
        Func<ReadOnlySpan<char>, int?> matcher,
        List<GrepMatch> matches,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var lineNumber = 0;
        foreach (var range in DocumentNewLines.EnumerateLineRanges(text, cancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            lineNumber++;
            if (matcher(text.AsSpan(range)) is not { } column)
            {
                continue;
            }

            matches.Add(new GrepMatch(path, lineNumber, column, text[range]));
            if (matches.Count >= MaximumMatches)
            {
                return true;
            }
        }

        return false;
    }

    private static IEnumerable<string> EnumerateFiles(
        GrepQuery query, IEnumerable<string> masks, CancellationToken cancellationToken)
    {
        var options = new EnumerationOptions
        {
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.Hidden | FileAttributes.System,
        };

        var seen = new HashSet<(string Folder, string Name)>();
        foreach (var mask in masks)
        {
            var resolved = FileNameRules.Resolve(Path.Combine(query.Folder, Path.GetDirectoryName(mask) ?? string.Empty));
            if (resolved.UnusableName is not null)
            {
                continue;
            }

            var start = resolved.FullPath;

            foreach (var found in EnumerateTree(
                         start, Path.GetFileName(mask), query.IncludeSubfolders, options, cancellationToken))
            {
                if (seen.Add((found.FolderKey, Path.GetFileName(found.Path))))
                {
                    yield return found.Path;
                }
            }
        }
    }

    private readonly record struct SearchFolder(string Path, string RealPath);

    private static IEnumerable<(string Path, string FolderKey)> EnumerateTree(
        string root, string pattern, bool recursive, EnumerationOptions options, CancellationToken cancellationToken)
    {
        var folders = new Queue<SearchFolder>();
        var links = new Queue<SearchFolder>();
        var visited = new HashSet<string>(StringComparer.Ordinal);
        folders.Enqueue(new(root, ResolveRealPath(root) ?? root));

        while (folders.Count > 0 || links.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var folder = folders.Count > 0 ? folders.Dequeue() : links.Dequeue();
            var key = FileIdentity.TryRead(folder.Path)?.ToString()
                ?? Path.TrimEndingDirectorySeparator(folder.RealPath);
            if (!visited.Add(key))
            {
                continue;
            }

            foreach (var file in ListSafely(() => Directory.EnumerateFiles(folder.Path, pattern, options)))
            {
                yield return (file, key);
            }

            if (!recursive)
            {
                continue;
            }

            foreach (var child in ListSafely(() => new DirectoryInfo(folder.Path).EnumerateDirectories("*", options)))
            {
                if (FileNameRules.FindUnusableName(child.FullName) is not null)
                {
                    continue;
                }

                var realPath = Path.Combine(folder.RealPath, child.Name);
                if ((child.Attributes & FileAttributes.ReparsePoint) == 0)
                {
                    folders.Enqueue(new(child.FullName, realPath));
                }
                else if (ResolveRealPath(realPath) is { } target)
                {
                    links.Enqueue(new(child.FullName, target));
                }
            }
        }
    }

    private static string? ResolveRealPath(string path)
    {
        try
        {
            if (OperatingSystem.IsMacOS())
            {
                return FileIdentity.RealPath(path);
            }

            return new DirectoryInfo(path).ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static T[] ListSafely<T>(Func<IEnumerable<T>> list)
    {
        try
        {
            return list().ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return [];
        }
    }

    internal static IReadOnlyList<string> SplitMasks(string fileMask)
    {
        var masks = fileMask
            .Split([';', ',', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        return masks.Length == 0 ? ["*"] : masks;
    }

    private static bool ShouldSearch(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length > MaximumFileBytes)
            {
                return false;
            }

            return info.Length == 0 || !LooksBinary(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool LooksBinary(string path)
    {
        Span<byte> head = stackalloc byte[512];
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var content = head[..stream.Read(head)];

        if (DocumentEncodingService.HasRecognizableUnicodeLayout(content))
        {
            return false;
        }

        return content.Contains((byte)0);
    }
}
