using System.Text.RegularExpressions;
using Fumilume.ViewModels;

namespace Fumilume.Tests;

public sealed partial class TextCarryTests
{
    private const int MostLines = 3;
    private static readonly string[] LineKinds = ["", "a", " 😀"];
    private static readonly string[][] Terminators = [["\n"], ["\r\n"], ["\r\n", "\n"]];

    [Theory]
    [InlineData("aaa\nbbb\nccc", "aaa\nXXXXX\nccc", 2, false, 2)]
    [InlineData("aaa\nbbb\nccc", "aaa\nXXXXX\nccc", 9, false, 11)]
    [InlineData("a\nb", "new\na\nb", 2, true, 6)]
    [InlineData("{\"a\":1,\"b\":2}", "{\n  \"a\": 1,\n  \"b\": 2\n}", 7, true, 14)]
    [InlineData("dup\nkey\ndup\nz", "new\ndup\nkey\ndup\nzz", 9, false, 13)]
    [InlineData("one\r\ntwo\r\nthree\r\n", "zero\r\none\r\ntwo\r\nTHREE\r\n", 6, false, 12)]
    [InlineData("abc", "", 2, false, 0)]
    [InlineData("abc", "", 3, true, 0)]
    [InlineData("", "r1\nr2\nr3\n", 0, false, 0)]
    [InlineData("", "r1\nr2\nr3\n", 0, true, 0)]
    [InlineData("a\nb\n", "a\nb\nc\nd\n", 4, false, 4)]
    [InlineData("a\nb\n", "a\nb\nc\nd\n", 4, true, 4)]
    [InlineData("one\ntwo\nbbb\nccc", "ONE\ntwo\nbbb\nNEW\nccc", 8, true, 8)]
    [InlineData("one\ntwo\nbbb\nccc", "ONE\ntwo\nbbb\nNEW\nccc", 11, false, 11)]
    [InlineData("abc", "a😀", 2, false, 1)]
    [InlineData("x\nlast", "x\nlast\nmore", 2, true, 2)]
    public void CarriesAnOffsetToTheMatchingPlace(string source, string target, int offset, bool forward, int expected)
        => Assert.Equal(expected, new TextCarry(source, target).Carry(offset, forward));


    [Theory]
    [InlineData("0 1 2 3 4 5 6 7 8 9", "9 0 1 2 3 4 5 6 7 8", 3, 4)]
    [InlineData("0 1 2 3 4 5 6 7 8 9", "5 6 7 8 9 0 1 2 3 4", 7, 2)]
    [InlineData("0 1 2 3 4 5 6 7 8 9", "6 7 8 9 3 4 5 0 1 2", 7, 7)]
    [InlineData("0 1 2 3 4 5 6 7 8 9", "9 8 7 6 5 4 3 2 1 0", 7, 7)]
    [InlineData("0 1 2 3 4 5 6 7", "4 5 6 7 0 1 2 3", 5, 1)]
    [InlineData("0 1 2 3 4 5", "x 4 y z 1 w", 4, 1)]
    [InlineData("0 1 2 3 4 5", "x 4 y 2 z 0", 2, 2)]
    public void FollowsMovedLinesOnlyWhileHalfOfThemStayInOrder(string source, string target, int line, int expected)
    {
        static string Lines(string words) => string.Concat(words.Split(' ').Select(word => $"row {word};\n"));
        var from = Lines(source);
        var to = Lines(target);
        var carried = new TextCarry(from, to).Carry(from.IndexOf($"row {source.Split(' ')[line]};", StringComparison.Ordinal), true);

        Assert.Equal(expected, to.AsSpan(0, carried).Count('\n'));
    }

    [Fact]
    public void EverySmallPairKeepsUnchangedLinesAndTheOrderOfPositions()
    {
        var documents = SmallDocuments().Select(Describe).ToArray();
        foreach (var source in documents)
        {
            foreach (var target in documents)
            {
                Check(source, target);
            }
        }
    }

    [GeneratedRegex("\r\n|\r|\n")]
    private static partial Regex NewLine();

    private static IEnumerable<string> SmallDocuments()
    {
        List<string[]> contents = [[]];
        for (var count = 0; count < contents.Count; count++)
        {
            if (contents[count].Length < MostLines)
            {
                contents.AddRange(LineKinds.Select(kind => (string[])[.. contents[count], kind]));
            }
        }

        return contents.SelectMany(lines => Terminators.SelectMany(terminators => new[] { false, true }.Select(ended =>
        {
            var text = string.Concat(lines.Select((line, index)
                => index == lines.Length - 1 && !ended ? line : line + terminators[index % terminators.Length]));
            return text;
        }))).Distinct();
    }

    private static (string Text, List<(int Start, string Content)> Lines, int[] Offsets) Describe(string text)
    {
        var lines = new List<(int Start, string Content)>();
        var start = 0;
        foreach (Match end in NewLine().Matches(text))
        {
            lines.Add((start, text[start..end.Index]));
            start = end.Index + end.Length;
        }

        if (start < text.Length)
        {
            lines.Add((start, text[start..]));
        }

        var offsets = Enumerable.Range(0, text.Length + 1).Where(offset => !Splits(text, offset)).ToArray();
        return (text, lines, offsets);
    }

    private static bool Splits(string text, int offset)
        => offset > 0 && offset < text.Length
            && (char.IsLowSurrogate(text[offset]) || (text[offset - 1] == '\r' && text[offset] == '\n'));

    private static void Check(
        (string Text, List<(int Start, string Content)> Lines, int[] Offsets) source,
        (string Text, List<(int Start, string Content)> Lines, int[] Offsets) target)
    {
        var carry = new TextCarry(source.Text, target.Text);
        var shorter = Math.Min(source.Lines.Count, target.Lines.Count);
        var head = 0;
        while (head < shorter && source.Lines[head].Content == target.Lines[head].Content)
        {
            head++;
        }

        var tail = 0;
        while (tail < shorter - head && source.Lines[^(tail + 1)].Content == target.Lines[^(tail + 1)].Content)
        {
            tail++;
        }

        foreach (var forward in (bool[])[false, true])
        {
            var previous = 0;
            foreach (var offset in source.Offsets)
            {
                var carried = carry.Carry(offset, forward);
                if (carried < previous || carried > target.Text.Length || Splits(target.Text, carried)
                    || (source.Text == target.Text && carried != offset))
                {
                    Assert.Fail(Report(source.Text, target.Text, offset, forward, carried));
                }

                previous = carried;
            }

            for (var line = 0; line < source.Lines.Count; line++)
            {
                var kept = line < head ? line
                    : line >= source.Lines.Count - tail ? line + target.Lines.Count - source.Lines.Count
                    : -1;
                if (kept < 0)
                {
                    continue;
                }

                var (start, content) = source.Lines[line];
                for (var column = 0; column <= content.Length; column++)
                {
                    if (!Splits(source.Text, start + column)
                        && carry.Carry(start + column, forward) is var carried && carried != target.Lines[kept].Start + column)
                    {
                        Assert.Fail(Report(source.Text, target.Text, start + column, forward, carried));
                    }
                }
            }
        }
    }

    private static string Report(string source, string target, int offset, bool forward, int carried)
        => $"{Regex.Escape(source)} -> {Regex.Escape(target)}: {offset} forward={forward} gave {carried}";
}
