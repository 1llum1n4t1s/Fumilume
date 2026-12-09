using System.Text;
using Fumilume.Models;
using Fumilume.Services;
using Fumilume.ViewModels;

namespace Fumilume.Tests;

/// <summary>CsvTableEditingService.TrySort（cccc 42）。入力はCSV全文、期待値は並べ替え後の全文。</summary>
public sealed class TrySortTests
{
    [Fact]
    public void NumbersComeBeforeTextAndEqualNumbersKeepTheirOrder()
        => Assert.Equal(
            "2,two\n10,first-ten\n1e1,second-ten\napple,text",
            Sort("10,first-ten\n2,two\n1e1,second-ten\napple,text", descending: false));

    [Fact]
    public void DescendingPutsTextFirstAndEqualNumbersKeepTheirOrder()
        => Assert.Equal(
            "apple,text\n10,first-ten\n1e1,second-ten\n2,two",
            Sort("10,first-ten\n2,two\n1e1,second-ten\napple,text", descending: true));

    [Fact]
    public void NegativeAndDecimalNumbersAreOrderedByValue()
        => Assert.Equal("-10\n-1\n0.5", Sort("0.5\n-10\n-1", descending: false));

    [Fact]
    public void TextIsOrderedIgnoringCase()
        => Assert.Equal("A\nb\nC", Sort("b\nC\nA", descending: false));

    [Fact]
    public void EmptyAndMissingKeysComeLastWhenAscending()
        => Assert.Equal(
            "a,1\nb,2\nmissing\nempty,",
            Sort("b,2\nmissing\nempty,\na,1", column: 1, descending: false));

    [Fact]
    public void EmptyAndMissingKeysComeLastWhenDescending()
        => Assert.Equal(
            "b,2\na,1\nmissing\nempty,",
            Sort("b,2\nmissing\nempty,\na,1", column: 1, descending: true));

    [Fact]
    public void TheFirstRecordStaysOnTopWhenItIsKeptAsAHeader()
        => Assert.Equal(
            "name,score\na,1\nb,2",
            Sort("name,score\nb,2\na,1", column: 1, descending: false, keepFirstRow: true));

    [Fact]
    public void TheFirstRecordIsSortedLikeAnyOtherWhenItIsNotKept()
        => Assert.Equal(
            "a,1\nb,2\nname,score",
            Sort("name,score\nb,2\na,1", column: 1, descending: false, keepFirstRow: false));

    [Fact]
    public void RawRecordsMoveWithTheDelimiterOfTheirTargetPosition()
        => Assert.Equal(
            "\"m\nline\",1\r\nz,\"2\"\n\"a,raw\",\"10\"",
            Sort("z,\"2\"\r\n\"a,raw\",\"10\"\n\"m\nline\",1", column: 1, descending: false));

    [Fact]
    public void ARawEmptyRecordMovedToTheEndOfTheFileIsWrittenAsEmptyQuotes()
        => Assert.Equal("a\nz\n\"\"", Sort("z\n\na", descending: false));

    [Fact]
    public void ARawEmptyRecordMovedToTheEndOfTheFileStaysARecord()
    {
        var parsed = Assert.IsType<CsvSourceDocument>(CsvDocumentParser.ParseSource(
            Sort("z\n\na", descending: false),
            TestContext.Current.CancellationToken));

        Assert.Equal(["a", "z", ""], parsed.Rows.Select(row => row.Values[0]));
    }

    [Fact]
    public void EmptyRecordsWhereSeparateCrAndLfWouldMergeAreWrittenAsEmptyQuotes()
        => Assert.Equal("b\nq\rz\r\"\"\n\n", Sort("\nz\r\rq\nb\n", descending: false));

    [Fact]
    public void EmptyRecordsWhereSeparateCrAndLfWouldMergeStayFiveRecords()
    {
        var parsed = Assert.IsType<CsvSourceDocument>(CsvDocumentParser.ParseSource(
            Sort("\nz\r\rq\nb\n", descending: false),
            TestContext.Current.CancellationToken));

        Assert.Equal(["b", "q", "z", "", ""], parsed.Rows.Select(row => row.Values[0]));
    }

