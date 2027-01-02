using Fumilume.Models;
using Fumilume.Services;
using Fumilume.ViewModels;

namespace Fumilume.Tests;

internal static class CsvEditingTestHelper
{
    public static bool ApplyCsvEdit(DocumentViewModel document, Task<CsvPreparedEdit?> preparation)
    {
        var edit = CompleteCsvWork(preparation);
        return edit is not null && document.TryApplyPreparedCsvEdit(edit);
    }

    public static T CompleteCsvWork<T>(Task<T> task)
    {
        var timeout = System.Diagnostics.Stopwatch.StartNew();
        while (!task.IsCompleted && timeout.Elapsed < TimeSpan.FromSeconds(30))
        {
            if (Avalonia.Threading.Dispatcher.UIThread.CheckAccess())
            {
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            }
            Thread.Yield();
        }
        Assert.True(task.IsCompleted, "CSV操作が完了しませんでした。");
        return task.GetAwaiter().GetResult();
    }

    public static DocumentViewModel LoadCsv(
        string source,
        string newLine,
        DocumentEncoding encoding = DocumentEncoding.Utf8)
    {
        var document = new DocumentViewModel("無題", _ => Task.CompletedTask);
        document.Load(
            @"C:\tmp\data.csv",
            new TextDocumentContent(source, encoding, newLine));
        return document;
    }

    public static string PreviewOverflowSource(Func<int, string> row)
        => string.Join(
            '\n',
            Enumerable.Range(0, CsvDocumentParser.MaxPreviewRows + 2).Select(row));
}

