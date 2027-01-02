using System.Diagnostics;
using Fumilume.Models;
using Fumilume.Services;
using Fumilume.ViewModels;
using static Fumilume.Tests.MainWindowTestKit;

namespace Fumilume.Tests;

[Collection(HeadlessAppCollection.Name)]
public sealed class BookmarkCommandCarryTests(HeadlessAppFixture fixture)
{
    [Theory]
    [InlineData("c\na\nb\nz", 1, EditorCommandId.SortLinesAscending, "a\nb\nc\nz", 3)]
    [InlineData("c\r\na\r\nb\r\nz", 1, EditorCommandId.SortLinesDescending, "z\r\nc\r\nb\r\na", 2)]
    [InlineData("b\na\nb\na", 3, EditorCommandId.SortLinesAscending, "a\na\nb\nb", 4)]
    [InlineData("a\na\nb\nc", 2, EditorCommandId.MergeLines, "a\nb\nc", 1)]
    [InlineData("a\nb\nb\nc", 2, EditorCommandId.MergeLines, "a\nb\nc", 2)]
    [InlineData("a\na\nb\nc", 4, EditorCommandId.MergeLines, "a\nb\nc", 3)]
    public void ReorderingCommandsCarryTheMarkWithItsLine(
        string text, int marked, EditorCommandId command, string expected, int expectedLine) => fixture.Run(() =>
    {
        using var scope = new WindowScope();
        var document = scope.ViewModel.Documents.Single();
        var newLine = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        document.Load(@"C:\tmp\reorder.txt", new TextDocumentContent(text, DocumentEncoding.Utf8, newLine));
        document.SelectionStart = 0;
        document.SelectionLength = text.Length;
        document.Bookmarks.Toggle(marked);

        scope.ViewModel.RunEditorCommandCommand.ExecuteAsync(command).GetAwaiter().GetResult();

        Assert.Equal(expected, document.Text);
        Assert.Equal([expectedLine], document.Bookmarks.Lines);
        document.EditorDocument.UndoStack.Undo();
        Assert.Equal([marked], document.Bookmarks.Lines);
        document.EditorDocument.UndoStack.Redo();
        Assert.Equal([expectedLine], document.Bookmarks.Lines);
    });

    [Fact]
    public void RandomReorderingCommandsMatchLinesTrackedById() => fixture.Run(() =>
    {
        using var scope = new WindowScope();
        var document = scope.ViewModel.Documents.Single();
        for (var seed = 0; seed < 400; seed++)
        {
            var random = new Random(seed);
            var texts = Enumerable.Range(0, random.Next(1, 12))
                .Select(_ => new[] { "a", "b", "c", "", "B" }[random.Next(5)]).ToArray();
            if (texts[^1].Length == 0) texts[^1] = "z";
            var text = string.Join('\n', texts);
            document.Load(@"C:\tmp\random.txt", new TextDocumentContent(text, DocumentEncoding.Utf8, "\n"));
            document.SelectionStart = 0;
            document.SelectionLength = text.Length;
            var marked = Enumerable.Range(1, texts.Length).Where(_ => random.Next(3) == 0).ToArray();
            document.Bookmarks.Restore(marked);
            var mode = random.Next(3);
            var command = mode switch
            {
                0 => EditorCommandId.SortLinesAscending,
                1 => EditorCommandId.SortLinesDescending,
                _ => EditorCommandId.MergeLines,
            };
            var indexes = Enumerable.Range(0, texts.Length);
            var groups = mode switch
            {
                0 => indexes.OrderBy(index => texts[index], StringComparer.Ordinal).Select(index => new[] { index }),
                1 => indexes.OrderByDescending(index => texts[index], StringComparer.Ordinal).Select(index => new[] { index }),
                _ => indexes.Where(index => index == 0 || texts[index] != texts[index - 1])
                    .Select(start => indexes.Skip(start).TakeWhile(index => texts[index] == texts[start]).ToArray()),
            };
            var expected = groups.Select((group, line) => (group, line))
                .Where(pair => pair.group.Any(index => marked.Contains(index + 1)))
                .Select(pair => pair.line + 1).ToArray();

            scope.ViewModel.RunEditorCommandCommand.ExecuteAsync(command).GetAwaiter().GetResult();

            Assert.True(expected.SequenceEqual(document.Bookmarks.Lines),
                $"seed {seed} {command} [{string.Join('|', texts)}] {string.Join(',', marked)}: {string.Join(',', expected)} / {string.Join(',', document.Bookmarks.Lines)}");
        }
    });

    [Fact]
    public void FormattingCommandKeepsTheMarkOnTheSameToken() => fixture.Run(() =>
    {
        using var scope = new WindowScope();
        var document = scope.ViewModel.Documents.Single();
        const string source = "{\"a\":[1],\n\"b\":[2]\n}";
        document.Load(@"C:\tmp\format.json", new TextDocumentContent(source, DocumentEncoding.Utf8, "\n"));
        document.Bookmarks.Toggle(2);

        scope.ViewModel.RunEditorCommandCommand.ExecuteAsync(EditorCommandId.FormatDocument).GetAwaiter().GetResult();

        var line = document.EditorDocument.GetLineByNumber(Assert.Single(document.Bookmarks.Lines));
        Assert.StartsWith("\"b\"", document.EditorDocument.GetText(line).Trim());
    });
}

public sealed class BookmarkCarryTests
{
    private const string Functions = "f1 {\n  a\n}\nf2 {\n  b\n}";

    private static DocumentViewModel Document(string text, string name = "test.txt")
    {
        var document = new DocumentViewModel(name, _ => Task.CompletedTask);
        Reload(document, text, name);
        return document;
    }

