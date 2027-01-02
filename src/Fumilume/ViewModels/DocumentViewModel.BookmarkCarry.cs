using System.Runtime.InteropServices;
using Fumilume.Models;
using Fumilume.Services;

namespace Fumilume.ViewModels;

public sealed partial class DocumentViewModel
{
    private const long LcsCellsPerRegion = 4_000_000;
    private const long LcsCellsPerComparison = 16_000_000;
    private const long AnchorLinesPerDocumentLine = 8;

    private Action? CaptureMarksForReload(string path)
    {
        if (!HasBookmarks || FilePath is not { } current
            || !FileNameRules.ArePathsEqual(current, path))
        {
            return null;
        }

        var lines = Bookmarks.Lines;
        var previous = EditorDocument.Text;
        return () => Bookmarks.Restore(
            lines.Select(MapByContent(previous, EditorDocument.Text)).OfType<int>());
    }

    private static Func<int, int?> MapByContent(string source, string target)
    {
        var map = new Lazy<int[]>(() => BuildContentMap(source, target));
        return number => number >= 1 && number <= map.Value.Length && map.Value[number - 1] > 0
            ? map.Value[number - 1]
            : null;
    }

    private static int[] BuildContentMap(string source, string target)
    {
        var sourceLines = DocumentNewLines.SplitLines(source);
        var targetLines = DocumentNewLines.SplitLines(target);
        var lcsBudget = LcsCellsPerComparison;
        var sourceContent = Array.ConvertAll(sourceLines, RemoveWhitespace);
        var targetContent = Array.ConvertAll(targetLines, RemoveWhitespace);
        return string.Concat(sourceContent) == string.Concat(targetContent)
            ? MapByCharacterStream(sourceContent, targetContent)
            : MapByLineDifference(sourceLines, targetLines, ref lcsBudget);
    }

    private static int[] MapByCharacterStream(string[] source, string[] target)
    {
        var targetBlanks = new Dictionary<int, List<int>>();
        var targetEnds = new int[target.Length];
        var end = 0;
        for (var line = 0; line < target.Length; line++)
        {
            if (target[line].Length == 0)
            {
                (CollectionsMarshal.GetValueRefOrAddDefault(targetBlanks, end, out _) ??= []).Add(line + 1);
            }

            end += target[line].Length;
            targetEnds[line] = end;
        }

        var map = new int[source.Length];
        var position = 0;
        var blank = 0;
        var holding = 0;
        for (var index = 0; index < source.Length; index++)
        {
            if (source[index].Length == 0)
            {
                if (targetBlanks.TryGetValue(position, out var blanks) && blank < blanks.Count)
                {
                    map[index] = blanks[blank];
                }

                blank++;
                continue;
            }

            while (targetEnds[holding] <= position)
            {
                holding++;
            }

            map[index] = holding + 1;
            position += source[index].Length;
            blank = 0;
        }

        return map;
    }

    private static int[] MapByLineDifference(string[] sourceLines, string[] targetLines, ref long lcsBudget)
    {
        var ids = new Dictionary<string, int>(StringComparer.Ordinal);
        int IdOf(string line)
        {
            var key = line.Trim();
            if (!ids.TryGetValue(key, out var id))
            {
                ids.Add(key, id = ids.Count);
            }

            return id;
        }

        var source = Array.ConvertAll(sourceLines, IdOf);
        var target = Array.ConvertAll(targetLines, IdOf);
        var map = new int[source.Length];
        var anchorBudget = AnchorLinesPerDocumentLine * (source.Length + target.Length);
        var regions = new Stack<(int SourceStart, int SourceEnd, int TargetStart, int TargetEnd)>();
        regions.Push((0, source.Length, 0, target.Length));
        while (regions.TryPop(out var region))
        {
            var (sourceStart, sourceEnd, targetStart, targetEnd) = region;
            while (sourceStart < sourceEnd && targetStart < targetEnd && source[sourceStart] == target[targetStart])
            {
                map[sourceStart++] = ++targetStart;
            }

            while (sourceStart < sourceEnd && targetStart < targetEnd && source[sourceEnd - 1] == target[targetEnd - 1])
            {
                map[--sourceEnd] = targetEnd--;
            }

            var sourceCount = sourceEnd - sourceStart;
            var targetCount = targetEnd - targetStart;
            if (sourceCount == 0 || targetCount == 0)
            {
                continue;
            }

            List<(int Source, int Target)> matches = [];
            if (anchorBudget > 0)
            {
                anchorBudget -= sourceCount + targetCount;
                matches = UniqueLineAnchors(source, target, sourceStart, sourceEnd, targetStart, targetEnd);
            }

            if (matches.Count == 0)
            {
                var cells = (long)sourceCount * targetCount;
                if (cells <= LcsCellsPerRegion && cells <= lcsBudget)
                {
                    lcsBudget -= cells;
                    var previous = (Source: sourceStart, Target: targetStart);
                    foreach (var (matchedSource, matchedTarget) in
                             CommonLines(source, target, sourceStart, sourceEnd, targetStart, targetEnd))
                    {
                        MapInOrder(map, previous.Source, matchedSource, previous.Target, matchedTarget);
                        map[matchedSource] = matchedTarget + 1;
                        previous = (matchedSource + 1, matchedTarget + 1);
                    }

                    MapInOrder(map, previous.Source, sourceEnd, previous.Target, targetEnd);
                }
                else
                {
                    MapInOrder(map, sourceStart, sourceEnd, targetStart, targetEnd);
                }

                continue;
            }

            var after = (Source: sourceStart, Target: targetStart);
            foreach (var (anchorSource, anchorTarget) in matches)
            {
                regions.Push((after.Source, anchorSource, after.Target, anchorTarget));
                map[anchorSource] = anchorTarget + 1;
                after = (anchorSource + 1, anchorTarget + 1);
            }

            regions.Push((after.Source, sourceEnd, after.Target, targetEnd));
        }

        return map;
    }

