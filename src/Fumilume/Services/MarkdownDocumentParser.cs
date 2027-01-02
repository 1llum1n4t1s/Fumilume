using System.Text;
using System.Text.RegularExpressions;
using Fumilume.Models;

namespace Fumilume.Services;

public enum MarkdownBlockKind
{
    Heading,
    Paragraph,
    Bullet,
    Numbered,
    Quote,
    Code,
    Rule,
    Table,
}

public enum MarkdownColumnAlignment
{
    Left,
    Center,
    Right,
}

public sealed record MarkdownTable(
    IReadOnlyList<IReadOnlyList<string>> Rows,
    IReadOnlyList<MarkdownColumnAlignment> Alignments);

public sealed record MarkdownBlock(
    MarkdownBlockKind Kind,
    string Text,
    int Level = 0,
    int Number = 0,
    MarkdownTable? Table = null);

internal sealed class MarkdownOutline
{
    public List<(int Line, int Level, string Title)> Headings { get; } = [];

    public List<(int Start, int End)> LiteralLines { get; } = [];

    public int FrontMatterEnd { get; set; }
}

public static class MarkdownDocumentParser
{
    public static IReadOnlyList<MarkdownBlock> Parse(string? markdown) => Read(markdown, null);

    internal static MarkdownOutline ReadOutline(string text)
    {
        var outline = new MarkdownOutline();
        Read(text, outline);
        return outline;
    }

    private static List<MarkdownBlock> Read(string? markdown, MarkdownOutline? outline)
    {
        var blocks = new List<MarkdownBlock>();
        var lines = DocumentNewLines.EnumerateLines(markdown ?? string.Empty).ToList();
        var frontMatterEnd = CountFrontMatterLines(lines);
        if (frontMatterEnd > 0)
        {
            ReadSection(lines.GetRange(0, frontMatterEnd), 0, blocks, outline);
            lines.RemoveRange(0, frontMatterEnd);
        }

        if (outline is not null)
        {
            outline.FrontMatterEnd = frontMatterEnd;
        }

        ReadSection(lines, frontMatterEnd, blocks, outline);
        return blocks;
    }

    private static int CountFrontMatterLines(List<string> lines)
    {
        if (lines.Count == 0 || lines[0].Trim() != "---")
        {
            return 0;
        }

        var hasEntry = false;
        for (var index = 1; index < lines.Count; index++)
        {
            var line = lines[index];
            if (line.TrimEnd() is "---" or "...")
            {
                return index + 1;
            }

            if (IsBlankOrComment(line))
            {
                continue;
            }

            if (char.IsWhiteSpace(line[0]) ? !hasEntry && !IsMapping(line) : !IsTopLevelYaml(line, hasEntry))
            {
                return 0;
            }

            hasEntry = true;
        }

        return 0;
    }

    private static bool IsBlankOrComment(string line) => line.TrimStart() is "" or ['#', ..];

    private static bool IsTopLevelYaml(string line, bool hasEntry)
        => IsMapping(line) || (hasEntry && (line[0] is '}' or ']' || line.TrimEnd() == "-" || line.StartsWith("- ", StringComparison.Ordinal)));

    private static bool IsMapping(string line)
    {
        var read = MarkdownSyntax.ReadLine(line);
        if (read.Kind != MarkdownLineKind.Text)
        {
            return false;
        }

        if (read.Content[0] == '{')
        {
            return true;
        }

        for (var position = 1; position < read.Content.Length; position++)
        {
            if (read.Content[position] == ':'
                && (position + 1 == read.Content.Length || read.Content[position + 1] is ' ' or '\t'))
            {
                return true;
            }
        }

        return false;
    }