public sealed class CsvStructureEditTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public void InsertingAColumnKeepsTheOriginalFieldsAndMixedRecordSeparators()
    {
        const string source = "\"a,b\",keep\r\nshort\nlast,\"quoted\r\nline\",tail";
        var document = CsvEditingTestHelper.LoadCsv(source, DocumentNewLines.CrLf);

        Assert.True(CsvEditingTestHelper.ApplyCsvEdit(document, document.PrepareCsvStructureEditAsync(source, CsvTableOperation.InsertColumns, 1, 1, Token)));

        Assert.Equal("\"a,b\",,keep\r\nshort,\nlast,,\"quoted\r\nline\",tail", document.Text);
    }

    [Fact]
    public void DeletingTheInsertedColumnRestoresTheOriginalSource()
    {
        const string source = "\"a,b\",keep\r\nshort\nlast,\"quoted\r\nline\",tail";
        const string inserted = "\"a,b\",,keep\r\nshort,\nlast,,\"quoted\r\nline\",tail";
        var document = CsvEditingTestHelper.LoadCsv(inserted, DocumentNewLines.CrLf);

        Assert.True(CsvEditingTestHelper.ApplyCsvEdit(document, document.PrepareCsvStructureEditAsync(inserted, CsvTableOperation.DeleteColumns, 1, 1, Token)));

        Assert.Equal(source, document.Text);
    }

    [Fact]
    public void InsertingRowsUsesTheDocumentNewLineOnlyForAddedSeparators()
    {
        const string source = "a,b\nc,d\re,f";
        var document = CsvEditingTestHelper.LoadCsv(source, DocumentNewLines.CrLf);

        Assert.True(CsvEditingTestHelper.ApplyCsvEdit(document, document.PrepareCsvStructureEditAsync(source, CsvTableOperation.InsertRows, 1, 2, Token)));

        Assert.Equal("a,b\n,\r\n,\r\nc,d\re,f", document.Text);
    }

    [Theory]
    [InlineData("a,b", "a,b\r\n,")]
    [InlineData("a,b\n", "a,b\n,")]
    public void AppendingRowsRespectsAnExistingTerminalSeparator(string source, string expected)
    {
        var document = CsvEditingTestHelper.LoadCsv(source, DocumentNewLines.CrLf);

        Assert.True(CsvEditingTestHelper.ApplyCsvEdit(document, document.PrepareCsvStructureEditAsync(source, CsvTableOperation.InsertRows, 1, 1, Token)));

        Assert.Equal(expected, document.Text);
    }

    [Fact]
    public void AStructuralEditKeepsTheDocumentEncoding()
    {
        const string source = "first,second\r\nthird,fourth";
        var document = CsvEditingTestHelper.LoadCsv(source, DocumentNewLines.CrLf, DocumentEncoding.ShiftJis);

        Assert.True(CsvEditingTestHelper.ApplyCsvEdit(document, document.PrepareCsvStructureEditAsync(source, CsvTableOperation.InsertColumns, 2, 2, Token)));

        Assert.Equal(DocumentEncoding.ShiftJis, document.Encoding);
    }

    [Fact]
    public void AStructuralEditKeepsTheDocumentNewLine()
    {
        const string source = "first,second\r\nthird,fourth";
        var document = CsvEditingTestHelper.LoadCsv(source, DocumentNewLines.CrLf, DocumentEncoding.ShiftJis);

        Assert.True(CsvEditingTestHelper.ApplyCsvEdit(document, document.PrepareCsvStructureEditAsync(source, CsvTableOperation.InsertColumns, 2, 2, Token)));

        Assert.Equal(DocumentNewLines.CrLf, document.NewLine);
    }

    [Fact]
    public void AStructuralEditIsOneUndoableChange()
    {
        const string source = "first,second\r\nthird,fourth";
        var document = CsvEditingTestHelper.LoadCsv(source, DocumentNewLines.CrLf, DocumentEncoding.ShiftJis);
        Assert.True(CsvEditingTestHelper.ApplyCsvEdit(document, document.PrepareCsvStructureEditAsync(source, CsvTableOperation.InsertColumns, 2, 2, Token)));
        var edited = document.Text;
        Assert.Equal("first,second,,\r\nthird,fourth,,", edited);
        Assert.True(document.IsModified);

        document.EditorDocument.UndoStack.Undo();
        Assert.Equal(source, document.Text);
        Assert.False(document.IsModified);

        document.EditorDocument.UndoStack.Redo();
        Assert.Equal(edited, document.Text);
    }

    [Fact]
    public void AStructuralEditKeepsBookmarksOutsideTheInsertedRows()
    {
        const string source = "bookmark,row\nlast,row";
        var document = CsvEditingTestHelper.LoadCsv(source, DocumentNewLines.Lf);
        document.CaretIndex = document.GetLineStartOffset(1);
        Assert.True(document.ToggleBookmark());

        Assert.True(CsvEditingTestHelper.ApplyCsvEdit(document, document.PrepareCsvStructureEditAsync(
            source,
            CsvTableOperation.InsertRows,
            index: 2, 1, Token)));

        Assert.Equal("bookmark,row\nlast,row\n,", document.Text);
        Assert.Equal([1], document.Bookmarks.Lines);
    }

    [Fact]
    public void AnEmptyCsvBecomesAnEditableRow()
    {
        var document = CsvEditingTestHelper.LoadCsv(string.Empty, DocumentNewLines.Lf);

        Assert.True(CsvEditingTestHelper.ApplyCsvEdit(document, document.PrepareCsvStructureEditAsync(string.Empty, CsvTableOperation.InsertRows, 0, 1, Token)));

        Assert.Equal("\"\"", document.Text);
    }

    [Fact]
    public void ACellOfTheInsertedRowOfAnEmptyCsvCanBeEdited()
    {
        var document = CsvEditingTestHelper.LoadCsv(string.Empty, DocumentNewLines.Lf);
        Assert.True(CsvEditingTestHelper.ApplyCsvEdit(document, document.PrepareCsvStructureEditAsync(string.Empty, CsvTableOperation.InsertRows, 0, 1, Token)));

        Assert.True(document.TryUpdateCsvCell(document.Text, 0, 0, "row value"));

        Assert.Equal("row value", document.Text);
    }

    [Fact]
    public void AnEmptyCsvBecomesAnEditableColumn()
    {
        var document = CsvEditingTestHelper.LoadCsv(string.Empty, DocumentNewLines.Lf);

        Assert.True(CsvEditingTestHelper.ApplyCsvEdit(document, document.PrepareCsvStructureEditAsync(string.Empty, CsvTableOperation.InsertColumns, 0, 2, Token)));

        Assert.Equal(",", document.Text);
    }

    [Fact]
    public void ACellOfTheInsertedColumnOfAnEmptyCsvCanBeEdited()
    {
        var document = CsvEditingTestHelper.LoadCsv(string.Empty, DocumentNewLines.Lf);
        Assert.True(CsvEditingTestHelper.ApplyCsvEdit(document, document.PrepareCsvStructureEditAsync(string.Empty, CsvTableOperation.InsertColumns, 0, 2, Token)));

        Assert.True(document.TryUpdateCsvCell(document.Text, 0, 1, "column value"));

        Assert.Equal(",column value", document.Text);
    }

    [Fact]
    public void InsertingAColumnPadsUnevenRowsThroughTheInsertionPosition()
    {
        const string source = "a\nb,c,d";
        var document = CsvEditingTestHelper.LoadCsv(source, DocumentNewLines.Lf);

        Assert.True(CsvEditingTestHelper.ApplyCsvEdit(document, document.PrepareCsvStructureEditAsync(source, CsvTableOperation.InsertColumns, 2, 1, Token)));

        Assert.Equal("a,,\nb,c,,d", document.Text);
    }

    [Fact]
    public void InsertingAColumnKeepsTheCellsOfUnevenRowsInPlace()
    {
        const string source = "a\nb,c,d";
        var document = CsvEditingTestHelper.LoadCsv(source, DocumentNewLines.Lf);
        Assert.True(CsvEditingTestHelper.ApplyCsvEdit(document, document.PrepareCsvStructureEditAsync(source, CsvTableOperation.InsertColumns, 2, 1, Token)));

        var parsed = CsvDocumentParser.Parse(document.Text, Token);

        Assert.Equal([["a", "", ""], ["b", "c", "", "d"]], parsed.Rows);
    }

    [Fact]
    public void DeletingAColumnSkipsRowsThatDoNotReachIt()
    {
        const string source = "a\nb,c,d";
        var document = CsvEditingTestHelper.LoadCsv(source, DocumentNewLines.Lf);

        Assert.True(CsvEditingTestHelper.ApplyCsvEdit(document, document.PrepareCsvStructureEditAsync(source, CsvTableOperation.DeleteColumns, 1, 1, Token)));

        Assert.Equal("a\nb,d", document.Text);
    }

    [Fact]
    public void DeletingTheOnlyColumnLeavesAnEmptyDocument()
    {
        var document = CsvEditingTestHelper.LoadCsv("a\nb", DocumentNewLines.Lf);

        Assert.True(CsvEditingTestHelper.ApplyCsvEdit(document, document.PrepareCsvStructureEditAsync(document.Text, CsvTableOperation.DeleteColumns, 0, 1, Token)));

        Assert.Equal(string.Empty, document.Text);
    }

    [Fact]
    public void DeletingTheLastColumnOfAnEmptyPrefixKeepsAnEmptyRecord()
    {
        var document = CsvEditingTestHelper.LoadCsv(",value", DocumentNewLines.Lf);

        Assert.True(CsvEditingTestHelper.ApplyCsvEdit(document, document.PrepareCsvStructureEditAsync(document.Text, CsvTableOperation.DeleteColumns, 1, 1, Token)));

        Assert.Equal("\"\"", document.Text);
    }

    [Fact]
    public void DeletingTheFirstColumnOfAnEmptySuffixKeepsAnEmptyRecord()
    {
        var document = CsvEditingTestHelper.LoadCsv("value,", DocumentNewLines.Lf);

        Assert.True(CsvEditingTestHelper.ApplyCsvEdit(document, document.PrepareCsvStructureEditAsync(document.Text, CsvTableOperation.DeleteColumns, 0, 1, Token)));

        Assert.Equal("\"\"", document.Text);
    }

    [Fact]
    public void DeletingTheLastRowKeepsTheSeparatorBeforeIt()
    {
        var document = CsvEditingTestHelper.LoadCsv("a\r\nb\nc", DocumentNewLines.Lf);

        Assert.True(CsvEditingTestHelper.ApplyCsvEdit(document, document.PrepareCsvStructureEditAsync(document.Text, CsvTableOperation.DeleteRows, 2, 1, Token)));

        Assert.Equal("a\r\nb\n", document.Text);
    }

    [Theory]
    [InlineData("a\rb\n\nc", 1, 1)]
    [InlineData("a\rb\r\n\nc", 1, 1)]
    [InlineData("a\rb\rd\n\nc", 1, 2)]
    public void DeletingRowsNeverJoinsTheSurroundingSeparators(string source, int index, int count)
    {
        var document = CsvEditingTestHelper.LoadCsv(source, DocumentNewLines.Lf);

        Assert.True(CsvEditingTestHelper.ApplyCsvEdit(document, document.PrepareCsvStructureEditAsync(document.Text, CsvTableOperation.DeleteRows, index, count, Token)));

        Assert.Equal("a\r\n\nc", document.Text);
    }

    [Theory]
    [InlineData("a\r\n\nc", 1, "a\r\n\"\"\n\nc")]
    [InlineData("\nb", 0, "\"\"\n\nb")]
    [InlineData("a\r\nb", 1, "a\r\n\"\"\rb")]
    public void InsertingRowsWithCarriageReturnsNeverJoinsAFollowingLineFeed(string source, int index, string expected)
    {
        Assert.True(CsvTableEditingService.TryEdit(source, CsvTableOperation.InsertRows, index, 1, "\r", out var edited, Token));

        Assert.Equal(expected, edited);
    }

    [Fact]
    public void DeletingEveryRowLeavesAnEmptyDocument()
    {
        var document = CsvEditingTestHelper.LoadCsv("a\r\nb", DocumentNewLines.Lf);

        Assert.True(CsvEditingTestHelper.ApplyCsvEdit(document, document.PrepareCsvStructureEditAsync(document.Text, CsvTableOperation.DeleteRows, 0, 2, Token)));

        Assert.Equal(string.Empty, document.Text);
    }

    [Fact]
    public void InsertingAColumnReachesRowsAndColumnsOutsideThePreviewLimits()
    {
        var source = CsvEditingTestHelper.PreviewOverflowSource(row => $"row-{row},value-{row}");
        var document = CsvEditingTestHelper.LoadCsv(source, DocumentNewLines.Lf);
        Assert.True(CsvEditingTestHelper.ApplyCsvEdit(document, document.PrepareCsvStructureEditAsync(source, CsvTableOperation.InsertColumns, 1, 1, Token)));

        var parsed = Assert.IsType<CsvSourceDocument>(CsvDocumentParser.ParseSource(document.Text, Token));

        Assert.Equal(
            ["row-1001", "", "value-1001"],
            parsed.Rows[CsvDocumentParser.MaxPreviewRows + 1].Values);
    }

    [Fact]
    public void InsertingAColumnKeepsEveryRowOutsideThePreviewLimits()
    {
        var source = CsvEditingTestHelper.PreviewOverflowSource(row => $"row-{row},value-{row}");
        var document = CsvEditingTestHelper.LoadCsv(source, DocumentNewLines.Lf);
        Assert.True(CsvEditingTestHelper.ApplyCsvEdit(document, document.PrepareCsvStructureEditAsync(source, CsvTableOperation.InsertColumns, 1, 1, Token)));

        var parsed = Assert.IsType<CsvSourceDocument>(CsvDocumentParser.ParseSource(document.Text, Token));

        Assert.Equal(CsvDocumentParser.MaxPreviewRows + 2, parsed.Rows.Count);
    }

    [Theory]
    [InlineData(CsvTableOperation.InsertRows, -1, 1)]
    [InlineData(CsvTableOperation.InsertRows, 3, 1)]
    [InlineData(CsvTableOperation.DeleteRows, 2, 1)]
    [InlineData(CsvTableOperation.DeleteRows, 0, 3)]
    [InlineData(CsvTableOperation.InsertColumns, 3, 1)]
    [InlineData(CsvTableOperation.DeleteColumns, 2, 1)]
    [InlineData(CsvTableOperation.DeleteColumns, 0, 3)]
    [InlineData(CsvTableOperation.InsertColumns, 0, 0)]
    public void AnOutOfRangeRequestIsRejectedWithoutAChange(
        CsvTableOperation operation,
        int index,
        int count)
    {
        const string source = "a,b\nc,d";
        var document = CsvEditingTestHelper.LoadCsv(source, DocumentNewLines.Lf);

        var applied = CsvEditingTestHelper.ApplyCsvEdit(document, document.PrepareCsvStructureEditAsync(source, operation, index, count, Token));

        Assert.False(applied);
        Assert.Equal(source, document.Text);
        Assert.False(document.CanUndo);
    }

    [Fact]
    public void AStaleSnapshotIsRejected()
    {
        const string source = "a,b";
        var document = CsvEditingTestHelper.LoadCsv(source, DocumentNewLines.Lf);

        var applied = CsvEditingTestHelper.ApplyCsvEdit(document, document.PrepareCsvStructureEditAsync("stale", CsvTableOperation.InsertRows, 0, 1, Token));

        Assert.False(applied);
        Assert.Equal(source, document.Text);
    }

    [Fact]
    public void ANonCsvDocumentIsRejected()
    {
        const string source = "a,b";
        var text = LoadAsText(source);

        var applied = CsvEditingTestHelper.ApplyCsvEdit(text, text.PrepareCsvStructureEditAsync(source, CsvTableOperation.InsertRows, 0, 1, Token));

        Assert.False(applied);
    }

    [Fact]
    public void AnUnterminatedQuotedFieldRejectsRowInsertion()
    {
        const string malformed = "a,\"unterminated\nvalue";
        var document = CsvEditingTestHelper.LoadCsv(malformed, DocumentNewLines.Lf);

        var applied = CsvEditingTestHelper.ApplyCsvEdit(document, document.PrepareCsvStructureEditAsync(malformed, CsvTableOperation.InsertRows, 1, 1, Token));

        Assert.False(applied);
    }

    [Fact]
    public void AnUnterminatedQuotedFieldRejectsColumnInsertion()
    {
        const string malformed = "a,\"unterminated\nvalue";
        var document = CsvEditingTestHelper.LoadCsv(malformed, DocumentNewLines.Lf);

        var applied = CsvEditingTestHelper.ApplyCsvEdit(document, document.PrepareCsvStructureEditAsync(malformed, CsvTableOperation.InsertColumns, 1, 1, Token));

        Assert.False(applied);
    }

    [Fact]
    public void AnUnterminatedQuotedFieldLeavesTheTextUntouched()
    {
        const string malformed = "a,\"unterminated\nvalue";
        var document = CsvEditingTestHelper.LoadCsv(malformed, DocumentNewLines.Lf);
        CsvEditingTestHelper.ApplyCsvEdit(document, document.PrepareCsvStructureEditAsync(malformed, CsvTableOperation.InsertRows, 1, 1, Token));

        Assert.Equal(malformed, document.Text);
    }

    [Fact]
    public void AnExtremeRowCountIsRejectedWithoutAChange()
    {
        var document = CsvEditingTestHelper.LoadCsv("a", DocumentNewLines.Lf);

        var applied = CsvEditingTestHelper.ApplyCsvEdit(document, document.PrepareCsvStructureEditAsync(
            document.Text,
            CsvTableOperation.InsertRows,
            0,
            int.MaxValue, Token));

        Assert.False(applied);
        Assert.Equal("a", document.Text);
    }

    private static DocumentViewModel LoadAsText(string source)
    {
        var text = new DocumentViewModel("無題", _ => Task.CompletedTask);
        text.Load(
            @"C:\tmp\data.txt",
            new TextDocumentContent(source, DocumentEncoding.Utf8, DocumentNewLines.Lf));
        return text;
    }
}