    [Fact]
    public void RowsBeyondThePreviewLimitAreSorted()
    {
        var source = string.Join(
            '\n',
            Enumerable.Range(0, CsvDocumentParser.MaxPreviewRows + 2)
                .Reverse()
                .Select(row => $"{row},value-{row}"));

        var parsed = Assert.IsType<CsvSourceDocument>(CsvDocumentParser.ParseSource(
            Sort(source, descending: false),
            TestContext.Current.CancellationToken));

        Assert.Equal(
            Enumerable.Range(0, CsvDocumentParser.MaxPreviewRows + 2).Select(row => row.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            parsed.Rows.Select(row => row.Values[0]));
    }

    [Fact]
    public void OnlyTheChangedSpanOfRecordsIsReplaced()
    {
        const string source = "a\nc\nb\nd";

        var edits = Edits(source, descending: false);

        Assert.Equal([new CsvSourceEdit(2, 3, "b\nc")], edits);
    }

    [Fact]
    public void TheReportedEditTurnsTheSourceIntoTheSortedText()
    {
        const string source = "b\na\nz";

        var edits = Edits(source, descending: false);

        var edit = Assert.Single(edits);
        Assert.Equal(
            Sort(source, descending: false),
            source.Remove(edit.Offset, edit.Length).Insert(edit.Offset, edit.Replacement));
    }

    [Fact]
    public void AnAlreadySortedSourceIsAcceptedWithoutAnEdit()
    {
        const string source = "a\nb\nc";

        var accepted = CsvTableEditingService.TrySort(
            source, 0, descending: false, keepFirstRow: false,
            out var edited, out var edits, TestContext.Current.CancellationToken);

        Assert.True(accepted);
        Assert.Same(source, edited);
        Assert.Empty(edits);
    }

    [Fact]
    public void ASingleRecordIsAcceptedWithoutAnEdit()
    {
        const string source = "only";

        var accepted = CsvTableEditingService.TrySort(
            source, 0, descending: false, keepFirstRow: false,
            out var edited, out var edits, TestContext.Current.CancellationToken);

        Assert.True(accepted);
        Assert.Same(source, edited);
        Assert.Empty(edits);
    }

    [Fact]
    public void AHeaderPlusOneRecordIsAcceptedWithoutAnEdit()
    {
        const string source = "name\nb";

        var accepted = CsvTableEditingService.TrySort(
            source, 0, descending: false, keepFirstRow: true,
            out var edited, out var edits, TestContext.Current.CancellationToken);

        Assert.True(accepted);
        Assert.Same(source, edited);
        Assert.Empty(edits);
    }

    [Fact]
    public void ACsvOverTheSourceLimitIsRejectedAsItIs()
    {
        var oversized = new string('x', CsvTableEditingService.MaximumSourceLength + 1);

        var accepted = CsvTableEditingService.TrySort(
            oversized, 0, descending: false, keepFirstRow: false,
            out var edited, out var edits, TestContext.Current.CancellationToken);

        Assert.False(accepted);
        Assert.Same(oversized, edited);
        Assert.Empty(edits);
    }

    [Fact]
    public void AnUnterminatedQuoteIsRejectedAsItIs()
    {
        const string malformed = "b\n\"unterminated";

        var accepted = CsvTableEditingService.TrySort(
            malformed, 0, descending: false, keepFirstRow: false,
            out var edited, out var edits, TestContext.Current.CancellationToken);

        Assert.False(accepted);
        Assert.Same(malformed, edited);
        Assert.Empty(edits);
    }

    [Fact]
    public void AResultBeyondTheResultLimitIsRejectedAsItIs()
    {
        // 空レコードが末尾へ移ると、空文字を明示する2文字が増えて、並べ替え後の全文が上限を超える。
        var source = new string('x', CsvTableEditingService.MaximumSourceLength - 3) + "\n\nz";

        var accepted = CsvTableEditingService.TrySort(
            source, 0, descending: false, keepFirstRow: false,
            out var edited, out var edits, TestContext.Current.CancellationToken);

        Assert.False(accepted);
        Assert.Same(source, edited);
        Assert.Empty(edits);
    }

    [Fact]
    public void AColumnBeyondTheLastColumnIsRejectedAsItIs()
    {
        const string source = "b,2\na,1";

        var accepted = CsvTableEditingService.TrySort(
            source, 2, descending: false, keepFirstRow: false,
            out var edited, out var edits, TestContext.Current.CancellationToken);

        Assert.False(accepted);
        Assert.Same(source, edited);
        Assert.Empty(edits);
    }

    [Fact]
    public void ANegativeColumnIsRejectedAsItIs()
    {
        const string source = "b,2\na,1";

        var accepted = CsvTableEditingService.TrySort(
            source, -1, descending: false, keepFirstRow: false,
            out var edited, out var edits, TestContext.Current.CancellationToken);

        Assert.False(accepted);
        Assert.Same(source, edited);
        Assert.Empty(edits);
    }

    [Fact]
    public void ANullSourceIsRefused()
        => Assert.Throws<ArgumentNullException>(() => CsvTableEditingService.TrySort(
            null!, 0, descending: false, keepFirstRow: false,
            out _, out _, TestContext.Current.CancellationToken));

    [Fact]
    public void ACanceledTokenStopsTheSort()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        Assert.Throws<OperationCanceledException>(() => CsvTableEditingService.TrySort(
            "b\na", 0, descending: false, keepFirstRow: false,
            out _, out _, cancellation.Token));
    }