    private static void ReadSection(
        List<string> lines, int firstLine, List<MarkdownBlock> blocks, MarkdownOutline? outline)
    {
        Func<string, string> inline = outline is null ? StripInlineMarkup : static text => text;
        var pending = new PendingUnit();
        var fence = new FenceReader();
        var nestedMarkers = 0;
        var nestedLine = -1;
        var columns = new ItemColumns();
        var closings = new FenceClosings();
        var fenceStart = 0;
        for (var index = 0; index < lines.Count; index++)
        {
            closings.Add(index, 0, lines[index].TrimStart());
        }

        closings.Seal();
        for (var lineIndex = 0; lineIndex < lines.Count; lineIndex++)
        {
            var line = lines[lineIndex];
            if (fence.IsOpen)
            {
                if (!fence.IsOutsideContainer(line))
                {
                    if (fence.Closes(line))
                    {
                        AddCode(fence.Close());
                        AddLiteralLines(fenceStart, lineIndex + 1);
                    }
                    else
                    {
                        fence.Append(line);
                    }

                    continue;
                }

                AddUnclosedCode(lineIndex);
            }

            var current = MarkdownSyntax.ReadLine(line);
            current = MarkdownSyntax.InContainer(current, line, columns.At(current.Indent));
            var tableStart = lineIndex;
            if (current.Kind == MarkdownLineKind.Text && TryReadTable(lines, ref lineIndex, inline, out var table))
            {
                FlushPending();
                for (var row = tableStart; row <= lineIndex; row++)
                {
                    columns.Leave(MarkdownSyntax.ReadLine(lines[row]));
                }

                AddLiteralLines(tableStart, lineIndex + 1);
                blocks.Add(new MarkdownBlock(MarkdownBlockKind.Table, string.Empty, Table: table));
                continue;
            }

            if (pending.Accepts(current, lazy: false))
            {
                pending.Continue(line.Trim(), ' ');
                continue;
            }

            FlushPending();
            columns.Leave(current);

            switch (current.Kind)
            {
                case MarkdownLineKind.Fence:
                    fenceStart = lineIndex;
                    fence.Open(current, current.Indent, columns.Current,
                        closings.Exists(lineIndex, 0, current.FenceMarker, current.FenceLength));
                    break;
                case MarkdownLineKind.Heading:
                    outline?.Headings.Add((firstLine + lineIndex + 1, current.Level, current.Content));
                    blocks.Add(new MarkdownBlock(
                        MarkdownBlockKind.Heading, inline(current.Content), current.Level));
                    break;
                case MarkdownLineKind.Rule:
                    blocks.Add(new MarkdownBlock(MarkdownBlockKind.Rule, string.Empty));
                    break;
                case MarkdownLineKind.Quote:
                    blocks.Add(ReadQuote(lines, ref lineIndex, inline));
                    break;
                case MarkdownLineKind.Bullet:
                    StartItem(MarkdownBlockKind.Bullet, current, ref lineIndex);
                    break;
                case MarkdownLineKind.Numbered:
                    StartItem(MarkdownBlockKind.Numbered, current, ref lineIndex);
                    break;
                case MarkdownLineKind.Text:
                    pending.Start(MarkdownBlockKind.Paragraph, current.Content, contentColumn: columns.Current);
                    break;
            }
        }

        FlushPending();
        AddUnclosedCode(lines.Count);

        void AddLiteralLines(int start, int end) => outline?.LiteralLines.Add((firstLine + start, firstLine + end));

        void StartItem(MarkdownBlockKind kind, MarkdownLine item, ref int index)
        {
            columns.Enter(item.ContentColumn);
            var nested = MarkdownSyntax.ReadLine(item.Content);
            if (nested.Kind == MarkdownLineKind.Fence)
            {
                pending.Start(kind, string.Empty, item.Number);
                FlushPending();
                fenceStart = index;
                fence.Open(nested, item.ContentColumn, item.ContentColumn,
                    closings.Exists(index, 0, nested.FenceMarker, nested.FenceLength));
                return;
            }

            nestedMarkers = nestedLine == index ? nestedMarkers : 0;
            if (IsNestedBlock(nested) && nestedMarkers < MaximumNestedMarkers)
            {
                pending.Start(kind, string.Empty, item.Number);
                FlushPending();
                nestedMarkers++;
                nestedLine = index;
                lines[index] = new string(' ', item.ContentColumn) + item.Content;
                index--;
                return;
            }

            pending.Start(kind, item.Content, item.Number, contentColumn: item.ContentColumn);
        }

        void FlushPending()
        {
            if (pending.IsOpen)
            {
                blocks.Add(new MarkdownBlock(pending.Kind, inline(pending.Take()), Number: pending.Number));
            }
        }

        void AddCode(string code) => blocks.Add(new MarkdownBlock(MarkdownBlockKind.Code, code));

        void AddUnclosedCode(int end)
        {
            if (fence.IsOpen)
            {
                AddLiteralLines(fenceStart, end);
                if (fence.HasContent)
                {
                    AddCode(fence.Close());
                }
            }

            fence.Close();
        }
    }

