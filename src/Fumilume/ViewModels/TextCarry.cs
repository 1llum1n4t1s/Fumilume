using Fumilume.Models;

namespace Fumilume.ViewModels;

internal sealed class TextCarry
{
    private readonly string _source;
    private readonly string _target;
    private readonly Range[] _sourceLines;
    private readonly Range[] _targetLines;
    private readonly int _sourceCount;
    private readonly int _targetCount;
    private readonly int _head;
    private readonly int _tail;
    private readonly Lazy<bool> _sameContent;
    private readonly Lazy<(int Source, int Target)[]> _anchors;

    public TextCarry(string source, string target)
    {
        _source = source;
        _target = target;
        _sourceLines = DocumentNewLines.EnumerateLineRanges(source).ToArray();
        _targetLines = DocumentNewLines.EnumerateLineRanges(target).ToArray();
        _sourceCount = CountWithoutFinalBlank(source, _sourceLines);
        _targetCount = CountWithoutFinalBlank(target, _targetLines);
        var shorter = Math.Min(_sourceCount, _targetCount);
        while (_head < shorter && SameLine(_head, _head))
        {
            _head++;
        }

        while (_tail < shorter - _head && SameLine(_sourceCount - _tail - 1, _targetCount - _tail - 1))
        {
            _tail++;
        }

        _sameContent = new(() => HasSameContent(source, target));
        _anchors = new(FindAnchors);
    }

    public int Carry(int offset, bool forward)
    {
        offset = Math.Clamp(offset, 0, _source.Length);
        var line = LineAt(_sourceLines, offset);
        var column = Math.Min(offset, _sourceLines[line].End.Value) - _sourceLines[line].Start.Value;
        return KeepCharactersWhole(
            line < _head ? CarryColumn(line, line, column, forward)
            : line >= _sourceCount ? CarryFinalBlank(offset, forward)
            : line >= _sourceCount - _tail ? CarryColumn(line, line + _targetCount - _sourceCount, column, forward)
            : _sameContent.Value ? CarryByContentBetweenUnchanged(offset, forward)
            : CarryByAnchors(line, column, forward));
    }

    public bool IsLineStart(int offset) => offset == 0 || (offset <= _source.Length && EndsLine(_source, offset - 1));

    private static int CountWithoutFinalBlank(string text, Range[] lines)
        => lines[^1].Start.Value == text.Length ? lines.Length - 1 : lines.Length;

    private bool SameLine(int source, int target)
        => _source.AsSpan(_sourceLines[source]).SequenceEqual(_target.AsSpan(_targetLines[target]));

    private int StartOf(int line) => line < _targetLines.Length ? _targetLines[line].Start.Value : _target.Length;

    private int CarryByContentBetweenUnchanged(int offset, bool forward)
        => Math.Clamp(CarryByContent(offset, forward), StartOf(_head), StartOf(_targetCount - _tail));

    private int CarryFinalBlank(int offset, bool forward)
    {
        if (_head == _sourceCount)
        {
            return StartOf(_sourceCount);
        }

        if (_tail > 0)
        {
            return _target.Length;
        }

        if (_sameContent.Value)
        {
            return CarryByContentBetweenUnchanged(offset, forward);
        }

        var anchors = _anchors.Value;
        var afterAnchors = anchors.Length > 0 ? anchors[^1].Target + _sourceCount - anchors[^1].Source : 0;
        return StartOf(Math.Min(Math.Max(_sourceCount, afterAnchors), _targetCount));
    }

    private int CarryByAnchors(int line, int column, bool forward)
    {
        var anchors = _anchors.Value;
        var low = 0;
        var high = anchors.Length;
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (anchors[middle].Source <= line)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        var target = low > 0 ? anchors[low - 1].Target + line - anchors[low - 1].Source : line;
        var limit = low < anchors.Length ? anchors[low].Target : _targetCount - _tail;
        return target < limit ? CarryColumn(line, target, column, forward) : StartOf(limit);
    }

    private int CarryColumn(int sourceLine, int targetLine, int column, bool forward)
    {
        var source = _source.AsSpan(_sourceLines[sourceLine]);
        var target = _target.AsSpan(_targetLines[targetLine]);
        var prefix = source.CommonPrefixLength(target);
        var shorter = Math.Min(source.Length, target.Length) - prefix;
        var suffix = 0;
        while (suffix < shorter && source[^(suffix + 1)] == target[^(suffix + 1)])
        {
            suffix++;
        }

        var inSuffix = column >= source.Length - suffix;
        var carried = column < prefix || (column == prefix && !(forward && inSuffix && suffix > 0)) ? column
            : inSuffix ? column + target.Length - source.Length
            : Math.Min(column, target.Length - suffix);
        return _targetLines[targetLine].Start.Value + carried;
    }