    private static string Sort(
        string source,
        int column = 0,
        bool descending = false,
        bool keepFirstRow = false)
    {
        Assert.True(CsvTableEditingService.TrySort(
            source,
            column,
            descending,
            keepFirstRow,
            out var edited,
            out _,
            TestContext.Current.CancellationToken));
        return edited;
    }

    private static IReadOnlyList<CsvSourceEdit> Edits(string source, bool descending)
    {
        Assert.True(CsvTableEditingService.TrySort(
            source,
            0,
            descending,
            keepFirstRow: false,
            out _,
            out var edits,
            TestContext.Current.CancellationToken));
        return edits;
    }
}

/// <summary>DocumentViewModel.PrepareCsvSortAsync。背景の準備、古い文書の拒否、ブックマークと元に戻す操作。</summary>
[Collection(HeadlessAppCollection.Name)]
public sealed class PrepareCsvSortTests(HeadlessAppFixture fixture)
{
    [Fact]
    public void AStaleDocumentIsRejectedWhenApplyingThePreparedSort() => fixture.Run(() =>
        SingleThreadedAsync.Run(async () =>
    {
        const string source = "b\na";
        var document = LoadCsv(source);
        var edit = await document.PrepareCsvSortAsync(
            source,
            0,
            descending: false,
            keepFirstRow: false,
            TestContext.Current.CancellationToken);
        Assert.NotNull(edit);

        document.Text = "newer";

        Assert.False(document.TryApplyPreparedCsvEdit(edit!));
        Assert.Equal("newer", document.Text);
    }));

    [Fact]
    public void ABookmarkOnThePinnedHeaderSurvivesTheSort() => fixture.Run(() =>
        SingleThreadedAsync.Run(async () =>
    {
        const string source = "name,score\nb,2\na,1";
        var document = LoadCsv(source);
        document.CaretIndex = document.GetLineStartOffset(1);
        Assert.True(document.ToggleBookmark());

        var edit = await document.PrepareCsvSortAsync(
            source,
            1,
            descending: false,
            keepFirstRow: true,
            TestContext.Current.CancellationToken);

        Assert.NotNull(edit);
        Assert.True(document.TryApplyPreparedCsvEdit(edit!));
        Assert.Equal("name,score\na,1\nb,2", document.Text);
        Assert.Equal([1], document.Bookmarks.Lines);
    }));

