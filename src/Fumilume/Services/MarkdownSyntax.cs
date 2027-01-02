namespace Fumilume.Services;

internal enum MarkdownLineKind
{
    Blank,
    Fence,
    Heading,
    Rule,
    Quote,
    Bullet,
    Numbered,
    Text,
}

internal readonly record struct MarkdownLine(
    MarkdownLineKind Kind,
    string Content,
    int Indent,
    int Level = 0,
    int Number = 0,
    int ContentColumn = 0,
    char FenceMarker = '\0',
    int FenceLength = 0)
{
    public bool ContinuesBlock(bool inParagraph)
        => Kind == MarkdownLineKind.Text
           || (inParagraph
               && (Kind == MarkdownLineKind.Numbered && (Number != 1 || Content.Length == 0)
                   || Kind == MarkdownLineKind.Bullet && Content.Length == 0));
}

internal static class MarkdownSyntax
{
    private const int MinimumFenceLength = 3;

    private const int MaximumOrderedDigits = 9;

    private const int MaximumHeadingLevel = 6;

    private const int TabWidth = 4;

    public const int IndentedCodeColumns = 4;

    public static MarkdownLine ReadLine(string line)
    {
        var body = line.TrimStart(' ', '\t');
        var indent = Column(line, line.Length - body.Length);
        if (string.IsNullOrWhiteSpace(body))
        {
            return new MarkdownLine(MarkdownLineKind.Blank, string.Empty, indent);
        }

        if (TryReadOpeningFence(body, out var marker, out var length))
        {
            return new MarkdownLine(
                MarkdownLineKind.Fence, string.Empty, indent, FenceMarker: marker, FenceLength: length);
        }

        var level = CountRun(body, 0, '#');
        if (level is > 0 and <= MaximumHeadingLevel && IsMarkerEnd(body, level))
        {
            return new MarkdownLine(
                MarkdownLineKind.Heading, TrimClosingHashes(body[level..]).Trim(), indent, level);
        }

        if (IsRule(body))
        {
            return new MarkdownLine(MarkdownLineKind.Rule, string.Empty, indent);
        }

        if (body[0] == '>')
        {
            return new MarkdownLine(MarkdownLineKind.Quote, body, indent);
        }

        if (body[0] is '-' or '*' or '+' && IsMarkerEnd(body, 1))
        {
            return ReadItem(MarkdownLineKind.Bullet, body, indent, 1, 0);
        }

        if (TryReadOrderedMarker(body, out var digits, out _))
        {
            var number = int.Parse(body.AsSpan(0, digits), System.Globalization.CultureInfo.InvariantCulture);
            return ReadItem(MarkdownLineKind.Numbered, body, indent, digits + 1, number);
        }

        return new MarkdownLine(MarkdownLineKind.Text, line.Trim(), indent);
    }

    public static MarkdownLine InContainer(MarkdownLine read, string line, int column, bool isNested = false)
        => read.Kind == MarkdownLineKind.Heading && !isNested && read.Indent - column >= IndentedCodeColumns
            ? new MarkdownLine(MarkdownLineKind.Text, line.Trim(), read.Indent)
            : read;

    private static MarkdownLine ReadItem(MarkdownLineKind kind, string body, int indent, int markerLength, int number)
    {
        var start = markerLength;
        while (start < body.Length && body[start] is ' ' or '\t')
        {
            start++;
        }

        var contentColumn = indent;
        for (var position = 0; position < start; position++)
        {
            contentColumn = NextColumn(contentColumn, body[position]);
        }

        return new MarkdownLine(
            kind, body[start..].Trim(), indent, Number: number,
            ContentColumn: start == markerLength || start == body.Length ? indent + markerLength + 1 : contentColumn);
    }

    public static int Column(string line, int length)
    {
        var column = 0;
        for (var position = 0; position < length; position++)
        {
            column = NextColumn(column, line[position]);
        }

        return column;
    }

    public static int NextColumn(int column, char character)
        => character == '\t' ? column + TabWidth - column % TabWidth : column + 1;

    private static bool IsMarkerEnd(string body, int position)
        => position == body.Length || body[position] is ' ' or '\t';

    private static bool IsRule(string body)
    {
        var marker = body[0];
        if (marker is not ('-' or '*' or '_'))
        {
            return false;
        }

        var count = 0;
        foreach (var character in body)
        {
            if (character == marker)
            {
                count++;
            }
            else if (!char.IsWhiteSpace(character))
            {
                return false;
            }
        }

        return count >= MinimumFenceLength;
    }

    public static bool[] FindEscaped(string text)
    {
        var escaped = new bool[text.Length];
        for (var position = 1; position < text.Length; position++)
        {
            escaped[position] = text[position - 1] == '\\' && !escaped[position - 1];
        }

        return escaped;
    }

    public static bool TryReadOpeningFence(string content, out char marker, out int length)
    {
        marker = content.Length > 0 ? content[0] : '\0';
        length = marker is '`' or '~' ? CountRun(content, 0, marker) : 0;
        return length >= MinimumFenceLength && (marker != '`' || content.IndexOf('`', length) < 0);
    }

    public static bool IsClosingFence(string content, char marker, int openingLength)
    {
        var length = CountRun(content, 0, marker);
        return length >= openingLength && content.AsSpan(length).TrimStart(" \t").IsEmpty;
    }

    public static string TrimClosingHashes(string heading)
    {
        var title = heading.TrimEnd();
        var start = title.Length;
        while (start > 0 && title[start - 1] == '#')
        {
            start--;
        }

        if (start == title.Length || (start > 0 && title[start - 1] is not (' ' or '\t')))
        {
            return title;
        }

        return title[..start].TrimEnd();
    }

    public static bool TryReadOrderedMarker(string content, out int digits, out char delimiter)
    {
        digits = 0;
        while (digits < content.Length && char.IsAsciiDigit(content[digits]))
        {
            digits++;
        }

        delimiter = digits < content.Length ? content[digits] : '\0';
        return digits is > 0 and <= MaximumOrderedDigits
            && delimiter is '.' or ')'
            && (digits + 1 == content.Length || content[digits + 1] is ' ' or '\t');
    }

    public static Dictionary<int, int> FindCodeSpans(string text)
    {
        var runs = new List<(int Start, int Length)>();
        for (var offset = 0; offset < text.Length; offset++)
        {
            if (text[offset] == '`')
            {
                var length = CountRun(text, offset, '`');
                runs.Add((offset, length));
                offset += length - 1;
            }
        }

        var following = new Dictionary<int, int>();
        var closings = new int[runs.Count];
        var escaped = new int[runs.Count];
        var escapedPositions = runs.Count > 0 ? FindEscaped(text) : [];
        for (var index = runs.Count - 1; index >= 0; index--)
        {
            escaped[index] = escapedPositions[runs[index].Start] ? 1 : 0;
            var openingLength = runs[index].Length - escaped[index];
            closings[index] = following.GetValueOrDefault(openingLength, -1);
            following[runs[index].Length] = index;
        }

        var spans = new Dictionary<int, int>();
        for (var index = 0; index < runs.Count; index++)
        {
            if (closings[index] >= 0)
            {
                spans.Add(runs[index].Start + escaped[index], runs[closings[index]].Start);
                index = closings[index];
            }
        }

        return spans;
    }

    public static int CountRun(string text, int start, char value)
    {
        var count = 0;
        while (start + count < text.Length && text[start + count] == value)
        {
            count++;
        }

        return count;
    }
}