    private static void Reload(DocumentViewModel document, string text, string name = "test.txt")
        => document.Load(Path.Combine(Path.GetTempPath(), name), new TextDocumentContent(text, document.Encoding, "\n"));

    [Theory]
    [InlineData(Functions, 6, "f0 {\n  z\n}\n" + Functions, new[] { 9 })]
    [InlineData("a\n\nb", 2, "x\ny\na\n\nb", new[] { 4 })]
    [InlineData("a\nb\nc", 3, "x\ny\na\nb\nc2", new[] { 5 })]
    [InlineData("a\nb\nc", 2, "a\nc", new int[0])]
    [InlineData("a\n}\nb\n}\nc", 4, "a\n}\nc", new int[0])]
    [InlineData("a\n\nb\n\nc", 4, "a\n\nc", new int[0])]
    [InlineData("a\n  return;\nb\n  return;", 4, "n\n  return;\na\n  return;\nb\n  return;", new[] { 6 })]
    public void ReloadingCarriesMarksByLineDifference(string before, int marked, string after, int[] expected)
    {
        var document = Document(before);
        document.Bookmarks.Toggle(marked);

        Reload(document, after);

        Assert.Equal(expected, document.Bookmarks.Lines);
    }

    [Theory]
    [InlineData("a {x;\n\n}", 2, "a {\n  x;\n\n}", new[] { 3 })]
    [InlineData("a {x;\n\n}", 2, "a {\n  x;\n}", new int[0])]
    [InlineData("{\n}\n}", 3, "{\n\n  }\n  }", new[] { 4 })]
    public void ReformattingCarriesMarksByTheCharacterStream(string before, int marked, string after, int[] expected)
    {
        var document = Document(before);
        document.Bookmarks.Toggle(marked);

        Assert.True(document.ReplaceWholeDocument(after));

        Assert.Equal(expected, document.Bookmarks.Lines);
    }

    [Fact]
    public void RectanglePasteAtLineStartsMovesTheLastLinesMarkWithItsText()
    {
        var document = Document("aa\nbb\ncc");
        document.Bookmarks.Toggle(2);
        document.SetRectangleSelection(() => [new RectangleLine(0, 0, 0), new RectangleLine(3, 0, 0)]);

        document.InsertText("p\nq\nr");

        Assert.Equal("paa\nq\nrbb\ncc", document.Text);
        Assert.Equal([3], document.Bookmarks.Lines);
        document.EditorDocument.UndoStack.Undo();
        Assert.Equal([2], document.Bookmarks.Lines);
        document.EditorDocument.UndoStack.Redo();
        Assert.Equal([3], document.Bookmarks.Lines);
    }

    [Theory]
    [InlineData("a\nb\nc", 1, 2, 2, new int[0])]
    [InlineData("a\nb\nc\nd", 1, 4, 3, new int[0])]
    [InlineData("a\nbb\ncc\nd", 0, 7, 3, new int[0])]
    [InlineData("a\n\nc", 1, 1, 2, new[] { 1 })]
    public void DeletingWholeLineBodiesDropsTheirMarks(string text, int offset, int length, int marked, int[] expected)
    {
        var document = Document(text);
        document.Bookmarks.Toggle(marked);

        document.EditorDocument.Remove(offset, length);

        Assert.Equal(expected, document.Bookmarks.Lines);
        document.EditorDocument.UndoStack.Undo();
        Assert.Equal([marked], document.Bookmarks.Lines);
    }

    [Theory]
    [InlineData("c,1\na,2\nb,3\n", 1, "sort", 3)]
    [InlineData("\"c\nx\",1\na,2\nb,\"3\ny\"", 2, "sort", 5)]
    [InlineData("b,\"1\n2\"\na,3", 3, "sort", 1)]
    [InlineData("a,1\nb,2", 2, "deleteLast", 0)]
    [InlineData("\"p\nq\",1\nr,2", 1, "deleteColumn", 1)]
    public void CsvEditsCarryMarksWithTheirRecords(string text, int marked, string operation, int expected)
    {
        var document = Document(text, "test.csv");
        document.Bookmarks.Toggle(marked);

        ApplyCsv(document, operation switch
        {
            "sort" => document.PrepareCsvSortAsync(document.Text, 0, false, false, Token),
            "deleteLast" => document.PrepareCsvStructureEditAsync(document.Text, CsvTableOperation.DeleteRows, 1, 1, Token),
            _ => document.PrepareCsvStructureEditAsync(document.Text, CsvTableOperation.DeleteColumns, 0, 1, Token),
        });

        int[] lines = expected == 0 ? [] : [expected];
        Assert.Equal(lines, document.Bookmarks.Lines);
        document.EditorDocument.UndoStack.Undo();
        Assert.Equal([marked], document.Bookmarks.Lines);
        document.EditorDocument.UndoStack.Redo();
        Assert.Equal(lines, document.Bookmarks.Lines);
    }