    private const int MaximumNestedMarkers = 8;

    private static bool IsNestedBlock(MarkdownLine line)
        => line.Kind is MarkdownLineKind.Bullet or MarkdownLineKind.Numbered
            or MarkdownLineKind.Heading or MarkdownLineKind.Quote or MarkdownLineKind.Rule;

    private static MarkdownBlock ReadQuote(List<string> lines, ref int index, Func<string, string> inline)
    {
        var closings = new FenceClosings();
        var closingsEnd = index;
        var output = new List<string>();
        var unit = new PendingUnit();
        var fence = new FenceReader();
        var depth = 0;
        var columns = new ItemColumns();
        for (; index < lines.Count; index++)
        {
            var level = ReadQuoteMarkers(lines[index], fence.IsOpen ? depth : int.MaxValue, out var inner);
            if (level == 0)
            {
                var lazy = MarkdownSyntax.ReadLine(lines[index]);
                if (unit.Accepts(lazy, lazy: true))
                {
                    unit.Continue(lines[index].Trim(), ' ');
                    continue;
                }

                break;
            }

            if (fence.IsOpen)
            {
                if (level == depth && !fence.IsOutsideContainer(inner))
                {
                    if (fence.Closes(inner))
                    {
                        AddCode();
                    }
                    else
                    {
                        fence.Append(inner);
                    }

                    continue;
                }

                AddCode();
                level = ReadQuoteMarkers(lines[index], int.MaxValue, out inner);
            }

            var current = MarkdownSyntax.ReadLine(inner);
            current = MarkdownSyntax.InContainer(current, inner, 0, isNested: columns.Current > 0);
            if (level <= depth && unit.Accepts(current, lazy: level < depth))
            {
                unit.Continue(level < depth ? inner.Trim() : inner.TrimEnd(), level < depth ? ' ' : '\n');
                continue;
            }

            FlushUnit();
            if (level != depth)
            {
                columns.Clear();
            }

            columns.Leave(current);
            depth = level;
            var indent = inner[..(inner.Length - inner.TrimStart(' ', '\t').Length)];
            switch (current.Kind)
            {
                case MarkdownLineKind.Blank:
                    if (output.Count > 0 && output[^1].Length > 0)
                    {
                        output.Add(string.Empty);
                    }

                    break;
                case MarkdownLineKind.Fence:
                    fence.Open(current, current.Indent, columns.Current, HasClosing(current, index));
                    break;
                case MarkdownLineKind.Heading:
                    output.Add(inline(current.Content));
                    break;
                case MarkdownLineKind.Rule:
                    output.Add("───");
                    break;
                case MarkdownLineKind.Bullet:
                    StartItem(indent + "•  ", current, index);
                    break;
                case MarkdownLineKind.Numbered:
                    StartItem($"{indent}{current.Number}.  ", current, index);
                    break;
                case MarkdownLineKind.Text
                    when columns.Current == 0 && current.Indent >= MarkdownSyntax.IndentedCodeColumns:
                    output.Add(inner.TrimEnd());
                    break;
                case MarkdownLineKind.Text:
                    unit.Start(MarkdownBlockKind.Paragraph, inner.TrimEnd());
                    break;
            }
        }

        index--;
        if (fence.IsOpen)
        {
            AddCode();
        }

        FlushUnit();
        while (output.Count > 0 && output[^1].Length == 0)
        {
            output.RemoveAt(output.Count - 1);
        }

        return new MarkdownBlock(MarkdownBlockKind.Quote, string.Join('\n', output));

        void StartItem(string prefix, MarkdownLine item, int line)
        {
            columns.Enter(item.ContentColumn);
            var nested = MarkdownSyntax.ReadLine(item.Content);
            for (var count = 0; count < MaximumNestedMarkers
                 && nested.Kind is MarkdownLineKind.Bullet or MarkdownLineKind.Numbered; count++)
            {
                output.Add(prefix.TrimEnd());
                prefix = new string(' ', item.ContentColumn)
                    + (nested.Kind == MarkdownLineKind.Bullet ? "•  " : $"{nested.Number}.  ");
                item = nested with { ContentColumn = item.ContentColumn + nested.ContentColumn };
                columns.Enter(item.ContentColumn);
                nested = MarkdownSyntax.ReadLine(item.Content);
            }

            switch (nested.Kind)
            {
                case MarkdownLineKind.Fence:
                    output.Add(prefix.TrimEnd());
                    fence.Open(nested, item.ContentColumn, item.ContentColumn, HasClosing(nested, line));
                    break;
                case MarkdownLineKind.Heading:
                    output.Add(prefix + inline(nested.Content));
                    break;
                default:
                    unit.Start(MarkdownBlockKind.Bullet, item.Content, prefix: prefix, contentColumn: item.ContentColumn);
                    break;
            }
        }

        bool HasClosing(MarkdownLine opening, int line)
        {
            if (line >= closingsEnd)
            {
                closings = new FenceClosings();
                for (closingsEnd = line; closingsEnd < lines.Count; closingsEnd++)
                {
                    var level = ReadQuoteMarkers(lines[closingsEnd], int.MaxValue, out var inner);
                    if (level == 0)
                    {
                        break;
                    }

                    closings.Add(closingsEnd, level, inner.TrimStart());
                }

                closings.Seal();
            }

            return closings.Exists(line, depth, opening.FenceMarker, opening.FenceLength);
        }

        void FlushUnit()
        {
            if (unit.IsOpen)
            {
                var prefix = unit.Prefix;
                output.Add((prefix + inline(unit.Take())).TrimEnd());
            }
        }

        void AddCode()
        {
            var hasContent = fence.HasContent;
            var code = fence.Close();
            if (hasContent)
            {
                output.Add(code.ReplaceLineEndings("\n"));
            }
        }
    }