public sealed class CsvCopyTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public void RowCopyUsesAllColumnsAndEscapesTsvSpecialCharacters()
    {
        const string source = "\"a\tb\",\"line\nx\",\"say \"\"hi\"\"\",comma\r\nshort";

        var copied = CsvTableEditingService.GetSelectionText(source, rows: true, 0, 2, Token);

        Assert.Equal(
            "\"a\tb\"\t\"line\nx\"\t\"say \"\"hi\"\"\"\tcomma\r\n"
            + "short\t\"\"\t\"\"\t\"\"",
            copied);
    }

    [Fact]
    public void CopyingLeavesTheDocumentUnchangedAndWithoutUndo()
    {
        const string source = "\"a\tb\",\"line\nx\"\r\nshort";
        var document = CsvEditingTestHelper.LoadCsv(source, DocumentNewLines.CrLf);

        CsvTableEditingService.GetSelectionText(source, rows: true, 0, 2, Token);

        Assert.Equal(source, document.Text);
        Assert.False(document.CanUndo);
    }

    [Fact]
    public void ColumnCopyReachesEveryRowOutsideThePreviewLimit()
    {
        var source = CsvEditingTestHelper.PreviewOverflowSource(row => $"left-{row},right-{row}");

        var copied = CsvTableEditingService.GetSelectionText(source, rows: false, 1, 1, Token);

        Assert.Equal(
            Enumerable.Range(0, CsvDocumentParser.MaxPreviewRows + 2).Select(row => $"right-{row}"),
            copied!.Split("\r\n", StringSplitOptions.None));
    }

    [Fact]
    public void AStaleSnapshotCannotBeCopied()
    {
        var document = CsvEditingTestHelper.LoadCsv("a,b\nc,d", DocumentNewLines.Lf);

        var copied = CsvEditingTestHelper.CompleteCsvWork(
            document.GetCsvCellRangeTextAsync("stale", new CsvCellRange(0, 0, 1, 2), Token));

        Assert.Null(copied);
    }

    [Fact]
    public void ANonCsvDocumentCannotBeCopied()
    {
        const string source = "a,b";
        var text = new DocumentViewModel("無題", _ => Task.CompletedTask);
        text.Load(
            @"C:\tmp\data.txt",
            new TextDocumentContent(source, DocumentEncoding.Utf8, DocumentNewLines.Lf));

        var copied = CsvEditingTestHelper.CompleteCsvWork(
            text.GetCsvCellRangeTextAsync(source, new CsvCellRange(0, 0, 1, 2), Token));

        Assert.Null(copied);
    }

    [Fact]
    public void RowsBeyondTheLastRowCannotBeCopied()
        => Assert.Null(CsvTableEditingService.GetSelectionText("a,b\nc,d", rows: true, 2, 1, Token));

    [Fact]
    public void ColumnsBeyondTheLastColumnCannotBeCopied()
        => Assert.Null(CsvTableEditingService.GetSelectionText("a,b\nc,d", rows: false, 1, 2, Token));

    [Fact]
    public void ACountOfZeroCannotBeCopied()
        => Assert.Null(CsvTableEditingService.GetSelectionText("a,b\nc,d", rows: false, 0, 0, Token));

    [Fact]
    public void RowsOfAnEmptyCsvCannotBeCopied()
        => Assert.Null(CsvTableEditingService.GetSelectionText(string.Empty, rows: true, 0, 1, Token));

    [Fact]
    public void ColumnsOfAnEmptyCsvCannotBeCopied()
        => Assert.Null(CsvTableEditingService.GetSelectionText(string.Empty, rows: false, 0, 1, Token));

    [Fact]
    public void ACellRangeIncludesMissingCellsAndQuotesTsvSpecialCharacters()
    {
        const string source = "a,\"b\tc\"\nshort";
        var document = CsvEditingTestHelper.LoadCsv(source, DocumentNewLines.Lf);

        var copied = CsvEditingTestHelper.CompleteCsvWork(
            document.GetCsvCellRangeTextAsync(source, new CsvCellRange(0, 0, 2, 2), Token));

        Assert.Equal("a\t\"b\tc\"\r\nshort\t\"\"", copied);
    }

    [Fact]
    public void ACellRangeCopyLeavesTheDocumentUnchangedAndWithoutUndo()
    {
        const string source = "a,\"b\tc\"\nshort";
        var document = CsvEditingTestHelper.LoadCsv(source, DocumentNewLines.Lf);

        CsvEditingTestHelper.CompleteCsvWork(
            document.GetCsvCellRangeTextAsync(source, new CsvCellRange(0, 0, 2, 2), Token));

        Assert.Equal(source, document.Text);
        Assert.False(document.CanUndo);
    }

    [Fact]
    public void AnEmptyCellIsCopiedAsOneQuotedEmptyCell()
    {
        const string source = "a\n\"\"";
        var document = CsvEditingTestHelper.LoadCsv(source, DocumentNewLines.Lf);

        var copied = CsvEditingTestHelper.CompleteCsvWork(
            document.GetCsvCellRangeTextAsync(source, new CsvCellRange(1, 0, 1, 1), Token));

        Assert.Equal("\"\"", copied);
    }

    [Fact]
    public void TwoRowsEndingInAnEmptyCellAreCopiedWithTheEmptyLastRow()
    {
        const string source = "a\n\"\"";
        var document = CsvEditingTestHelper.LoadCsv(source, DocumentNewLines.Lf);

        var copied = CsvEditingTestHelper.CompleteCsvWork(
            document.GetCsvCellRangeTextAsync(source, new CsvCellRange(0, 0, 2, 1), Token));

        Assert.Equal("a\r\n\"\"", copied);
    }

    [Fact]
    public void AnEmptyCellCopyPastesBackAsOneEmptyCell()
    {
        var target = CsvEditingTestHelper.LoadCsv("old", DocumentNewLines.Lf);

        Assert.True(CsvEditingTestHelper.ApplyCsvEdit(target, target.PrepareCsvPasteAsync("old", 0, 0, "\"\"", Token)));

        Assert.Equal("\"\"", target.Text);
    }

    [Fact]
    public void ACopiedTwoRowsEndingInAnEmptyCellPasteBackAsTwoRows()
    {
        const string targetSource = "old-1\nold-2";
        var target = CsvEditingTestHelper.LoadCsv(targetSource, DocumentNewLines.Lf);

        Assert.True(CsvEditingTestHelper.ApplyCsvEdit(target, target.PrepareCsvPasteAsync(targetSource, 0, 0, "a\r\n\"\"", Token)));

        Assert.Equal("a\n\"\"", target.Text);
    }

    [Fact]
    public void ARangeBeyondTheIntegerLimitCannotBeCopied()
    {
        const string source = "a,b\nc,d";
        var document = CsvEditingTestHelper.LoadCsv(source, DocumentNewLines.Lf);

        var copied = CsvEditingTestHelper.CompleteCsvWork(document.GetCsvCellRangeTextAsync(
            source,
            new CsvCellRange(0, 0, int.MaxValue, 1), Token));

        Assert.Null(copied);
    }

    [Fact]
    public void ARangeOfAnUnterminatedQuotedFieldCannotBeCopied()
    {
        const string malformedSource = "a,\"unterminated\nvalue";
        var malformed = CsvEditingTestHelper.LoadCsv(malformedSource, DocumentNewLines.Lf);

        var copied = CsvEditingTestHelper.CompleteCsvWork(
            malformed.GetCsvCellRangeTextAsync(malformedSource, new CsvCellRange(0, 0, 1, 1), Token));

        Assert.Null(copied);
    }
}