    [Theory]
    [InlineData("\"x\ny\",1\nb,2", 0, 0, "z", new[] { 1, 3 }, new[] { 1, 2 })]
    [InlineData("\"x\ny\",1\nb,2", 0, 0, "x\ny\nw", new[] { 1, 3 }, new[] { 1, 4 })]
    [InlineData("x,1\nb,2", 0, 0, "x\ny", new[] { 1, 2 }, new[] { 1, 3 })]
    [InlineData("a,x\nb,2\nc,3", 0, 1, "p\nq", new[] { 2, 3 }, new[] { 3, 4 })]
    [InlineData("a,\"p\nq\"\nb,2", 0, 1, "r", new[] { 1, 3 }, new[] { 1, 2 })]
    [InlineData("a\nb,2\nc,3", 0, 1, "p\nq", new[] { 1, 2 }, new[] { 1, 3 })]
    public void CsvCellEditsCarryMarksWithTheirRecords(
        string text, int row, int column, string value, int[] marked, int[] expected)
    {
        var document = Document(text, "test.csv");
        document.Bookmarks.Restore(marked);

        Assert.True(document.TryUpdateCsvCell(document.Text, row, column, value));

        Assert.Equal(expected, document.Bookmarks.Lines);
        document.EditorDocument.UndoStack.Undo();
        Assert.Equal(marked, document.Bookmarks.Lines);
        document.EditorDocument.UndoStack.Redo();
        Assert.Equal(expected, document.Bookmarks.Lines);
        document.Bookmarks.Toggle(expected[^1]);
        document.EditorDocument.UndoStack.Undo();
        Assert.Equal(marked[..^1], document.Bookmarks.Lines);
    }

    [Theory]
    [InlineData("a\nb\nc", 0, 3, "url", new[] { 1 }, new[] { 1 })]
    [InlineData("a\nb\nc", 0, 3, "url", new[] { 1, 2, 3 }, new[] { 1, 2 })]
    [InlineData("a\nb\nc", 0, 3, "base64", new[] { 1, 3 }, new[] { 1, 2 })]
    [InlineData("a\nb\nc", 0, 3, "X", new[] { 1, 3 }, new[] { 1, 2 })]
    [InlineData("a\nb\nc", 0, 4, "X", new[] { 1, 2 }, new[] { 1 })]
    [InlineData("a\nb\nc", 0, 4, "X\n", new[] { 1, 3 }, new[] { 1, 2 })]
    [InlineData("a\nb\nc\nd", 2, 3, "p\nq\nr", new[] { 2, 4 }, new[] { 2, 5 })]
    public void ReplacingSeveralLinesFromALineStartKeepsTheFirstMark(
        string text, int offset, int length, string kind, int[] marked, int[] expected)
    {
        var document = Document(text);
        document.Bookmarks.Restore(marked);
        document.SelectionStart = offset;
        document.SelectionLength = length;

        switch (kind)
        {
            case "url":
                Assert.True(document.TransformSelection(TextTransforms.UrlEncode));
                break;
            case "base64":
                Assert.True(document.TransformSelection(TextTransforms.Base64Encode));
                break;
            default:
                document.InsertText(kind);
                break;
        }

        Assert.Equal(expected, document.Bookmarks.Lines);
        document.EditorDocument.UndoStack.Undo();
        Assert.Equal(marked, document.Bookmarks.Lines);
        document.EditorDocument.UndoStack.Redo();
        Assert.Equal(expected, document.Bookmarks.Lines);
    }

    [Fact]
    public void UndoingAReplacementKeepsAMarkAddedToItsFirstLine()
    {
        var document = Document("a\nb\nc");
        document.EditorDocument.Replace(0, 3, "p\nq");
        document.Bookmarks.Toggle(1);

        document.EditorDocument.UndoStack.Undo();

        Assert.Equal([1], document.Bookmarks.Lines);
    }

    [Fact]
    public void RandomReloadsMatchLinesTrackedById()
    {
        for (var seed = 0; seed < 500; seed++)
        {
            var random = new Random(seed);
            var serial = 0;
            List<(string Text, int Id)> Block(string name)
                => [($"{name} {{", ++serial), ("  x", ++serial), ("  return;", ++serial), ("}", ++serial), ("", ++serial)];
            var blocks = Enumerable.Range(0, random.Next(1, 8)).Select(index => Block($"f{index}")).ToList();
            var before = blocks.SelectMany(block => block).ToList();
            var target = random.Next(blocks.Count);
            var action = random.Next(3);
            if (action == 0) blocks.Insert(target, Block("added"));
            else if (action == 1 && blocks.Count > 1) blocks.RemoveAt(target);
            else
            {
                var at = random.Next(1, 3);
                blocks[target] = [.. blocks[target]];
                blocks[target][at] = ("changed", blocks[target][at].Id);
            }

            var after = blocks.SelectMany(block => block).ToList();
            var document = Document(string.Join('\n', before.Select(line => line.Text)));
            var marked = RandomLines(random, before.Count);
            document.Bookmarks.Restore(marked);

            Reload(document, string.Join('\n', after.Select(line => line.Text)));

            AssertTracked(before.Select(line => line.Id), after.Select(line => line.Id), marked, document, seed);
        }
    }

    [Fact]
    public void RandomReloadsKeepUntouchedUniqueLines()
    {
        for (var seed = 0; seed < 500; seed++)
        {
            var random = new Random(seed);
            var before = Enumerable.Range(0, random.Next(1, 30)).Select(line => $"v{line}").ToList();
            var after = before.SelectMany(line => random.Next(8) switch
            {
                0 => Array.Empty<string>(),
                1 => [$"new{line}", line],
                2 => [$"changed{line}"],
                _ => [line],
            }).ToList();
            if (after.Count == 0) after.Add("");
            var document = Document(string.Join('\n', before));
            var marked = Enumerable.Range(1, before.Count)
                .Where(line => after.Contains(before[line - 1]) && random.Next(2) == 0).ToArray();
            document.Bookmarks.Restore(marked);

            Reload(document, string.Join('\n', after));

            Assert.True(marked.Select(line => after.IndexOf(before[line - 1]) + 1).SequenceEqual(document.Bookmarks.Lines),
                $"seed {seed}: {string.Join(',', before)} / {string.Join(',', after)}");
        }
    }