    private static int ReadQuoteMarkers(string line, int maximum, out string inner)
    {
        var position = 0;
        var level = 0;
        while (level < maximum)
        {
            var next = position;
            while (next < line.Length && line[next] is ' ' or '\t')
            {
                next++;
            }

            if (next >= line.Length || line[next] != '>')
            {
                break;
            }

            position = next + 1;
            if (position < line.Length && line[position] is ' ' or '\t')
            {
                position++;
            }

            level++;
        }

        inner = line[position..];
        return level;
    }

    private sealed class PendingUnit
    {
        private readonly StringBuilder _text = new();

        private int _contentColumn;

        public bool IsOpen { get; private set; }

        public MarkdownBlockKind Kind { get; private set; }

        public int Number { get; private set; }

        public string Prefix { get; private set; } = string.Empty;

        public bool Accepts(MarkdownLine line, bool lazy)
        {
            if (!IsOpen)
            {
                return false;
            }

            var insideContent = !lazy && line.Indent >= _contentColumn;
            var hasParagraph = _text.Length > 0;
            return (hasParagraph || (insideContent && Kind != MarkdownBlockKind.Paragraph))
                   && line.ContinuesBlock(hasParagraph && insideContent);
        }

        public void Start(MarkdownBlockKind kind, string text, int number = 0, string prefix = "",
            int contentColumn = 0)
        {
            _contentColumn = contentColumn;
            IsOpen = true;
            Kind = kind;
            Number = number;
            Prefix = prefix;
            _text.Clear().Append(text);
        }

