using Fumilume.Services;
using Fumilume.ViewModels;

namespace Fumilume.Tests;

public sealed class EditorLineOperationTests
{
    private static DocumentViewModel Document(string text)
    {
        var document = new DocumentViewModel("test.txt", _ => Task.CompletedTask);
        document.EditorDocument.Text = text;
        return document;
    }

    private static void SelectLines(DocumentViewModel document, int first, int last)
    {
        var start = document.EditorDocument.GetLineByNumber(first);
        var end = document.EditorDocument.GetLineByNumber(last);
        document.CaretIndex = start.Offset;
        document.SelectionStart = start.Offset;
        document.SelectionLength = first == last ? 0 : end.Offset + end.TotalLength - start.Offset;
        if (first != last && end.Length == 0 && end.DelimiterLength == 0)
        {
            document.SelectionLength = end.Offset - start.Offset;
        }
    }

    private static string[] Lines(string text) => Fumilume.Models.DocumentNewLines.SplitLines(text);

    public static TheoryData<string, string, bool, bool, int> Cases()
    {
        var data = new TheoryData<string, string, bool, bool, int>();
        foreach (var newLine in new[] { "\r\n", "\n", "\r", "mixed" })
        foreach (var trailing in new[] { false, true })
        foreach (var blank in new[] { false, true })
        foreach (var position in new[] { 0, 1, 2 })
        {
            data.Add("delete", newLine, trailing, blank, position);
            data.Add("duplicate", newLine, trailing, blank, position);
        }

        return data;
    }