    [Theory]
    [InlineData("a,\"p\nq\nr\"", "cell", "p\nq\nR", new[] { 2, 3 }, new[] { 2, 3 })]
    [InlineData("a,\"p\nq\nr\"\nb,2", "cell", "p\nr", new[] { 2, 3, 4 }, new[] { 2, 3 })]
    [InlineData("a,\"p\nq\nr\"\nb,2", "cell", "p\nn\nq\nr", new[] { 2, 3, 4 }, new[] { 3, 4, 5 })]
    [InlineData("a,\"p\nq\nr\"\nb,2", "cell", "z", new[] { 2, 3, 4 }, new[] { 2 })]
    [InlineData("a,\"p\nq\nr\"\nb,2", "paste", "\"p\nQ\nr\"", new[] { 2, 3, 4 }, new[] { 2, 3, 4 })]
    [InlineData("a,\"p\nq\nr\"\nb,2", "clear", "", new[] { 2, 3, 4 }, new[] { 2 })]
    [InlineData("a,x\nb,\"p\nq\"\nc,2", "fill", "", new[] { 2, 3, 4 }, new[] { 2, 3 })]
    [InlineData("a,\"p\nq\"\nb,x\nc,2", "fill", "", new[] { 2, 3, 4 }, new[] { 2, 3, 5 })]
    public void CsvEditsKeepMarksInsideMultilineCells(
        string text, string operation, string value, int[] marked, int[] expected)
    {
        var document = Document(text, "test.csv");
        document.Bookmarks.Restore(marked);

        switch (operation)
        {
            case "cell":
                Assert.True(document.TryUpdateCsvCell(document.Text, 0, 1, value));
                break;
            case "paste":
                ApplyCsv(document, document.PrepareCsvPasteAsync(document.Text, 0, 1, value, Token));
                break;
            case "clear":
                ApplyCsv(document, document.PrepareCsvClearAsync(document.Text, new CsvCellRange(0, 1, 1, 1), Token));
                break;
            default:
                ApplyCsv(document, document.PrepareCsvFillAsync(document.Text, new CsvCellRange(0, 1, 2, 1), true, Token));
                break;
        }

        Assert.Equal(expected, document.Bookmarks.Lines);
        document.EditorDocument.UndoStack.Undo();
        Assert.Equal(marked, document.Bookmarks.Lines);
        document.EditorDocument.UndoStack.Redo();
        Assert.Equal(expected, document.Bookmarks.Lines);
    }