        public void Continue(string text, char separator)
        {
            var backslashes = 0;
            while (backslashes < _text.Length && _text[_text.Length - 1 - backslashes] == '\\')
            {
                backslashes++;
            }

            if (_text.Length > 0)
            {
                _text.Append(backslashes % 2 == 1 ? '\n' : separator);
            }

            _text.Append(text);
        }

        public string Take()
        {
            IsOpen = false;
            var text = _text.ToString();
            _text.Clear();
            return text;
        }
    }

    private sealed class ItemColumns
    {
        private readonly List<int> _columns = [];

        public int Current => _columns.Count > 0 ? _columns[^1] : 0;

        public void Enter(int column) => _columns.Add(column);

        public void Clear() => _columns.Clear();

        public void Leave(MarkdownLine line)
        {
            while (line.Kind != MarkdownLineKind.Blank && line.Indent < Current)
            {
                _columns.RemoveAt(_columns.Count - 1);
            }
        }

        public int At(int indent)
        {
            var found = _columns.BinarySearch(indent);
            var position = found >= 0 ? found : ~found - 1;
            return position >= 0 ? _columns[position] : 0;
        }
    }

    private sealed class FenceClosings
    {
        private readonly Dictionary<(int Level, char Marker), List<(int Line, int Length)>> _closings = [];

        public void Add(int line, int level, string content)
        {
            if (content.Length == 0 || content[0] is not ('`' or '~'))
            {
                return;
            }

            var length = MarkdownSyntax.CountRun(content, 0, content[0]);
            if (!MarkdownSyntax.IsClosingFence(content, content[0], length))
            {
                return;
            }

            if (!_closings.TryGetValue((level, content[0]), out var found))
            {
                _closings.Add((level, content[0]), found = []);
            }

            found.Add((line, length));
        }

        public void Seal()
        {
            foreach (var found in _closings.Values)
            {
                for (var index = found.Count - 2; index >= 0; index--)
                {
                    found[index] = (found[index].Line, Math.Max(found[index].Length, found[index + 1].Length));
                }
            }
        }

        public bool Exists(int openingLine, int level, char marker, int length)
        {
            if (!_closings.TryGetValue((level, marker), out var found))
            {
                return false;
            }

            var position = found.BinarySearch((openingLine, int.MaxValue));
            position = position >= 0 ? position + 1 : ~position;
            return position < found.Count && found[position].Length >= length;
        }
    }

    private sealed class FenceReader
    {
        private readonly StringBuilder _code = new();
        private char _marker;
        private int _length;
        private int _indent;
        private int _containerColumn;

        public bool IsOpen => _length > 0;

        public bool HasContent => _code.Length > 0;

        public void Open(MarkdownLine opening, int indent, int containerColumn, bool hasClosing)
        {
            _marker = opening.FenceMarker;
            _length = opening.FenceLength;
            _indent = indent;
            _containerColumn = hasClosing ? 0 : containerColumn;
        }

        public bool IsOutsideContainer(string line)
            => _containerColumn > 0
               && !string.IsNullOrWhiteSpace(line)
               && MarkdownSyntax.Column(line, CountIndent(line, _containerColumn)) < _containerColumn;

        public bool Closes(string line)
            => MarkdownSyntax.IsClosingFence(line.TrimStart(), _marker, _length);

        public void Append(string line)
            => _code.AppendLine(line[CountIndent(line, _indent)..]);

        public string Close()
        {
            var code = _code.ToString().TrimEnd('\r', '\n');
            _code.Clear();
            _length = 0;
            return code;
        }

        private static int CountIndent(string line, int maximumColumn)
        {
            var count = 0;
            var column = 0;
            while (column < maximumColumn && count < line.Length && line[count] is ' ' or '\t')
            {
                column = MarkdownSyntax.NextColumn(column, line[count]);
                count++;
            }

            return count;
        }
    }

    private const int MaximumTableRows = 5000;