public sealed class CsvRangeEditTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public void ClearChangesOnlyExistingValues()
    {
        const string source = "\"keep\",remove\r\nshort,\"quoted\"";
        var document = CsvEditingTestHelper.LoadCsv(source, DocumentNewLines.CrLf);

        Assert.True(CsvEditingTestHelper.ApplyCsvEdit(document, document.PrepareCsvClearAsync(source, new CsvCellRange(0, 1, 2, 1), Token)));

        Assert.Equal("\"keep\",\r\nshort,", document.Text);
    }

    [Fact]
    public void AClearIsOneUndoableChange()
    {
        const string source = "\"keep\",remove\r\nshort,\"quoted\"";
        var document = CsvEditingTestHelper.LoadCsv(source, DocumentNewLines.CrLf);
        Assert.True(CsvEditingTestHelper.ApplyCsvEdit(document, document.PrepareCsvClearAsync(source, new CsvCellRange(0, 1, 2, 1), Token)));

        document.EditorDocument.UndoStack.Undo();
        Assert.Equal(source, document.Text);

        document.EditorDocument.UndoStack.Redo();
        Assert.Equal("\"keep\",\r\nshort,", document.Text);
    }

    [Fact]
    public void ClearingEmptyAndMissingCellsLeavesTheTextUnchanged()
    {
        const string source = "a,\nshort";
        var document = CsvEditingTestHelper.LoadCsv(source, DocumentNewLines.Lf);

        Assert.True(CsvEditingTestHelper.ApplyCsvEdit(document, document.PrepareCsvClearAsync(source, new CsvCellRange(0, 1, 2, 1), Token)));

        Assert.Equal(source, document.Text);
    }

    [Fact]
    public void ClearingEmptyAndMissingCellsCreatesNoUndoEntry()
    {
        const string source = "a,\nshort";
        var document = CsvEditingTestHelper.LoadCsv(source, DocumentNewLines.Lf);
        CsvEditingTestHelper.ApplyCsvEdit(document, document.PrepareCsvClearAsync(source, new CsvCellRange(0, 1, 2, 1), Token));

        Assert.False(document.CanUndo);
    }

    [Fact]
    public void FillDownPadsUnevenRowsWithoutChangingOutsideColumns()
    {
        const string source = "top,\"x,y\"\nold\nlast,keep,hidden";
        var document = CsvEditingTestHelper.LoadCsv(source, DocumentNewLines.Lf);

        Assert.True(CsvEditingTestHelper.ApplyCsvEdit(document, document.PrepareCsvFillAsync(source, new CsvCellRange(0, 0, 3, 2), down: true, Token)));

        Assert.Equal("top,\"x,y\"\ntop,\"x,y\"\ntop,\"x,y\",hidden", document.Text);
    }

    [Fact]
    public void FillRightPadsUnevenRows()
    {
        const string source = "seed,a,b\n\"q,r\",x";
        var document = CsvEditingTestHelper.LoadCsv(source, DocumentNewLines.Lf);

        Assert.True(CsvEditingTestHelper.ApplyCsvEdit(document, document.PrepareCsvFillAsync(
            source,
            new CsvCellRange(0, 0, 2, 3),
            down: false, Token)));

        Assert.Equal("seed,seed,seed\n\"q,r\",\"q,r\",\"q,r\"", document.Text);
    }

    [Fact]
    public void PasteParsesQuotedTsvAndAddsMissingRowsAndColumnsWithTheDocumentNewLine()
    {
        const string source = "\"keep\",old\r\nshort";
        var document = CsvEditingTestHelper.LoadCsv(source, DocumentNewLines.CrLf);
        const string clipboard = "one\ttwo\r\n\"three\nline\"\tfour";

        Assert.True(CsvEditingTestHelper.ApplyCsvEdit(document, document.PrepareCsvPasteAsync(source, 1, 1, clipboard, Token)));

        Assert.Equal("\"keep\",old\r\nshort,one,two\r\n,\"three\r\nline\",four", document.Text);
    }

    [Fact]
    public void APasteIsOneUndoableChange()
    {
        const string source = "\"keep\",old\r\nshort";
        var document = CsvEditingTestHelper.LoadCsv(source, DocumentNewLines.CrLf);
        const string clipboard = "one\ttwo\r\n\"three\nline\"\tfour";
        Assert.True(CsvEditingTestHelper.ApplyCsvEdit(document, document.PrepareCsvPasteAsync(source, 1, 1, clipboard, Token)));
        var pasted = document.Text;

        document.EditorDocument.UndoStack.Undo();
        Assert.Equal(source, document.Text);

        document.EditorDocument.UndoStack.Redo();
        Assert.Equal(pasted, document.Text);
    }

    [Fact]
    public void PasteExpandingTheLastExistingRowKeepsItsSuffixBeforeNewRows()
    {
        const string source = "a";
        var document = CsvEditingTestHelper.LoadCsv(source, DocumentNewLines.Lf);

        Assert.True(CsvEditingTestHelper.ApplyCsvEdit(document, document.PrepareCsvPasteAsync(source, 0, 0, "x\ty\n1\t2", Token)));

        Assert.Equal("x,y\n1,2", document.Text);
    }

    [Fact]
    public void AnExpandingPasteIsUndoneToTheOriginalText()
    {
        const string source = "a";
        var document = CsvEditingTestHelper.LoadCsv(source, DocumentNewLines.Lf);
        Assert.True(CsvEditingTestHelper.ApplyCsvEdit(document, document.PrepareCsvPasteAsync(source, 0, 0, "x\ty\n1\t2", Token)));

        document.EditorDocument.UndoStack.Undo();

        Assert.Equal(source, document.Text);
    }

    [Fact]
    public void ARangeEditKeepsBookmarksOnUntouchedRows()
    {
        const string source = "edit,here\nmiddle,keep\nbookmark,row";
        var document = CsvEditingTestHelper.LoadCsv(source, DocumentNewLines.Lf);
        document.CaretIndex = document.GetLineStartOffset(3);
        Assert.True(document.ToggleBookmark());

        Assert.True(CsvEditingTestHelper.ApplyCsvEdit(document, document.PrepareCsvClearAsync(source, new CsvCellRange(0, 0, 2, 1), Token)));

        Assert.Equal(",here\n,keep\nbookmark,row", document.Text);
        Assert.Equal([3], document.Bookmarks.Lines);
    }

    [Fact]
    public void PasteTreatsCommaOnlyTextAsOneCell()
    {
        var source = CsvEditingTestHelper.PreviewOverflowSource(row => $"row-{row},keep-{row}");
        var document = CsvEditingTestHelper.LoadCsv(source, DocumentNewLines.Lf);
        Assert.True(CsvEditingTestHelper.ApplyCsvEdit(document, document.PrepareCsvPasteAsync(source, 0, 0, "comma,value", Token)));

        var parsed = Assert.IsType<CsvSourceDocument>(CsvDocumentParser.ParseSource(document.Text, Token));

        Assert.Equal(["comma,value", "keep-0"], parsed.Rows[0].Values);
    }

    [Fact]
    public void PastePreservesRowsOutsideThePreviewLimit()
    {
        var source = CsvEditingTestHelper.PreviewOverflowSource(row => $"row-{row},keep-{row}");
        var document = CsvEditingTestHelper.LoadCsv(source, DocumentNewLines.Lf);
        Assert.True(CsvEditingTestHelper.ApplyCsvEdit(document, document.PrepareCsvPasteAsync(source, 0, 0, "comma,value", Token)));

        var parsed = Assert.IsType<CsvSourceDocument>(CsvDocumentParser.ParseSource(document.Text, Token));

        Assert.Equal(
            ["row-1001", "keep-1001"],
            parsed.Rows[CsvDocumentParser.MaxPreviewRows + 1].Values);
    }

    [Fact]
    public void AFillThatChangesNothingCreatesNoUndoEntry()
    {
        const string source = "a,b";
        var document = CsvEditingTestHelper.LoadCsv(source, DocumentNewLines.Lf);

        Assert.True(CsvEditingTestHelper.ApplyCsvEdit(document, document.PrepareCsvFillAsync(
            source,
            new CsvCellRange(0, 0, 1, 2),
            down: true, Token)));

        Assert.False(document.CanUndo);
    }

    [Fact]
    public void APasteThatChangesNothingCreatesNoUndoEntry()
    {
        const string source = "a,b";
        var document = CsvEditingTestHelper.LoadCsv(source, DocumentNewLines.Lf);

        Assert.True(CsvEditingTestHelper.ApplyCsvEdit(document, document.PrepareCsvPasteAsync(source, 0, 0, "a\tb", Token)));

        Assert.False(document.CanUndo);
    }

    [Fact]
    public void APasteThatChangesNothingLeavesTheText()
    {
        const string source = "a,b";
        var document = CsvEditingTestHelper.LoadCsv(source, DocumentNewLines.Lf);
        CsvEditingTestHelper.ApplyCsvEdit(document, document.PrepareCsvPasteAsync(source, 0, 0, "a\tb", Token));

        Assert.Equal(source, document.Text);
    }

    [Fact]
    public void AStaleSnapshotCannotBeCleared()
    {
        var document = CsvEditingTestHelper.LoadCsv("a,b\nc,d", DocumentNewLines.Lf);

        var applied = CsvEditingTestHelper.ApplyCsvEdit(document, document.PrepareCsvClearAsync("stale", new CsvCellRange(0, 0, 1, 1), Token));

        Assert.False(applied);
    }

    [Fact]
    public void AStaleSnapshotCannotBeFilled()
    {
        var document = CsvEditingTestHelper.LoadCsv("a,b\nc,d", DocumentNewLines.Lf);

        var applied = CsvEditingTestHelper.ApplyCsvEdit(document, document.PrepareCsvFillAsync("stale", new CsvCellRange(0, 0, 1, 1), down: true, Token));

        Assert.False(applied);
    }

    [Fact]
    public void AStaleSnapshotCannotReceiveAPaste()
    {
        var document = CsvEditingTestHelper.LoadCsv("a,b\nc,d", DocumentNewLines.Lf);

        var applied = CsvEditingTestHelper.ApplyCsvEdit(document, document.PrepareCsvPasteAsync("stale", 0, 0, "x", Token));

        Assert.False(applied);
    }

    [Fact]
    public void APasteOfAnUnterminatedQuotedFieldIsRejected()
    {
        const string source = "a,b\nc,d";
        var document = CsvEditingTestHelper.LoadCsv(source, DocumentNewLines.Lf);

        var applied = CsvEditingTestHelper.ApplyCsvEdit(document, document.PrepareCsvPasteAsync(source, 0, 0, "\"unterminated", Token));

        Assert.False(applied);
    }

    [Fact]
    public void RejectedRangeRequestsLeaveTheTextAndUndoUntouched()
    {
        const string source = "a,b\nc,d";
        var document = CsvEditingTestHelper.LoadCsv(source, DocumentNewLines.Lf);
        var range = new CsvCellRange(0, 0, 1, 1);
        CsvEditingTestHelper.ApplyCsvEdit(document, document.PrepareCsvClearAsync("stale", range, Token));
        CsvEditingTestHelper.ApplyCsvEdit(document, document.PrepareCsvFillAsync("stale", range, down: true, Token));
        CsvEditingTestHelper.ApplyCsvEdit(document, document.PrepareCsvPasteAsync("stale", 0, 0, "x", Token));
        CsvEditingTestHelper.ApplyCsvEdit(document, document.PrepareCsvPasteAsync(source, 0, 0, "\"unterminated", Token));

        Assert.Equal(source, document.Text);
        Assert.False(document.CanUndo);
    }

    [Fact]
    public void AnUnterminatedQuotedFieldRejectsClear()
    {
        const string source = "a,\"unterminated\nvalue";
        var malformed = CsvEditingTestHelper.LoadCsv(source, DocumentNewLines.Lf);

        var applied = CsvEditingTestHelper.ApplyCsvEdit(malformed, malformed.PrepareCsvClearAsync(source, new CsvCellRange(0, 0, 1, 1), Token));

        Assert.False(applied);
        Assert.Equal(source, malformed.Text);
    }

    [Fact]
    public void AnUnterminatedQuotedFieldRejectsFill()
    {
        const string source = "a,\"unterminated\nvalue";
        var malformed = CsvEditingTestHelper.LoadCsv(source, DocumentNewLines.Lf);

        var applied = CsvEditingTestHelper.ApplyCsvEdit(malformed, malformed.PrepareCsvFillAsync(source, new CsvCellRange(0, 0, 1, 1), down: true, Token));

        Assert.False(applied);
        Assert.Equal(source, malformed.Text);
    }

    [Fact]
    public void AnUnterminatedQuotedFieldRejectsPaste()
    {
        const string source = "a,\"unterminated\nvalue";
        var malformed = CsvEditingTestHelper.LoadCsv(source, DocumentNewLines.Lf);

        var applied = CsvEditingTestHelper.ApplyCsvEdit(malformed, malformed.PrepareCsvPasteAsync(source, 0, 0, "x", Token));

        Assert.False(applied);
        Assert.Equal(source, malformed.Text);
    }
}

