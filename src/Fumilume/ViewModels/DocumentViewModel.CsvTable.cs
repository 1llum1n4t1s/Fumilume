using Fumilume.Services;

namespace Fumilume.ViewModels;

internal sealed record CsvPreparedEdit(
    string ExpectedSource,
    string EditedSource,
    IReadOnlyList<CsvSourceEdit> SourceEdits,
    string ExpectedNewLine);

public sealed partial class DocumentViewModel
{
    private const int CsvBackgroundWorkThreshold = 128 * 1024;

    internal Task<CsvPreparedEdit?> PrepareCsvStructureEditAsync(
        string expectedSource,
        CsvTableOperation operation,
        int index,
        int count,
        CancellationToken cancellationToken)
        => PrepareCsvEditAsync(
            expectedSource,
            expectedSource.Length,
            (string expectedNewLine, out string editedSource, out IReadOnlyList<CsvSourceEdit> sourceEdits)
                => CsvTableEditingService.TryEdit(
                    expectedSource,
                    operation,
                    index,
                    count,
                    expectedNewLine,
                    out editedSource,
                    out sourceEdits,
                    cancellationToken),
            cancellationToken);

    internal Task<CsvPreparedEdit?> PrepareCsvClearAsync(
        string expectedSource,
        CsvCellRange range,
        CancellationToken cancellationToken)
        => PrepareCsvEditAsync(
            expectedSource,
            expectedSource.Length,
            (string _, out string editedSource, out IReadOnlyList<CsvSourceEdit> sourceEdits)
                => CsvTableEditingService.TryClear(
                    expectedSource,
                    range,
                    out editedSource,
                    out sourceEdits,
                    cancellationToken),
            cancellationToken);

    internal Task<CsvPreparedEdit?> PrepareCsvFillAsync(
        string expectedSource,
        CsvCellRange range,
        bool down,
        CancellationToken cancellationToken)
        => PrepareCsvEditAsync(
            expectedSource,
            expectedSource.Length,
            (string _, out string editedSource, out IReadOnlyList<CsvSourceEdit> sourceEdits)
                => CsvTableEditingService.TryFill(
                    expectedSource,
                    range,
                    down,
                    out editedSource,
                    out sourceEdits,
                    cancellationToken),
            cancellationToken);

    internal Task<CsvPreparedEdit?> PrepareCsvPasteAsync(
        string expectedSource,
        int row,
        int column,
        string clipboardText,
        CancellationToken cancellationToken)
        => PrepareCsvEditAsync(
            expectedSource,
            Math.Max(expectedSource.Length, clipboardText.Length),
            (string expectedNewLine, out string editedSource, out IReadOnlyList<CsvSourceEdit> sourceEdits)
                => CsvTableEditingService.TryPaste(
                    expectedSource,
                    row,
                    column,
                    clipboardText,
                    expectedNewLine,
                    out editedSource,
                    out sourceEdits,
                    cancellationToken),
            cancellationToken);

    internal Task<CsvPreparedEdit?> PrepareCsvSortAsync(
        string expectedSource,
        int column,
        bool descending,
        bool keepFirstRow,
        CancellationToken cancellationToken)
        => PrepareCsvEditAsync(
            expectedSource,
            expectedSource.Length,
            (string _, out string editedSource, out IReadOnlyList<CsvSourceEdit> sourceEdits)
                => CsvTableEditingService.TrySort(
                    expectedSource,
                    column,
                    descending,
                    keepFirstRow,
                    out editedSource,
                    out sourceEdits,
                    cancellationToken),
            cancellationToken);

    private delegate bool CsvEditAttempt(
        string expectedNewLine,
        out string editedSource,
        out IReadOnlyList<CsvSourceEdit> sourceEdits);

    /// <summary>
    /// 本文が今の文書と一致するときだけ、改行コードを控えて <paramref name="attempt"/> を（大きければ別スレッドで）実行し、
    /// 成功したら適用前の編集として返す。
    /// </summary>
    private Task<CsvPreparedEdit?> PrepareCsvEditAsync(
        string expectedSource,
        int inputLength,
        CsvEditAttempt attempt,
        CancellationToken cancellationToken)
    {
        if (!IsCurrentCsvSource(expectedSource))
        {
            return Task.FromResult<CsvPreparedEdit?>(null);
        }

        var expectedNewLine = NewLine;
        return RunCsvWorkAsync(
            inputLength,
            () => CreatePreparedCsvEdit(
                expectedSource,
                expectedNewLine,
                attempt(expectedNewLine, out var editedSource, out var sourceEdits),
                editedSource,
                sourceEdits),
            cancellationToken);
    }

    internal Task<string?> GetCsvCellRangeTextAsync(
        string expectedSource,
        CsvCellRange range,
        CancellationToken cancellationToken)
    {
        if (!IsCurrentCsvSource(expectedSource))
        {
            return Task.FromResult<string?>(null);
        }

        return RunCsvWorkAsync(
            expectedSource.Length,
            () => CsvTableEditingService.GetRangeText(
                expectedSource,
                range,
                cancellationToken),
            cancellationToken);
    }

    internal bool TryApplyPreparedCsvEdit(CsvPreparedEdit edit)
    {
        ArgumentNullException.ThrowIfNull(edit);
        if (!IsCurrentCsvSource(edit.ExpectedSource)
            || !string.Equals(NewLine, edit.ExpectedNewLine, StringComparison.Ordinal))
        {
            return false;
        }

        return ApplyCsvSourceEdits(edit.ExpectedSource, edit.EditedSource, edit.SourceEdits);
    }

    private bool IsCurrentCsvSource(string expectedSource)
        => IsCsv && string.Equals(Text, expectedSource, StringComparison.Ordinal);

    private static CsvPreparedEdit? CreatePreparedCsvEdit(
        string expectedSource,
        string expectedNewLine,
        bool success,
        string editedSource,
        IReadOnlyList<CsvSourceEdit> sourceEdits)
        => success
            ? new CsvPreparedEdit(expectedSource, editedSource, sourceEdits, expectedNewLine)
            : null;

    private static Task<T> RunCsvWorkAsync<T>(
        int inputLength,
        Func<T> work,
        CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return Task.FromCanceled<T>(cancellationToken);
        }

        if (inputLength >= CsvBackgroundWorkThreshold)
        {
            return Task.Run(work, cancellationToken);
        }

        try
        {
            return Task.FromResult(work());
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return Task.FromCanceled<T>(cancellationToken);
        }
        catch (Exception exception)
        {
            return Task.FromException<T>(exception);
        }
    }

    private bool ApplyCsvSourceEdits(
        string expectedSource,
        string editedSource,
        IReadOnlyList<CsvSourceEdit> sourceEdits)
    {
        if (string.Equals(expectedSource, editedSource, StringComparison.Ordinal))
        {
            return true;
        }

        if (sourceEdits.Count == 0)
        {
            return false;
        }

        using (EditorDocument.RunUpdate())
        {
            // 元テキストのoffsetを保つため後方から適用する。同じoffsetの挿入は、
            // サービスで組み立てた順序が最終結果でも維持されるよう逆順に適用する。
            foreach (var item in sourceEdits
                         .Select((edit, index) => (Edit: edit, Index: index))
                         .OrderByDescending(item => item.Edit.Offset)
                         .ThenByDescending(item => item.Index))
            {
                EditorDocument.Replace(item.Edit.Offset, item.Edit.Length, item.Edit.Replacement);
            }
        }

        return string.Equals(Text, editedSource, StringComparison.Ordinal);
    }
}