    [Fact]
    public void PastingIntoSeveralRowsShiftsTheMarksBetweenThem()
    {
        var document = Document("a,1\nb,\"m\nn\"\nc,3\nd,4", "test.csv");
        document.Bookmarks.Restore([1, 2, 3, 4, 5]);

        ApplyCsv(document, document.PrepareCsvPasteAsync(document.Text, 0, 1, "\"x\ny\"\n\"m\nk\nn\"\n\"u\nv\"", Token));

        Assert.Equal("a,\"x\ny\"\nb,\"m\nk\nn\"\nc,\"u\nv\"\nd,4", document.Text);
        Assert.Equal([1, 3, 5, 6, 8], document.Bookmarks.Lines);
        document.EditorDocument.UndoStack.Undo();
        Assert.Equal([1, 2, 3, 4, 5], document.Bookmarks.Lines);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void CellEditsBeyondTheParserLimitsCarryMarksThroughUndo(bool cells, bool markAfterwards)
    {
        var text = cells
            ? "k,v\n" + string.Join('\n', Enumerable.Repeat(new string(',', 1_000), 1_100))
            : "k,v\n" + new string('x', 8_400_000) + "\nz,1";
        var document = Document(text, "test.csv");
        var below = document.EditorDocument.LineCount;
        if (!markAfterwards) document.Bookmarks.Restore([1, below]);

        Assert.True(document.TryUpdateCsvCell(document.Text, 0, 1, "p\nq"));
        if (markAfterwards) document.Bookmarks.Restore([1, below + 1]);

        Assert.Equal([1, below + 1], document.Bookmarks.Lines);
        document.EditorDocument.UndoStack.Undo();
        Assert.Equal([1, below], document.Bookmarks.Lines);
        document.EditorDocument.UndoStack.Redo();
        Assert.Equal([1, below + 1], document.Bookmarks.Lines);
    }

    [Theory]
    [InlineData("a,\"p\nq\"", "paste", new[] { 1, 2 }, new[] { 1, 2 })]
    [InlineData("a,\"p\nq\"\n", "paste", new[] { 1, 2, 3 }, new[] { 1, 2 })]
    [InlineData("a,\"p\nq\"", "insert", new[] { 1, 2 }, new[] { 1, 2 })]
    [InlineData("a,1\rb,2\n\nc,3", "delete", new[] { 1, 2, 4 }, new[] { 1, 3 })]
    [InlineData("a\rb\n\n\nc", "deleteTwo", new[] { 1, 2, 3, 4, 5 }, new[] { 1, 2, 3 })]
    [InlineData("a\r\"b\nx\"\n\n\nc", "deleteTwo", new[] { 1, 2, 3, 4, 5, 6 }, new[] { 1, 2, 3 })]
    [InlineData("", "insertFirst", new[] { 1 }, new[] { 1 })]
    public void AddedAndRemovedRowsHaveNoCounterpart(string text, string operation, int[] marked, int[] expected)
    {
        var document = Document(text, "test.csv");
        document.Bookmarks.Restore(marked);

        ApplyCsv(document, operation switch
        {
            "paste" => document.PrepareCsvPasteAsync(document.Text, 0, 1, "x\ny\nz\nw\nv", Token),
            "insert" => document.PrepareCsvStructureEditAsync(document.Text, CsvTableOperation.InsertRows, 1, 3, Token),
            "insertFirst" => document.PrepareCsvStructureEditAsync(document.Text, CsvTableOperation.InsertRows, 0, 1, Token),
            "deleteTwo" => document.PrepareCsvStructureEditAsync(document.Text, CsvTableOperation.DeleteRows, 1, 2, Token),
            _ => document.PrepareCsvStructureEditAsync(document.Text, CsvTableOperation.DeleteRows, 1, 1, Token),
        });

        if (operation == "paste") expected = [1];
        Assert.Equal(expected, document.Bookmarks.Lines);
        document.EditorDocument.UndoStack.Undo();
        Assert.Equal(marked, document.Bookmarks.Lines);
        document.EditorDocument.UndoStack.Redo();
        Assert.Equal(expected, document.Bookmarks.Lines);
    }

    [Fact]
    public void FillingManyCellsWithRepeatedLinesSharesTheComparisonBudget()
    {
        var value = string.Join('\n', Enumerable.Repeat("same", 1_900));
        var other = string.Join('\n', Enumerable.Range(0, 1_900).Select(line => line % 2 == 0 ? "same" : "else"));
        var text = $"k,\"{value}\"\n" + string.Join('\n', Enumerable.Range(0, 200).Select(row => $"k{row},\"x\n{other}\ny\""));
        var document = Document(text, "test.csv");
        document.Bookmarks.Toggle(1);
        var prepared = Result(document.PrepareCsvFillAsync(document.Text, new CsvCellRange(0, 1, 201, 1), true, Token));
        var allocatedBefore = GC.GetAllocatedBytesForCurrentThread();

        Assert.True(document.TryApplyPreparedCsvEdit(Assert.IsType<CsvPreparedEdit>(prepared)));

        var allocated = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;
        Assert.True(allocated < 1_000_000_000, $"{allocated}");
    }

    [Fact]
    public void RandomCsvEditsKeepOnlySurvivingRowsMarked()
    {
        for (var seed = 0; seed < 1_500; seed++)
        {
            var random = new Random(seed);
            var style = random.Next(4);
            string NewLine() => style switch { 0 => "\n", 1 => "\r\n", 2 => "\r", _ => new[] { "\n", "\r\n", "\r" }[random.Next(3)] };
            var documentNewLine = style switch { 1 => "\r\n", 2 => "\r", _ => "\n" };
            var serial = 0;
            var multiline = random.Next(3) != 0;
            string Cell()
            {
                var lines = multiline ? random.Next(1, 4) : 1;
                var value = $"v{++serial}";
                for (var line = 1; line < lines; line++) value += NewLine() + $"v{++serial}";
                return lines > 1 ? $"\"{value}\"" : value;
            }

            var text = new System.Text.StringBuilder();
            var rows = random.Next(1, 7);
            var empty = random.Next(4) == 0 ? random.Next(rows) : rows;
            var emptyEnd = Math.Min(rows, empty + random.Next(1, 4));
            for (var index = 0; index < rows; index++)
            {
                if (index > 0) text.Append(NewLine());
                if (index < empty || index >= emptyEnd) text.Append($"k{index},{Cell()},{Cell()}");
            }

            if (random.Next(2) == 0 || (empty < rows && emptyEnd == rows)) text.Append(NewLine());
            var document = new DocumentViewModel("test.csv", _ => Task.CompletedTask);
            document.Load(Path.Combine(Path.GetTempPath(), "test.csv"),
                new TextDocumentContent(text.ToString(), document.Encoding, documentNewLine));
            var source = document.Text;
            var before = Records(document);
            var marked = RandomLines(random, document.EditorDocument.LineCount);
            document.Bookmarks.Restore(marked);
            var ids = Enumerable.Range(0, before.Count).Cast<int?>().ToList();
            var row = random.Next(before.Count);
            var count = random.Next(1, before.Count - row + 1);
            var column = random.Next(1, 3);
            var operation = random.Next(9);
            string Value() => string.Join('\n', Enumerable.Range(0, multiline ? random.Next(1, 4) : 1).Select(_ => $"w{++serial}"));
            Task<CsvPreparedEdit?>? prepared = null;
            switch (operation)
            {
                case 0:
                    prepared = document.PrepareCsvSortAsync(source, 0, true, false, Token);
                    var keys = document.GetCsvPreview(source).Rows.Select(cells => cells[0]).ToArray();
                    ids = [.. Enumerable.Range(0, before.Count)
                        .OrderBy(index => keys[index].Length == 0)
                        .ThenByDescending(index => keys[index], StringComparer.OrdinalIgnoreCase)];
                    break;
                case 1:
                    prepared = document.PrepareCsvStructureEditAsync(source, CsvTableOperation.DeleteRows, row, count, Token);
                    ids.RemoveRange(row, count);
                    break;
                case 2:
                    row = random.Next(before.Count + 1);
                    prepared = document.PrepareCsvStructureEditAsync(source, CsvTableOperation.InsertRows, row, count, Token);
                    ids.InsertRange(row, Enumerable.Repeat((int?)null, count));
                    break;
                case 3:
                    prepared = document.PrepareCsvStructureEditAsync(source, CsvTableOperation.InsertColumns, column, 1, Token);
                    break;
                case 4:
                    prepared = document.PrepareCsvStructureEditAsync(source, CsvTableOperation.DeleteColumns, column, 1, Token);
                    break;
                case 5:
                    var height = random.Next(1, 9);
                    var clipboard = string.Join('\n', Enumerable.Range(0, height).Select(_ => $"\"{Value()}\""));
                    prepared = document.PrepareCsvPasteAsync(source, row, column, clipboard, Token);
                    while (ids.Count < row + height) ids.Add(null);
                    break;
                case 6:
                    if (column >= document.GetCsvPreview(source).Rows[row].Count) continue;
                    Assert.True(document.TryUpdateCsvCell(source, row, column, Value()));
                    break;
                case 7:
                    prepared = document.PrepareCsvClearAsync(source, new CsvCellRange(row, column, count, 1), Token);
                    break;
                default:
                    prepared = document.PrepareCsvFillAsync(source, new CsvCellRange(row, column, count, 1), true, Token);
                    break;
            }

            if (prepared is not null)
            {
                if (Result(prepared) is not { } edit) continue;
                Assert.True(document.TryApplyPreparedCsvEdit(edit));
            }

            var after = Records(document);
            var result = document.Bookmarks.Lines.ToArray();
            var message = $"seed {seed} op {operation} style {style} row {row} count {count} column {column} "
                + $"[{Visible(source)}] -> [{Visible(document.Text)}] marks {string.Join(',', marked)} / {string.Join(',', result)}";
            if (after.Count != ids.Count) continue;
            for (var index = 0; index < after.Count; index++)
            {
                var (top, bottom, raw) = after[index];
                var now = result.Where(line => line >= top && line <= bottom).Select(line => line - top).ToArray();
                if (ids[index] is not { } id)
                {
                    Assert.True(now.Length == 0, message + $" added record {index}");
                    continue;
                }

                var old = marked.Where(line => line >= before[id].Top && line <= before[id].Bottom)
                    .Select(line => line - before[id].Top).ToArray();
                if (raw == before[id].Raw)
                {
                    Assert.True(old.SequenceEqual(now), message + $" unchanged record {index}");
                }
                else
                {
                    Assert.True((old.Length > 0 || now.Length == 0) && (!old.Contains(0) || now.Contains(0)),
                        message + $" changed record {index}");
                }
            }

            if (!document.EditorDocument.UndoStack.CanUndo) continue;
            document.EditorDocument.UndoStack.Undo();
            Assert.True(marked.SequenceEqual(document.Bookmarks.Lines), message + " undo");
            document.EditorDocument.UndoStack.Redo();
            Assert.True(result.SequenceEqual(document.Bookmarks.Lines), message + " redo");
        }
    }

    private static string Visible(string text) => text.Replace("\r", "<r>").Replace("\n", "<n>");

    private static List<(int Top, int Bottom, string Raw)> Records(DocumentViewModel document)
    {
        var source = document.Text;
        return [.. CsvDocumentParser.ParseSource(source, Token)!.Rows.Select(row => (
            document.EditorDocument.GetLineByOffset(row.Offset).LineNumber,
            document.EditorDocument.GetLineByOffset(row.Offset + row.ContentLength).LineNumber,
            source.Substring(row.Offset, row.ContentLength)))];
    }

    [Fact]
    public void RandomCsvEditsMatchRecordsTrackedById()
    {
        for (var seed = 0; seed < 600; seed++)
        {
            var random = new Random(seed);
            var serial = 0;
            string Value() => string.Join('\n', Enumerable.Range(0, random.Next(1, 4)).Select(_ => $"v{++serial}"));
            var records = Enumerable.Range(0, random.Next(2, 7))
                .Select(_ => new[] { $"k{++serial}", Value(), Value() }).ToList();
            var trailing = random.Next(2) == 0 ? "\n" : "";
            var document = Document(Encode(records) + trailing, "test.csv");
            var before = Tokens(records);
            var marked = RandomLines(random, before.Count);
            document.Bookmarks.Restore(marked);
            var after = records.Select(record => record.ToArray()).ToList();
            var source = document.Text;
            var row = random.Next(records.Count);
            var count = random.Next(1, records.Count - row + 1);
            var column = random.Next(3);
            var operation = random.Next(9);

            switch (operation)
            {
                case 0:
                    ApplyCsv(document, document.PrepareCsvSortAsync(source, 0, true, false, Token));
                    after = [.. after.OrderByDescending(record => record[0], StringComparer.OrdinalIgnoreCase)];
                    break;
                case 1:
                    ApplyCsv(document, document.PrepareCsvStructureEditAsync(source, CsvTableOperation.DeleteRows, row, count, Token));
                    after.RemoveRange(row, count);
                    break;
                case 2:
                    ApplyCsv(document, document.PrepareCsvStructureEditAsync(source, CsvTableOperation.InsertRows, row, count, Token));
                    after.InsertRange(row, Enumerable.Range(0, count).Select(_ => new[] { "", "", "" }));
                    break;
                case 3:
                    ApplyCsv(document, document.PrepareCsvStructureEditAsync(source, CsvTableOperation.InsertColumns, column, 1, Token));
                    break;
                case 4:
                    column = random.Next(1, 3);
                    ApplyCsv(document, document.PrepareCsvStructureEditAsync(source, CsvTableOperation.DeleteColumns, column, 1, Token));
                    foreach (var record in after) record[column] = "";
                    break;
                case 5:
                    var values = new[] { Edit(after[row][1], random, () => $"v{++serial}"), Edit(after[row][2], random, () => $"v{++serial}") };
                    ApplyCsv(document, document.PrepareCsvPasteAsync(
                        source, row, 1, string.Join('\t', values.Select(value => $"\"{value}\"")), Token));
                    (after[row][1], after[row][2]) = (values[0], values[1]);
                    break;
                case 6:
                    column = random.Next(1, 3);
                    var edited = Edit(after[row][column], random, () => $"v{++serial}");
                    Assert.True(document.TryUpdateCsvCell(source, row, column, edited));
                    after[row][column] = edited;
                    break;
                case 7:
                    column = random.Next(1, 3);
                    ApplyCsv(document, document.PrepareCsvClearAsync(source, new CsvCellRange(row, column, count, 1), Token));
                    for (var index = row; index < row + count; index++) after[index][column] = "";
                    break;
                default:
                    column = random.Next(1, 3);
                    ApplyCsv(document, document.PrepareCsvFillAsync(source, new CsvCellRange(row, column, count, 1), true, Token));
                    for (var index = row + 1; index < row + count; index++) after[index][column] = after[row][column];
                    break;
            }

            var message = $"seed {seed} op {operation} row {row} count {count} column {column} "
                + $"[{source}] -> [{document.Text}] marks {string.Join(',', marked)} / {string.Join(',', document.Bookmarks.Lines)}";
            var oldLines = DocumentNewLines.SplitLines(source);
            var newLines = DocumentNewLines.SplitLines(document.Text);
            var keys = Tokens(after).SelectMany((tokens, line) => tokens.Where(IsKey).Select(token => (token, line)))
                .ToDictionary(pair => pair.token, pair => pair.line + 1);
            var followed = new List<int>();
            foreach (var line in marked)
            {
                var text = oldLines[line - 1];
                var key = before[line - 1].FirstOrDefault(IsKey);
                if (key is not null && keys.TryGetValue(key, out var top))
                {
                    followed.Add(top);
                }
                else if (before[line - 1].Length > 0 && oldLines.Count(other => other == text) == 1
                    && newLines.Count(other => other == text) == 1)
                {
                    followed.Add(Array.IndexOf(newLines, text) + 1);
                }
            }

            Assert.True(followed.All(document.Bookmarks.Lines.Contains),
                message + " expected " + string.Join(',', followed));
            if (operation == 1)
            {
                var kept = marked.Where(line => before[line - 1].Any(Tokens(after).SelectMany(tokens => tokens).Contains)).ToArray();
                Assert.True(kept.Length == document.Bookmarks.Lines.Count, message + " deleted");
            }

            var result = document.Bookmarks.Lines.ToArray();
            document.EditorDocument.UndoStack.Undo();
            Assert.True(marked.SequenceEqual(document.Bookmarks.Lines), message + " undo");
            if (!document.EditorDocument.UndoStack.CanRedo) continue;
            document.EditorDocument.UndoStack.Redo();
            Assert.True(result.SequenceEqual(document.Bookmarks.Lines), message + " redo");
        }
    }

    private static bool IsKey(string token) => token.StartsWith('k');

    private static string Edit(string value, Random random, Func<string> token)
    {
        var lines = value.Length == 0 ? [] : value.Split('\n').ToList();
        var action = random.Next(4);
        if (action == 0) lines.Insert(random.Next(lines.Count + 1), token());
        else if (action == 1 && lines.Count > 0) lines.RemoveAt(random.Next(lines.Count));
        else if (action == 2 && lines.Count > 0) lines[random.Next(lines.Count)] = token();
        else lines = [.. Enumerable.Range(0, random.Next(1, 4)).Select(_ => token())];
        return string.Join('\n', lines);
    }

    private static string Encode(List<string[]> records)
        => string.Join('\n', records.Select(record => string.Join(
            ',', record.Select(value => value.Contains('\n') ? $"\"{value}\"" : value))));

    private static List<string[]> Tokens(List<string[]> records)
    {
        var lines = new List<string[]>();
        foreach (var record in records)
        {
            var current = new List<string>();
            for (var column = 0; column < record.Length; column++)
            {
                var parts = record[column].Split('\n');
                for (var part = 0; part < parts.Length; part++)
                {
                    if (part > 0)
                    {
                        lines.Add([.. current]);
                        current = [];
                    }

                    if (parts[part].Length > 0) current.Add(parts[part]);
                }
            }

            lines.Add([.. current]);
        }

        return lines;
    }

    [Fact]
    public void RandomRectanglePastesMatchLinesTrackedById()
    {
        for (var seed = 0; seed < 600; seed++)
        {
            var random = new Random(seed);
            var texts = Enumerable.Range(0, random.Next(1, 7)).Select(line => $"v{line}").ToList();
            var first = random.Next(texts.Count);
            var rows = random.Next(1, texts.Count - first + 1);
            var column = random.Next(3) == 0 ? 1 : 0;
            var pasted = Enumerable.Range(0, random.Next(1, 8)).Select(line => $"p{line}").ToList();
            var document = Document(string.Join('\n', texts));
            var marked = RandomLines(random, texts.Count);
            document.Bookmarks.Restore(marked);
            var corners = Enumerable.Range(first, rows)
                .Select(line => new RectangleLine(document.EditorDocument.GetLineByNumber(line + 1).Offset + column, 0, 0))
                .ToArray();
            document.SetRectangleSelection(() => corners);

            document.InsertText(string.Join('\n', pasted));

            var parts = pasted.Count == 1
                ? Enumerable.Repeat(pasted[0], rows).ToArray()
                : string.Join('\n', pasted).Split('\n', rows);
            var added = parts.Length == rows ? parts[^1].Count(character => character == '\n') : 0;
            var expected = marked.Select(line =>
            {
                var index = line - 1;
                var below = index >= first + rows ? added : 0;
                var moves = index == first + rows - 1 && column == 0 ? added : 0;
                return line + below + moves;
            }).ToArray();
            Assert.True(expected.SequenceEqual(document.Bookmarks.Lines),
                $"seed {seed}: {string.Join(',', expected)} / {string.Join(',', document.Bookmarks.Lines)}");
            if (!document.EditorDocument.UndoStack.CanUndo) continue;
            document.EditorDocument.UndoStack.Undo();
            Assert.Equal(marked, document.Bookmarks.Lines);
        }
    }

    [Theory]
    [InlineData("different")]
    [InlineData("braces")]
    [InlineData("edited braces")]
    public void ReportsTheTimeToCarryMarksAcrossALargeDocument(string kind)
    {
        const int Lines = 200_000;
        var before = string.Join('\n', Enumerable.Range(0, Lines).Select(line => kind == "different" ? $"a{line}" : "}"));
        var after = kind switch
        {
            "different" => string.Join('\n', Enumerable.Range(0, Lines).Select(line => $"b{line}")),
            "braces" => before,
            _ => "head\n" + before + "\ntail",
        };
        var document = Document(before);
        document.Bookmarks.Restore([1, Lines / 2, Lines]);
        var watch = Stopwatch.StartNew();

        Reload(document, after);

        TestContext.Current.TestOutputHelper!.WriteLine($"{kind}: {watch.ElapsedMilliseconds} ms");
        Assert.Equal(3, document.Bookmarks.Lines.Count);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static void ApplyCsv(DocumentViewModel document, Task<CsvPreparedEdit?> prepared)
        => Assert.True(document.TryApplyPreparedCsvEdit(Assert.IsType<CsvPreparedEdit>(prepared.GetAwaiter().GetResult())));

    private static CsvPreparedEdit? Result(Task<CsvPreparedEdit?> prepared) => prepared.GetAwaiter().GetResult();

    private static int[] RandomLines(Random random, int count)
        => [.. Enumerable.Range(1, count).Where(_ => random.Next(2) == 0)];

    private static void AssertTracked(
        IEnumerable<int> before, IEnumerable<int> after, int[] marked, DocumentViewModel document, int seed)
    {
        var source = before.ToArray();
        var target = after.Select((id, index) => (id, index)).ToDictionary(pair => pair.id, pair => pair.index + 1);
        var expected = marked.Where(line => target.ContainsKey(source[line - 1])).Select(line => target[source[line - 1]]).ToArray();
        Assert.True(expected.SequenceEqual(document.Bookmarks.Lines),
            $"seed {seed}: [{string.Join('|', source)}] [{string.Join('|', after)}] [{document.Text.Replace('\n', '|')}] marks {string.Join(',', marked)}:{string.Join(',', expected)} / {string.Join(',', document.Bookmarks.Lines)}");
    }
}

[CollectionDefinition(DisableParallelization = true)]
public sealed class BookmarkHistoryMemoryCollection;

[Collection(typeof(BookmarkHistoryMemoryCollection))]
public sealed class BookmarkHistoryMemoryTests
{
    [Fact]
    public void CsvUndoHistoryGrowsOnlyWithTheEditedText()
    {
        const int Rows = 20_000;
        const int Edits = 100;
        const long Limit = 6_000_000;
        var document = new DocumentViewModel("test.csv", _ => Task.CompletedTask);
        var text = string.Join('\n', Enumerable.Range(0, Rows).Select(row => $"k{row},v"));
        document.Load(Path.Combine(Path.GetTempPath(), "test.csv"), new TextDocumentContent(text, document.Encoding, "\n"));
        document.Bookmarks.Toggle(1);
        Edit(document, 0);
        var start = GC.GetTotalMemory(true);

        for (var edit = 1; edit <= Edits; edit++)
        {
            Edit(document, edit);
        }

        var edited = GC.GetTotalMemory(true) - start;
        for (var edit = 1; edit <= Edits; edit++)
        {
            document.EditorDocument.UndoStack.Undo();
        }

        var undone = GC.GetTotalMemory(true) - start;

        TestContext.Current.TestOutputHelper!.WriteLine($"edits {edited:N0} B, undos {undone:N0} B");
        Assert.True(edited < Limit, $"{edited:N0}");
        Assert.True(undone < Limit, $"{undone:N0}");
        GC.KeepAlive(document);
    }

    [Theory]
    [InlineData("r")]
    [InlineData("p\nq")]
    public void ReportsTheTimeToEditOneCellOfALargeDocument(string value)
    {
        const int Rows = 200_000;
        var document = new DocumentViewModel("test.csv", _ => Task.CompletedTask);
        var text = string.Join('\n', Enumerable.Range(0, Rows).Select(row => $"key{row:D10},value{row:D9}"));
        document.Load(Path.Combine(Path.GetTempPath(), "test.csv"), new TextDocumentContent(text, document.Encoding, "\n"));
        document.Bookmarks.Restore(Enumerable.Range(1, 2_000).Select(mark => mark * 100));
        document.GetCsvPreview(document.Text);
        var watch = Stopwatch.StartNew();

        Assert.True(document.TryUpdateCsvCell(document.Text, 0, 1, value));

        var edited = watch.Elapsed.TotalMilliseconds;
        watch.Restart();
        document.EditorDocument.UndoStack.Undo();
        TestContext.Current.TestOutputHelper!.WriteLine(
            $"{text.Length} chars, edit {edited:F1} ms, undo {watch.Elapsed.TotalMilliseconds:F1} ms");
        Assert.Equal(2_000, document.Bookmarks.Lines.Count);
        Assert.True(edited < 500, $"{edited}");
    }

    private static void Edit(DocumentViewModel document, int edit)
        => Assert.True(document.TryUpdateCsvCell(document.Text, 0, 1, edit % 2 == 0 ? "p\nq" : "r"));
}