public sealed class CsvTableEditingLimitTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private static readonly CsvCellRange OneCell = new(0, 0, 1, 1);

    [Fact]
    public void TryEditRejectsAnOversizedSourceAsItIs()
    {
        var oversized = new string('x', CsvTableEditingService.MaximumSourceLength + 1);

        var accepted = CsvTableEditingService.TryEdit(
            oversized, CsvTableOperation.InsertRows, 0, 1, "\n", out var edited, Token);

        Assert.False(accepted);
        Assert.Same(oversized, edited);
    }

    [Fact]
    public void GetSelectionTextRejectsAnOversizedSource()
    {
        var oversized = new string('x', CsvTableEditingService.MaximumSourceLength + 1);

        Assert.Null(CsvTableEditingService.GetSelectionText(oversized, rows: true, 0, 1, Token));
    }

    [Fact]
    public void GetRangeTextRejectsAnOversizedSource()
    {
        var oversized = new string('x', CsvTableEditingService.MaximumSourceLength + 1);

        Assert.Null(CsvTableEditingService.GetRangeText(oversized, OneCell, Token));
    }

    [Fact]
    public void TryClearRejectsAnOversizedSourceAsItIs()
    {
        var oversized = new string('x', CsvTableEditingService.MaximumSourceLength + 1);

        var accepted = CsvTableEditingService.TryClear(oversized, OneCell, out var edited, Token);

        Assert.False(accepted);
        Assert.Same(oversized, edited);
    }

    [Fact]
    public void TryFillRejectsAnOversizedSourceAsItIs()
    {
        var oversized = new string('x', CsvTableEditingService.MaximumSourceLength + 1);

        var accepted = CsvTableEditingService.TryFill(oversized, OneCell, down: true, out var edited, Token);

        Assert.False(accepted);
        Assert.Same(oversized, edited);
    }

    [Fact]
    public void TryPasteRejectsAnOversizedClipboardAndKeepsTheSource()
    {
        var oversized = new string('x', CsvTableEditingService.MaximumSourceLength + 1);

        var accepted = CsvTableEditingService.TryPaste("value", 0, 0, oversized, "\n", out var edited, Token);

        Assert.False(accepted);
        Assert.Equal("value", edited);
    }

    [Fact]
    public void ATableOfExactlyTheCellLimitIsAccepted()
    {
        var accepted = CsvTableEditingService.TryEdit(
            string.Empty,
            CsvTableOperation.InsertColumns,
            0,
            CsvTableEditingService.MaximumCellCount,
            "\n",
            out var atLimit,
            Token);

        Assert.True(accepted);
        Assert.Equal(CsvTableEditingService.MaximumCellCount, atLimit.Length + 1);
    }

    [Fact]
    public void OneCellOverTheCellLimitIsRejectedAsItIs()
    {
        const string source = "a";

        var accepted = CsvTableEditingService.TryEdit(
            source,
            CsvTableOperation.InsertColumns,
            0,
            CsvTableEditingService.MaximumCellCount,
            "\n",
            out var rejected,
            Token);

        Assert.False(accepted);
        Assert.Same(source, rejected);
    }

    [Fact]
    public void FillRejectsAResultBeyondTheCharacterBudgetAsItIs()
    {
        var seed = new string('x', 1024 * 1024);
        var source = seed + "\na\nb\nc\nd\ne\nf\ng\nh";

        var accepted = CsvTableEditingService.TryFill(
            source,
            new CsvCellRange(0, 0, 9, 1),
            down: true,
            out var edited,
            Token);

        Assert.False(accepted);
        Assert.Same(source, edited);
    }

    [Fact]
    public void PasteRejectsMaterializingMoreThanTheCellLimitAsItIs()
    {
        const string source = "a";

        var accepted = CsvTableEditingService.TryPaste(
            source,
            0,
            CsvTableEditingService.MaximumCellCount,
            "x",
            "\n",
            out var edited,
            Token);

        Assert.False(accepted);
        Assert.Same(source, edited);
    }

    [Fact]
    public void TryEditObservesCancellation()
        => Assert.Throws<OperationCanceledException>(() =>
            CsvTableEditingService.TryEdit(
                "value", CsvTableOperation.InsertRows, 0, 1, "\n", out _, Canceled()));

    [Fact]
    public void GetSelectionTextObservesCancellation()
        => Assert.Throws<OperationCanceledException>(() =>
            CsvTableEditingService.GetSelectionText("value", rows: true, 0, 1, Canceled()));

    [Fact]
    public void GetRangeTextObservesCancellation()
        => Assert.Throws<OperationCanceledException>(() =>
            CsvTableEditingService.GetRangeText("value", OneCell, Canceled()));

    [Fact]
    public void TryClearObservesCancellation()
        => Assert.Throws<OperationCanceledException>(() =>
            CsvTableEditingService.TryClear("value", OneCell, out _, Canceled()));

    [Fact]
    public void TryFillObservesCancellation()
        => Assert.Throws<OperationCanceledException>(() =>
            CsvTableEditingService.TryFill("value", OneCell, down: true, out _, Canceled()));

    [Fact]
    public void TryPasteObservesCancellation()
        => Assert.Throws<OperationCanceledException>(() =>
            CsvTableEditingService.TryPaste("value", 0, 0, "new", "\n", out _, Canceled()));

    private static CancellationToken Canceled() => new(canceled: true);
}