    private int KeepCharactersWhole(int offset)
        => offset > 0 && offset < _target.Length
            && (char.IsSurrogatePair(_target[offset - 1], _target[offset])
                || (_target[offset - 1] == '\r' && _target[offset] == '\n'))
            ? offset - 1
            : offset;

    private (int Source, int Target)[] FindAnchors()
    {
        var sources = UniqueLines(_source, _sourceLines, _head, _sourceCount - _tail);
        var targets = UniqueLines(_target, _targetLines, _head, _targetCount - _tail);
        var pairs = new List<(int Source, int Target)>(sources.Count);
        foreach (var (content, line) in sources)
        {
            if (line >= 0 && targets.TryGetValue(content, out var found) && found >= 0)
            {
                pairs.Add((line, found));
            }
        }

        var ascending = LongestAscending(pairs);
        return ascending.Length * 2 < pairs.Count ? [] : ascending;
    }

    private static (int Source, int Target)[] LongestAscending(List<(int Source, int Target)> pairs)
    {
        var ends = new List<int>();
        var previous = new int[pairs.Count];
        for (var index = 0; index < pairs.Count; index++)
        {
            var low = 0;
            var high = ends.Count;
            while (low < high)
            {
                var middle = (low + high) / 2;
                if (pairs[ends[middle]].Target < pairs[index].Target)
                {
                    low = middle + 1;
                }
                else
                {
                    high = middle;
                }
            }

            previous[index] = low > 0 ? ends[low - 1] : -1;
            if (low == ends.Count)
            {
                ends.Add(index);
            }
            else
            {
                ends[low] = index;
            }
        }

        var ascending = new (int Source, int Target)[ends.Count];
        for (int index = ends.Count > 0 ? ends[^1] : -1, slot = ends.Count - 1; index >= 0; index = previous[index], slot--)
        {
            ascending[slot] = pairs[index];
        }

        return ascending;
    }

    private static Dictionary<string, int> UniqueLines(string text, Range[] lines, int first, int end)
    {
        var unique = new Dictionary<string, int>(end - first, StringComparer.Ordinal);
        for (var line = first; line < end; line++)
        {
            var content = text[lines[line]].Trim();
            if (content.Length > 0 && !unique.TryAdd(content, line))
            {
                unique[content] = -1;
            }
        }

        return unique;
    }

    private static int LineAt(Range[] lines, int offset)
    {
        var low = 0;
        var high = lines.Length - 1;
        while (low < high)
        {
            var middle = (low + high + 1) / 2;
            if (lines[middle].Start.Value <= offset)
            {
                low = middle;
            }
            else
            {
                high = middle - 1;
            }
        }

        return low;
    }

    private int CarryByContent(int offset, bool forward)
    {
        var count = 0;
        var run = 0;
        for (var index = 0; index < offset; index++)
        {
            if (!char.IsWhiteSpace(_source[index]))
            {
                count++;
                run = index + 1;
            }
        }

        var target = 0;
        for (; count > 0; target++)
        {
            if (!char.IsWhiteSpace(_target[target]))
            {
                count--;
            }
        }

        if (forward && offset < _source.Length && !char.IsWhiteSpace(_source[offset]))
        {
            while (char.IsWhiteSpace(_target[target]))
            {
                target++;
            }

            return target;
        }

        var lines = 0;
        var lineStart = run;
        for (var index = run; index < offset; index++)
        {
            if (EndsLine(_source, index))
            {
                lines++;
                lineStart = index + 1;
            }
        }

        var end = target;
        while (end < _target.Length && char.IsWhiteSpace(_target[end]))
        {
            end++;
        }

        for (var index = target; lines > 0 && index < end; index++)
        {
            if (EndsLine(_target, index))
            {
                lines--;
                target = index + 1;
            }
        }

        if (lines > 0)
        {
            return end;
        }

        for (var column = offset - lineStart;
            column > 0 && target < end && _target[target] is not ('\r' or '\n');
            column--)
        {
            target++;
        }

        return target;
    }

    private static bool HasSameContent(string source, string target)
    {
        var index = 0;
        foreach (var character in source)
        {
            if (char.IsWhiteSpace(character))
            {
                continue;
            }

            while (index < target.Length && char.IsWhiteSpace(target[index]))
            {
                index++;
            }

            if (index == target.Length || target[index++] != character)
            {
                return false;
            }
        }

        return target.AsSpan(index).IsWhiteSpace();
    }

    private static bool EndsLine(string text, int index)
        => text[index] == '\n' || (text[index] == '\r' && (index + 1 == text.Length || text[index + 1] != '\n'));
}