    private static bool TryReadTable(List<string> lines, ref int index, Func<string, string> inline,
        out MarkdownTable? table)
    {
        table = null;
        if (index + 1 >= lines.Count || !lines[index].Contains('|'))
        {
            return false;
        }

        var header = SplitTableRow(lines[index]);
        var delimiters = SplitTableRow(lines[index + 1]);
        if (header.Count == 0 || header.Count != delimiters.Count
            || !delimiters.All(IsDelimiterCell))
        {
            return false;
        }

        var alignments = delimiters.Select(cell =>
        {
            var left = cell.StartsWith(':');
            var right = cell.EndsWith(':');
            return left && right ? MarkdownColumnAlignment.Center
                : right ? MarkdownColumnAlignment.Right
                : MarkdownColumnAlignment.Left;
        }).ToArray();

        var rows = new List<IReadOnlyList<string>> { NormalizeRow(header, alignments.Length, inline) };
        var next = index + 2;
        while (next < lines.Count && rows.Count < MaximumTableRows
            && lines[next].Contains('|') && MarkdownSyntax.ReadLine(lines[next]).Kind == MarkdownLineKind.Text)
        {
            rows.Add(NormalizeRow(SplitTableRow(lines[next]), alignments.Length, inline));
            next++;
        }

        index = next - 1;
        table = new MarkdownTable(rows, alignments);
        return true;
    }

    private static IReadOnlyList<string> NormalizeRow(List<string> cells, int count, Func<string, string> inline)
    {
        var row = new string[count];
        for (var column = 0; column < count; column++)
        {
            row[column] = column < cells.Count ? inline(cells[column]) : string.Empty;
        }

        return row;
    }

    private static bool IsDelimiterCell(string cell)
    {
        var body = cell.Trim(':');
        return body.Length >= 1 && body.All(character => character == '-');
    }

    private static List<string> SplitTableRow(string line)
    {
        var text = line.Trim();
        var cells = new List<string>();
        var cell = new StringBuilder();
        var codeSpans = MarkdownSyntax.FindCodeSpans(text);
        var codeEnd = -1;
        for (var position = 0; position < text.Length; position++)
        {
            var character = text[position];
            if (codeSpans.TryGetValue(position, out var closing))
            {
                codeEnd = closing;
            }

            if (character == '\\' && position + 1 < text.Length && text[position + 1] == '|')
            {
                cell.Append('|');
                position++;
            }
            else if (character == '|' && position > codeEnd)
            {
                cells.Add(cell.ToString().Trim());
                cell.Clear();
            }
            else
            {
                cell.Append(character);
            }
        }

        cells.Add(cell.ToString().Trim());
        if (text.StartsWith('|') && cells.Count > 0)
        {
            cells.RemoveAt(0);
        }

        if (text.EndsWith('|') && !text.EndsWith("\\|", StringComparison.Ordinal) && cells.Count > 0)
        {
            cells.RemoveAt(cells.Count - 1);
        }

        return cells;
    }

    internal static string StripInlineMarkup(string text)
    {
        var result = new StringBuilder(text.Length);
        var codeSpans = MarkdownSyntax.FindCodeSpans(text);
        var links = FindLinks(text, codeSpans);
        var targets = new Dictionary<int, int>();
        var emphasis = new EmphasisMarkers();
        for (var index = 0; index < text.Length; index++)
        {
            if (targets.TryGetValue(index, out var targetEnd))
            {
                index = targetEnd;
                continue;
            }

            if (IsEscape(text, index))
            {
                result.Append(text[++index]);
                continue;
            }

            if (TryReadAutolink(text, index, out var autolinkLength))
            {
                result.Append(text, index, autolinkLength);
                index += autolinkLength - 1;
                continue;
            }

            if (codeSpans.TryGetValue(index, out var closing))
            {
                var ticks = MarkdownSyntax.CountRun(text, index, '`');
                result.Append(text[(index + ticks)..closing].Replace("\\\n", "\\ ", StringComparison.Ordinal));
                index = closing + ticks - 1;
                continue;
            }

            if (text[index] is '`' or '*' or '_')
            {
                var length = MarkdownSyntax.CountRun(text, index, text[index]);
                if (text[index] != '`')
                {
                    emphasis.Add(text, index, length, result.Length);
                }

                result.Append(text[index], length);
                index += length - 1;
                continue;
            }

            if (text[index] == '[' && links.TryGetValue(index, out var link))
            {
                targets[link.Close] = link.End;
                continue;
            }

            if (text[index] == '!' && links.TryGetValue(index + 1, out var image))
            {
                targets[image.Close] = image.End;
                result.Append("画像: ");
                index++;
                continue;
            }

            result.Append(text[index]);
        }

        return emphasis.RemovePaired(result);
    }