    private static void MapInOrder(int[] map, int sourceStart, int sourceEnd, int targetStart, int targetEnd)
    {
        for (; sourceStart < sourceEnd && targetStart < targetEnd; sourceStart++, targetStart++)
        {
            map[sourceStart] = targetStart + 1;
        }
    }

    private static List<(int Source, int Target)> UniqueLineAnchors(
        int[] source, int[] target, int sourceStart, int sourceEnd, int targetStart, int targetEnd)
    {
        var found = new Dictionary<int, (int SourceCount, int TargetCount, int TargetIndex)>();
        for (var index = sourceStart; index < sourceEnd; index++)
        {
            CollectionsMarshal.GetValueRefOrAddDefault(found, source[index], out _).SourceCount++;
        }

        for (var index = targetStart; index < targetEnd; index++)
        {
            ref var entry = ref CollectionsMarshal.GetValueRefOrAddDefault(found, target[index], out _);
            entry.TargetCount++;
            entry.TargetIndex = index;
        }

        var candidates = new List<(int Source, int Target)>();
        for (var index = sourceStart; index < sourceEnd; index++)
        {
            if (found[source[index]] is { SourceCount: 1, TargetCount: 1 } unique)
            {
                candidates.Add((index, unique.TargetIndex));
            }
        }

        return LongestIncreasingByTarget(candidates);
    }

    private static List<(int Source, int Target)> LongestIncreasingByTarget(List<(int Source, int Target)> candidates)
    {
        var tails = new List<int>();
        var next = new int[candidates.Count];
        for (var index = candidates.Count - 1; index >= 0; index--)
        {
            var low = 0;
            var high = tails.Count;
            while (low < high)
            {
                var middle = (low + high) / 2;
                if (candidates[tails[middle]].Target > candidates[index].Target)
                {
                    low = middle + 1;
                }
                else
                {
                    high = middle;
                }
            }

            next[index] = low == 0 ? -1 : tails[low - 1];
            if (low == tails.Count)
            {
                tails.Add(index);
            }
            else
            {
                tails[low] = index;
            }
        }

        var chain = new List<(int Source, int Target)>(tails.Count);
        for (var index = tails.Count == 0 ? -1 : tails[^1]; index >= 0; index = next[index])
        {
            chain.Add(candidates[index]);
        }

        return chain;
    }

    private static List<(int Source, int Target)> CommonLines(
        int[] source, int[] target, int sourceStart, int sourceEnd, int targetStart, int targetEnd)
    {
        var rows = sourceEnd - sourceStart;
        var columns = targetEnd - targetStart;
        var width = columns + 1;
        var lengths = new int[(rows + 1) * width];
        for (var row = rows - 1; row >= 0; row--)
        {
            for (var column = columns - 1; column >= 0; column--)
            {
                lengths[(row * width) + column] = source[sourceStart + row] == target[targetStart + column]
                    ? lengths[((row + 1) * width) + column + 1] + 1
                    : Math.Max(lengths[((row + 1) * width) + column], lengths[(row * width) + column + 1]);
            }
        }

        var matches = new List<(int Source, int Target)>();
        for (int row = 0, column = 0; row < rows && column < columns;)
        {
            if (source[sourceStart + row] == target[targetStart + column])
            {
                matches.Add((sourceStart + row++, targetStart + column++));
            }
            else if (lengths[((row + 1) * width) + column] >= lengths[(row * width) + column + 1])
            {
                row++;
            }
            else
            {
                column++;
            }
        }

        return matches;
    }

    private static string RemoveWhitespace(string line)
        => !line.Any(char.IsWhiteSpace)
            ? line
            : string.Concat(line.Where(character => !char.IsWhiteSpace(character)));
}