    [Fact]
    public void ABookmarkOnThePinnedHeaderSurvivesUndoOfTheSort() => fixture.Run(() =>
        SingleThreadedAsync.Run(async () =>
    {
        const string source = "name,score\nb,2\na,1";
        var document = LoadCsv(source);
        document.CaretIndex = document.GetLineStartOffset(1);
        Assert.True(document.ToggleBookmark());
        var edit = await document.PrepareCsvSortAsync(
            source,
            1,
            descending: false,
            keepFirstRow: true,
            TestContext.Current.CancellationToken);
        Assert.True(document.TryApplyPreparedCsvEdit(edit!));

        document.EditorDocument.UndoStack.Undo();

        Assert.Equal(source, document.Text);
        Assert.Equal([1], document.Bookmarks.Lines);
    }));

    [Fact]
    public void AMixedDelimiterEmptyRecordSortKeepsEveryRow() => fixture.Run(() =>
        SingleThreadedAsync.Run(async () =>
    {
        const string source = "\nz\ra\n";
        var document = LoadCsv(source);
        var edit = await document.PrepareCsvSortAsync(
            source,
            0,
            descending: false,
            keepFirstRow: false,
            TestContext.Current.CancellationToken);

        Assert.NotNull(edit);
        Assert.True(document.TryApplyPreparedCsvEdit(edit!));
        Assert.Equal("a\nz\r\"\"\n", document.Text);
        var parsed = Assert.IsType<CsvSourceDocument>(CsvDocumentParser.ParseSource(
            document.Text,
            TestContext.Current.CancellationToken));
        Assert.Equal(3, parsed.Rows.Count);
    }));

    [Fact]
    public void AMixedDelimiterEmptyRecordSortIsUndoable() => fixture.Run(() =>
        SingleThreadedAsync.Run(async () =>
    {
        const string source = "\nz\ra\n";
        var document = LoadCsv(source);
        var edit = await document.PrepareCsvSortAsync(
            source,
            0,
            descending: false,
            keepFirstRow: false,
            TestContext.Current.CancellationToken);
        Assert.True(document.TryApplyPreparedCsvEdit(edit!));

        document.EditorDocument.UndoStack.Undo();

        Assert.Equal(source, document.Text);
    }));

    // 件数を増やすのは意図的。準備が背景で動き、完了前に制御が返ること（IsCompleted が偽）を確かめるのに、数万行の処理量が要る。
    [Fact]
    public void ALargeSortIsPreparedInTheBackgroundAndAppliesAsOneUndo() => fixture.Run(() =>
        SingleThreadedAsync.Run(async () =>
    {
        var builder = new StringBuilder();
        for (var value = 40_000; value > 0; value--)
        {
            if (builder.Length > 0)
            {
                builder.Append('\n');
            }

            builder.Append(value.ToString("D6", System.Globalization.CultureInfo.InvariantCulture));
            builder.Append(",value");
        }

        var source = builder.ToString();
        var document = LoadCsv(source);
        var preparation = document.PrepareCsvSortAsync(
            source,
            0,
            descending: false,
            keepFirstRow: false,
            TestContext.Current.CancellationToken);

        Assert.False(preparation.IsCompleted);
        var edit = await preparation;
        Assert.NotNull(edit);
        Assert.True(document.TryApplyPreparedCsvEdit(edit!));
        Assert.StartsWith("000001,value\n", document.Text, StringComparison.Ordinal);
        Assert.EndsWith("\n040000,value", document.Text, StringComparison.Ordinal);
        Assert.True(document.CanUndo);

        document.EditorDocument.UndoStack.Undo();
        Assert.Equal(source, document.Text);
        Assert.False(document.CanUndo);
    }));

    private static DocumentViewModel LoadCsv(string source)
    {
        var document = new DocumentViewModel("無題", _ => Task.CompletedTask);
        document.Load(
            @"C:\tmp\data.csv",
            new TextDocumentContent(source, DocumentEncoding.Utf8, DocumentNewLines.Lf));
        return document;
    }
}