    private static bool IsEscape(string text, int index)
        => text[index] == '\\' && index + 1 < text.Length
           && char.IsAscii(text[index + 1])
           && (text[index + 1] == '\n' || char.IsPunctuation(text[index + 1]) || char.IsSymbol(text[index + 1]));

    private static bool TryReadAutolink(string text, int index, out int length)
    {
        var match = text[index] == '<' ? AutolinkPattern.Match(text, index) : Match.Empty;
        length = match.Length;
        return match.Success;
    }

    private static readonly Regex AutolinkPattern = new(
        @"\G<(?:[A-Za-z][A-Za-z0-9+.\-]{1,31}:[^<>\x00-\x20]*|[A-Za-z0-9.!#$%&'*+/=?^_`{|}~\-]+@[A-Za-z0-9.\-]+)>",
        RegexOptions.CultureInvariant);

    private static Dictionary<int, (int Close, int End)> FindLinks(string text, Dictionary<int, int> codeSpans)
    {
        var brackets = new Stack<int>();
        var labels = new List<(int Open, int Close)>();
        for (var index = 0; index < text.Length; index++)
        {
            if (codeSpans.TryGetValue(index, out var closing))
            {
                index = closing + MarkdownSyntax.CountRun(text, index, '`') - 1;
            }
            else if (IsEscape(text, index))
            {
                index++;
            }
            else if (TryReadAutolink(text, index, out var length))
            {
                index += length - 1;
            }
            else if (text[index] == '[')
            {
                brackets.Push(index);
            }
            else if (text[index] == ']' && brackets.TryPop(out var bracket))
            {
                labels.Add((bracket, index));
            }
        }

        var links = new Dictionary<int, (int Close, int End)>();
        var targets = new LinkTargetReader(text);
        foreach (var (open, close) in labels)
        {
            if (targets.TryRead(close + 1, out var end))
            {
                links[open] = (close, end);
            }
        }

        return links;
    }

    private sealed class LinkTargetReader
    {
        private readonly string _text;
        private readonly int[] _nextWord;
        private readonly int[] _nextSpace;
        private readonly int[] _closingParenthesis;
        private readonly int[] _nextAngle;
        private readonly int[] _nextDoubleQuote;
        private readonly int[] _nextSingleQuote;
        private readonly int[] _nextTitleParenthesis;

        public LinkTargetReader(string text)
        {
            _text = text;
            var escaped = MarkdownSyntax.FindEscaped(text);
            _nextWord = Following(character => !char.IsWhiteSpace(character));
            _nextSpace = Following(char.IsWhiteSpace);
            _nextAngle = Following(character => character is '<' or '>' or '\n', escaped);
            _nextDoubleQuote = Following(character => character == '"', escaped);
            _nextSingleQuote = Following(character => character == '\'', escaped);
            _nextTitleParenthesis = Following(character => character == ')', escaped);
            _closingParenthesis = new int[text.Length];
            Array.Fill(_closingParenthesis, text.Length);
            var openings = new Stack<int>();
            for (var index = 0; index < text.Length; index++)
            {
                if (escaped[index])
                {
                    continue;
                }

                if (text[index] == '(')
                {
                    openings.Push(index);
                }
                else if (text[index] == ')' && openings.TryPop(out var opening))
                {
                    _closingParenthesis[opening] = index;
                }
            }
        }