    private static string Compose(IReadOnlyList<string> lines, string newLine, bool trailing)
    {
        string[] delimiters = newLine == "mixed" ? ["\r\n", "\n", "\r"] : [newLine];
        var text = string.Concat(lines.Select((line, index) =>
            index == lines.Count - 1 && !trailing ? line : line + delimiters[index % delimiters.Length]));
        return text;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void LineOperationsKeepTheRemainingLines(
        string operation, string newLine, bool trailing, bool blank, int position)
    {
        string[] lines = blank ? ["a", "", "c"] : ["a", "b", "c"];
        var document = Document(Compose(lines, newLine, trailing));
        SelectLines(document, position + 1, position + 1);
        var expected = lines.ToList();

        if (operation == "delete")
        {
            document.DeleteLines();
            expected.RemoveAt(position);
        }
        else
        {
            document.DuplicateLines();
            expected.Insert(position, lines[position]);
        }

        if (trailing) expected.Add(string.Empty);
        Assert.Equal(expected, Lines(document.Text));
    }

    [Theory]
    [InlineData("a\n\nb", "a\n\na\n\nb")]
    [InlineData("a\r\n\r\nb", "a\r\n\r\na\r\n\r\nb")]
    public void DuplicatingARangeEndingInABlankLineKeepsIt(string text, string expected)
    {
        var document = Document(text);
        document.SelectionStart = 0;
        document.SelectionLength = document.EditorDocument.GetLineByNumber(3).Offset;

        document.DuplicateLines();

        Assert.Equal(expected, document.Text);
    }

    [Theory]
    [InlineData("b\na\n\nz", false, "\na\nb\nz")]
    [InlineData("b\r\na\r\n\r\nz", false, "\r\na\r\nb\r\nz")]
    [InlineData("b\ra\r\rz", false, "\ra\rb\rz")]
    [InlineData("a\n\n\nz", true, "a\n\nz")]
    public void ReorderingIncludesABlankLastLine(string text, bool merge, string expected)
    {
        var document = Document(text);
        document.SelectionStart = 0;
        document.SelectionLength = document.EditorDocument.GetLineByNumber(4).Offset;

        document.ReorderSelectedLines(merge ? TextTransforms.MergeLines : value => TextTransforms.SortLines(value, false));

        Assert.Equal(expected, document.Text);
    }

    [Theory]
    [InlineData("indent")]
    [InlineData("upper")]
    [InlineData("trim")]
    public void BookmarksStayOnTheirLinesThroughEditsUndoAndRedo(string operation)
    {
        var document = Document("a \nb \nc \nd ");
        document.Bookmarks.Toggle(2);
        document.Bookmarks.Toggle(3);
        SelectLines(document, 2, 3);

        if (operation == "indent") document.IndentLines("\t");
        else if (operation == "upper") document.TransformSelection(TextTransforms.ToUpper);
        else document.TransformSelectedLines(TextTransforms.TrimLineEnds);

        Assert.Equal([2, 3], document.Bookmarks.Lines);
        document.EditorDocument.UndoStack.Undo();
        Assert.Equal([2, 3], document.Bookmarks.Lines);
        document.EditorDocument.UndoStack.Redo();
        Assert.Equal([2, 3], document.Bookmarks.Lines);
    }

    [Fact]
    public void BookmarksFollowTheContentThroughFormatting()
    {
        var document = Document("{\"a\":1,\"b\":2}\n");
        document.EditorDocument.Text = "[\n1,2,\n3]";
        document.Bookmarks.Toggle(3);

        document.ReplaceWholeDocument("[\n  1,\n  2,\n  3\n]");

        Assert.Equal([4], document.Bookmarks.Lines);
        document.EditorDocument.UndoStack.Undo();
        Assert.Equal([3], document.Bookmarks.Lines);
        document.EditorDocument.UndoStack.Redo();
        Assert.Equal([4], document.Bookmarks.Lines);
    }

    [Theory]
    [InlineData("format")]
    [InlineData("transform")]
    [InlineData("duplicate")]
    [InlineData("delete")]
    [InlineData("indent")]
    [InlineData("sort")]
    [InlineData("type")]
    [InlineData("macro")]
    public void BookmarksAreIdenticalAfterEveryUndoAndRedo(string operation)
    {
        var document = Document("a\nb\nc\nd");
        document.Bookmarks.Toggle(2);
        document.Bookmarks.Toggle(3);
        SelectLines(document, 2, 3);

        if (operation == "format") document.ReplaceWholeDocument("x\na\n\nz");
        else if (operation == "transform") document.TransformSelection(TextTransforms.ToUpper);
        else if (operation == "duplicate") document.DuplicateLines();
        else if (operation == "delete") document.DeleteLines();
        else if (operation == "indent") document.IndentLines("\t");
        else if (operation == "sort") document.ReorderSelectedLines(_ => "c\nb");
        else if (operation == "type") document.InsertText("z");
        else
        {
            document.EditorDocument.UndoStack.StartUndoGroup();
            document.InsertText("z\ny\nx\n");
            document.DuplicateLines();
            document.EditorDocument.UndoStack.EndUndoGroup();
        }
        var after = document.Bookmarks.Lines.ToArray();

        for (var round = 0; round < 2; round++)
        {
            document.EditorDocument.UndoStack.Undo();
            Assert.Equal([2, 3], document.Bookmarks.Lines);
            document.EditorDocument.UndoStack.Redo();
            Assert.Equal(after, document.Bookmarks.Lines);
        }
    }

    [Fact]
    public void BookmarksToggledBetweenAnEditAndItsUndoAreKept()
    {
        var document = Document("a\nb\nc");
        document.Bookmarks.Toggle(2);
        document.ReplaceWholeDocument("x\na\nb\nc");
        Assert.Equal([3], document.Bookmarks.Lines);
        document.Bookmarks.Toggle(3);
        document.Bookmarks.Toggle(4);

        document.EditorDocument.UndoStack.Undo();
        Assert.Equal([3], document.Bookmarks.Lines);
        document.EditorDocument.UndoStack.Redo();
        Assert.Equal([4], document.Bookmarks.Lines);
    }

    [Fact]
    public void ManyBookmarksFollowALargeReformat()
    {
        const int Lines = 100_000;
        var source = string.Join('\n', Enumerable.Range(0, Lines).Select(line => $"v{line},"));
        var formatted = "[\n" + string.Join('\n', Enumerable.Range(0, Lines).Select(line => $"  v{line},")) + "\n]";
        foreach (var marks in new[] { 0, 3000 })
        {
            var document = Document(source);
            var marked = Enumerable.Range(0, marks).Select(mark => mark * 33 + 1).ToArray();
            document.Bookmarks.Restore(marked);
            var watch = System.Diagnostics.Stopwatch.StartNew();
            document.ReplaceWholeDocument(formatted);
            var format = watch.ElapsedMilliseconds;
            Assert.Equal(marked.Select(line => line + 1), document.Bookmarks.Lines);
            watch.Restart();
            document.EditorDocument.UndoStack.Undo();
            TestContext.Current.TestOutputHelper!.WriteLine($"marks {marks}: format {format} ms, undo {watch.ElapsedMilliseconds} ms");
            Assert.Equal(marked, document.Bookmarks.Lines);
        }
    }

    [Theory]
    [InlineData("a\nb\nc", 2, new[] { 1, 3 }, new[] { 1, 2 })]
    [InlineData("a\n\nb", 3, new[] { 2 }, new[] { 2 })]
    public void DeletingALineKeepsOtherBookmarks(string text, int line, int[] marked, int[] expected)
    {
        var document = Document(text);
        foreach (var mark in marked) document.Bookmarks.Toggle(mark);
        SelectLines(document, line, line);

        document.DeleteLines();

        Assert.Equal(expected, document.Bookmarks.Lines);
    }

    [Fact]
    public void DuplicatingShiftsLaterBookmarksAndUndoRestoresThem()
    {
        var document = Document("a\n\nb");
        document.Bookmarks.Toggle(2);
        document.Bookmarks.Toggle(3);
        SelectLines(document, 2, 2);

        document.DuplicateLines();

        Assert.Equal([2, 4], document.Bookmarks.Lines);
        document.EditorDocument.UndoStack.Undo();
        Assert.Equal([2, 3], document.Bookmarks.Lines);
    }

    [Theory]
    [InlineData("^b$", 2)]
    [InlineData("^c", 4)]
    public void MacroRegexSearchTreatsLinesAsAnchors(string pattern, int offset)
    {
        var document = Document("a\nb\nc");

        var step = new MacroStep { Kind = MacroStepKind.FindNext, Text = pattern, MatchCase = true, UseRegex = true };

        Assert.Equal(offset, document.FindMatch(step, 0, 0)?.Offset);
    }
}