        public bool TryRead(int opening, out int end)
        {
            end = 0;
            if (opening >= _text.Length || _text[opening] != '(')
            {
                return false;
            }

            var start = _nextWord[opening + 1];
            int position;
            if (start < _text.Length && _text[start] == '<')
            {
                var angle = _nextAngle[start + 1];
                if (angle >= _text.Length || _text[angle] != '>')
                {
                    return false;
                }

                position = angle + 1;
            }
            else
            {
                position = Math.Min(_nextSpace[start], _closingParenthesis[opening]);
            }

            var next = _nextWord[position];
            if (next > position && next < _text.Length && _text[next] is '"' or '\'' or '(')
            {
                var titleEnds = _text[next] == '"' ? _nextDoubleQuote
                    : _text[next] == '\'' ? _nextSingleQuote
                    : _nextTitleParenthesis;
                var titleEnd = titleEnds[next + 1];
                if (titleEnd >= _text.Length)
                {
                    return false;
                }

                next = _nextWord[titleEnd + 1];
            }

            end = next;
            return next < _text.Length && _text[next] == ')';
        }

        private int[] Following(Func<char, bool> matches, bool[]? excluded = null)
        {
            var following = new int[_text.Length + 2];
            following[_text.Length] = following[_text.Length + 1] = _text.Length;
            for (var index = _text.Length - 1; index >= 0; index--)
            {
                following[index] = matches(_text[index]) && (excluded is null || !excluded[index])
                    ? index
                    : following[index + 1];
            }

            return following;
        }
    }

    private sealed class EmphasisMarkers
    {
        private readonly List<Run> _runs = [];
        private readonly List<Run> _stars = [];
        private readonly List<Run> _underscores = [];
        private const int MaximumOpenerSearch = 16;

        public void Add(string source, int start, int length, int outputStart)
        {
            var marker = source[start];
            var previous = start > 0 ? source[start - 1] : ' ';
            var next = start + length < source.Length ? source[start + length] : ' ';
            var canOpen = !char.IsWhiteSpace(next) && (marker == '*' || !char.IsLetterOrDigit(previous));
            var canClose = !char.IsWhiteSpace(previous) && (marker == '*' || !char.IsLetterOrDigit(next));
            var run = new Run(outputStart, length, canOpen && canClose);
            _runs.Add(run);

            var (openers, others) = marker == '*' ? (_stars, _underscores) : (_underscores, _stars);
            while (canClose && run.Remaining > 0 && FindOpener(openers, run) is var found and >= 0)
            {
                openers.RemoveRange(found + 1, openers.Count - found - 1);
                var opener = openers[found];
                var paired = Math.Min(opener.Remaining, run.Remaining);
                opener.Remaining -= paired;
                run.Remaining -= paired;
                while (others.Count > 0 && others[^1].Start > opener.Start)
                {
                    others.RemoveAt(others.Count - 1);
                }

                if (opener.Remaining == 0)
                {
                    openers.RemoveAt(found);
                }
            }

            if (canOpen && run.Remaining > 0)
            {
                openers.Add(run);
            }
        }

        private static int FindOpener(List<Run> openers, Run closer)
        {
            for (var index = openers.Count - 1; index >= 0 && index >= openers.Count - MaximumOpenerSearch; index--)
            {
                var opener = openers[index];
                var splitsLongerRun = (opener.OpensAndCloses || closer.OpensAndCloses)
                    && (opener.Length + closer.Length) % 3 == 0
                    && (opener.Length % 3 != 0 || closer.Length % 3 != 0);
                if (!splitsLongerRun)
                {
                    return index;
                }
            }

            return -1;
        }

        public string RemovePaired(StringBuilder output)
        {
            var text = output.ToString();
            var result = new StringBuilder(text.Length);
            var copied = 0;
            foreach (var run in _runs)
            {
                result.Append(text, copied, run.Start - copied);
                result.Append(text, run.Start, run.Remaining);
                copied = run.Start + run.Length;
            }

            return result.Append(text, copied, text.Length - copied).ToString();
        }

        private sealed class Run(int start, int length, bool opensAndCloses)
        {
            public bool OpensAndCloses { get; } = opensAndCloses;

            public int Start { get; } = start;

            public int Length { get; } = length;

            public int Remaining { get; set; } = length;
        }
    }
}
