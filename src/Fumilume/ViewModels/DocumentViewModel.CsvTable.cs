using AvaloniaEdit.Document;
using Fumilume.Models;
using Fumilume.Services;

namespace Fumilume.ViewModels;

internal sealed record CsvPreparedEdit(
    string ExpectedSource,
    string EditedSource,
    IReadOnlyList<CsvSourceEdit> SourceEdits,
    string ExpectedNewLine,
    CsvMarkHint? MarkHint);

internal sealed record CsvMarkHint(bool DeletesRecords, CsvLineOrder? Order);

internal sealed record CsvLineOrder(int[] Forward, int[] Backward);

public sealed partial class DocumentViewModel
{
    private const int CsvBackgroundWorkThreshold = 128 * 1024;

    internal Task<CsvPreparedEdit?> PrepareCsvStructureEditAsync(
        string expectedSource,
        CsvTableOperation operation,
        int index,
        int count,
        CancellationToken cancellationToken,
        bool inline = false)
        => PrepareCsvEditAsync(
            expectedSource,
            inline ? 0 : expectedSource.Length,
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
            cancellationToken,
            operation == CsvTableOperation.DeleteRows ? (_, _) => new CsvMarkHint(true, null) : null);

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
    {
        int[] rowOrder = [];
        return PrepareCsvEditAsync(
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
                    out rowOrder,
                    cancellationToken),
            cancellationToken,
            (editedSource, sourceEdits) => sourceEdits.Count == 1
                ? new CsvMarkHint(false, CreateLineOrder(
                    expectedSource, editedSource, sourceEdits[0], rowOrder, cancellationToken))
                : null);
    }

    private delegate bool CsvEditAttempt(
        string expectedNewLine,
        out string editedSource,
        out IReadOnlyList<CsvSourceEdit> sourceEdits);

    private Task<CsvPreparedEdit?> PrepareCsvEditAsync(
        string expectedSource,
        int inputLength,
        CsvEditAttempt attempt,
        CancellationToken cancellationToken,
        Func<string, IReadOnlyList<CsvSourceEdit>, CsvMarkHint?>? markHint = null)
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
                sourceEdits,
                markHint?.Invoke(editedSource, sourceEdits)),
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

        return ApplyCsvSourceEdits(edit.ExpectedSource, edit.EditedSource, edit.SourceEdits, edit.MarkHint);
    }

    private bool IsCurrentCsvSource(string expectedSource)
        => IsCsv && string.Equals(Text, expectedSource, StringComparison.Ordinal);

    private static CsvPreparedEdit? CreatePreparedCsvEdit(
        string expectedSource,
        string expectedNewLine,
        bool success,
        string editedSource,
        IReadOnlyList<CsvSourceEdit> sourceEdits,
        CsvMarkHint? markHint)
        => success
            ? new CsvPreparedEdit(expectedSource, editedSource, sourceEdits, expectedNewLine, markHint)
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
        IReadOnlyList<CsvSourceEdit> sourceEdits,
        CsvMarkHint? markHint)
    {
        if (string.Equals(expectedSource, editedSource, StringComparison.Ordinal))
        {
            return true;
        }

        if (sourceEdits.Count == 0)
        {
            return false;
        }

        var ordered = sourceEdits.OrderBy(edit => edit.Offset).ToArray();
        ReplaceCarryingPlaces(true, () =>
        {
            if (markHint?.Order is { } order)
            {
                ReplaceSortedLines(ordered, order);
            }
            else
            {
                ReplaceEditedLines(ordered, markHint?.DeletesRecords ?? false);
            }
        });

        return string.Equals(Text, editedSource, StringComparison.Ordinal);
    }

    private static bool HasLineBreak(ReadOnlySpan<char> text) => text.IndexOfAny('\r', '\n') >= 0;

    private void ReplaceFromTheEnd(CsvSourceEdit[] ordered)
    {
        for (var index = ordered.Length - 1; index >= 0; index--)
        {
            EditorDocument.Replace(ordered[index].Offset, ordered[index].Length, ordered[index].Replacement);
        }
    }

    private sealed record CsvEditedSpan(
        int Start, int End, int FirstEdit, int EditCount, int FirstLine, int LastLine);

    private sealed record CsvLineHunk(
        int OldFirst, int OldCount, int NewFirst, int NewCount, int[] Forward, int[] Backward);

    private void ReplaceSortedLines(CsvSourceEdit[] ordered, CsvLineOrder order)
    {
        var first = EditorDocument.GetLineByOffset(ordered[0].Offset).LineNumber;
        var last = EditorDocument.GetLineByOffset(ordered[^1].Offset + ordered[^1].Length).LineNumber;
        if (order.Forward.Length != last - first + 1)
        {
            ReplaceFromTheEnd(ordered);
            return;
        }

        Bookmarks.EditRangeAs(
            first,
            last,
            ReorderedRule(first, order.Forward),
            ReorderedRule(first, order.Backward),
            () => ReplaceFromTheEnd(ordered));
    }

    private static Func<Func<int, int?>> ReorderedRule(int first, int[] moves)
        => () => line => line >= first && line - first < moves.Length ? first + moves[line - first] : line;

    private void ReplaceEditedLines(CsvSourceEdit[] ordered, bool deletesRecords)
    {
        var appended = AppendsRows(ordered[^1]) ? 1 : 0;
        var spans = CollectLineChangingSpans(ordered.AsSpan(0, ordered.Length - appended), deletesRecords);
        if (spans.Count == 0 && appended == 0)
        {
            ReplaceFromTheEnd(ordered);
            return;
        }

        var hunks = new List<CsvLineHunk>(spans.Count + appended);
        Bookmarks.EditRangeAs(
            EditorDocument.GetLineByOffset(ordered[0].Offset).LineNumber,
            EditorDocument.GetLineByOffset(ordered[^1].Offset + ordered[^1].Length).LineNumber,
            HunkRule(hunks, backward: false),
            HunkRule(hunks, backward: true),
            () => ReplaceAndCompare(ordered, spans, deletesRecords, appended > 0, hunks));
    }

    private bool AppendsRows(CsvSourceEdit edit)
        => EditorDocument.TextLength > 0
            && edit.Length == 0
            && edit.Offset == EditorDocument.TextLength
            && edit.Replacement.Length > 0
            && (edit.Replacement[0] is '\r' or '\n'
                || EditorDocument.GetLineByOffset(edit.Offset).Offset == edit.Offset);

    private List<CsvEditedSpan> CollectLineChangingSpans(ReadOnlySpan<CsvSourceEdit> ordered, bool deletesRecords)
    {
        var spans = new List<CsvEditedSpan>();
        CsvEditedSpan? current = null;
        var breaksLines = false;
        for (var index = 0; index < ordered.Length; index++)
        {
            var edit = ordered[index];
            var end = edit.Offset + edit.Length;
            var firstLine = EditorDocument.GetLineByOffset(edit.Offset).LineNumber;
            var lastLine = EditorDocument.GetLineByOffset(end).LineNumber;
            if (current is not null && firstLine <= current.LastLine)
            {
                current = current with { End = end, EditCount = current.EditCount + 1, LastLine = lastLine };
            }
            else
            {
                if (current is not null && (breaksLines || deletesRecords))
                {
                    spans.Add(current);
                }

                current = new CsvEditedSpan(edit.Offset, end, index, 1, firstLine, lastLine);
                breaksLines = false;
            }

            breaksLines |= lastLine > firstLine || HasLineBreak(edit.Replacement);
        }

        if (current is not null && (breaksLines || deletesRecords))
        {
            spans.Add(current);
        }

        return spans;
    }

    private void ReplaceAndCompare(
        CsvSourceEdit[] ordered,
        List<CsvEditedSpan> spans,
        bool deletesRecords,
        bool appendsRows,
        List<CsvLineHunk> hunks)
    {
        var lineCount = EditorDocument.LineCount;
        var appendsAfterLastLine = appendsRows && ordered[^1].Replacement[0] is '\r' or '\n';
        var keepsEnd = new bool[spans.Count];
        var oldTexts = new string[spans.Count];
        var newTexts = new string[spans.Count];
        var newStarts = new int[spans.Count];
        var startsLine = new bool[spans.Count];
        var endsLine = new bool[spans.Count];
        var delta = 0;
        var applied = 0;
        for (var index = 0; index < spans.Count; index++)
        {
            var span = spans[index];
            for (; applied < span.FirstEdit; applied++)
            {
                delta += ordered[applied].Replacement.Length - ordered[applied].Length;
            }

            oldTexts[index] = EditorDocument.GetText(span.Start, span.End - span.Start);
            startsLine[index] = EditorDocument.GetLineByOffset(span.Start).Offset == span.Start;
            endsLine[index] = EditorDocument.GetLineByOffset(span.End).EndOffset == span.End;
            newStarts[index] = span.Start + delta;
            keepsEnd[index] = span.LastLine > span.FirstLine
                && EditorDocument.GetLineByOffset(span.End).Offset == span.End;
            var replaced = new System.Text.StringBuilder();
            var copied = 0;
            for (; applied < span.FirstEdit + span.EditCount; applied++)
            {
                var edit = ordered[applied];
                replaced.Append(oldTexts[index], copied, edit.Offset - span.Start - copied).Append(edit.Replacement);
                copied = edit.Offset + edit.Length - span.Start;
                delta += edit.Replacement.Length - edit.Length;
            }

            newTexts[index] = replaced.Append(oldTexts[index], copied, oldTexts[index].Length - copied).ToString();
        }

        ReplaceFromTheEnd(ordered);

        var lcsBudget = LcsCellsPerComparison;
        var shift = 0;
        for (var index = 0; index < spans.Count; index++)
        {
            var span = spans[index];
            var oldCount = span.LastLine - span.FirstLine + 1;
            if (deletesRecords)
            {
                var remaining = oldCount + EditorDocument.LineCount - lineCount;
                hunks.Add(MapDeletedLines(span.FirstLine, oldCount, remaining, keepsEnd[index]));
                continue;
            }

            var newFirst = EditorDocument.GetLineByOffset(newStarts[index]).LineNumber;
            var newLast = EditorDocument.GetLineByOffset(newStarts[index] + newTexts[index].Length).LineNumber;
            var oldLines = DocumentNewLines.SplitLines(oldTexts[index]);
            var newLines = DocumentNewLines.SplitLines(newTexts[index]);
            var newCount = newLast - newFirst + 1;
            Array.Resize(ref oldLines, oldCount);
            Array.Resize(ref newLines, newCount);
            var oldBreaks = EndsWithLineBreak(oldTexts[index]);
            var newBreaks = EndsWithLineBreak(newTexts[index]);
            var wholeLines = startsLine[index]
                && (oldTexts[index].Length > 0 || newTexts[index].Length > 0)
                && (oldTexts[index].Length == 0 || oldBreaks)
                && (newTexts[index].Length == 0 || newBreaks);
            var (forward, backward) = MapEditedLines(
                oldLines, newLines, wholeLines, oldBreaks || !endsLine[index], ref lcsBudget);
            hunks.Add(new CsvLineHunk(span.FirstLine, oldCount, newFirst, newCount, forward, backward));
            shift = newFirst + newCount - span.FirstLine - oldCount;
        }

        if (appendsRows)
        {
            var oldFirst = appendsAfterLastLine ? lineCount + 1 : lineCount;
            var newFirst = oldFirst + shift;
            hunks.Add(NoCounterparts(
                oldFirst, lineCount - oldFirst + 1, newFirst, EditorDocument.LineCount - newFirst + 1));
        }
    }

    private static bool EndsWithLineBreak(string text) => text.Length > 0 && text[^1] is '\r' or '\n';

    private static CsvLineHunk NoCounterparts(int oldFirst, int oldCount, int newFirst, int newCount)
    {
        var forward = new int[oldCount];
        var backward = new int[newCount];
        Array.Fill(forward, -1);
        Array.Fill(backward, -1);
        return new CsvLineHunk(oldFirst, oldCount, newFirst, newCount, forward, backward);
    }

    private static CsvLineHunk MapDeletedLines(int first, int oldCount, int newCount, bool keepsEnd)
    {
        var hunk = NoCounterparts(first, oldCount, first, newCount);
        if (keepsEnd && newCount > 0)
        {
            hunk.Forward[^1] = newCount - 1;
            hunk.Backward[^1] = oldCount - 1;
        }

        return hunk;
    }

    private static (int[] Forward, int[] Backward) MapEditedLines(
        string[] source, string[] target, bool wholeLines, bool keepsTail, ref long lcsBudget)
    {
        var forward = new int[source.Length];
        var backward = new int[target.Length];
        Array.Fill(forward, -1);
        Array.Fill(backward, -1);
        var head = 0;
        if (!wholeLines)
        {
            forward[0] = 0;
            backward[0] = 0;
            head = 1;
        }

        var sourceEnd = source.Length;
        if (wholeLines || (keepsTail && source.Length > 1))
        {
            forward[^1] = target.Length - 1;
            sourceEnd--;
        }

        var targetEnd = target.Length;
        if (wholeLines || (keepsTail && target.Length > 1))
        {
            backward[^1] = source.Length - 1;
            targetEnd--;
        }

        if (sourceEnd > head && targetEnd > head)
        {
            var content = MapByLineDifference(source[head..sourceEnd], target[head..targetEnd], ref lcsBudget);
            for (var index = 0; index < content.Length; index++)
            {
                if (content[index] > 0)
                {
                    forward[head + index] = head + content[index] - 1;
                    backward[head + content[index] - 1] = head + index;
                }
            }
        }

        return (forward, backward);
    }

    private static Func<Func<int, int?>> HunkRule(List<CsvLineHunk> hunks, bool backward)
        => () => line => MapThroughHunks(hunks, backward, line);

    private static int? MapThroughHunks(List<CsvLineHunk> hunks, bool backward, int line)
    {
        var low = 0;
        var high = hunks.Count;
        while (low < high)
        {
            var middle = (low + high) / 2;
            if ((backward ? hunks[middle].NewFirst : hunks[middle].OldFirst) <= line)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        if (low == 0)
        {
            return line;
        }

        var hunk = hunks[low - 1];
        var (from, count, to, toCount, moves) = backward
            ? (hunk.NewFirst, hunk.NewCount, hunk.OldFirst, hunk.OldCount, hunk.Backward)
            : (hunk.OldFirst, hunk.OldCount, hunk.NewFirst, hunk.NewCount, hunk.Forward);
        return line >= from + count ? line + to + toCount - from - count
            : moves[line - from] < 0 ? null
            : to + moves[line - from];
    }

    private static CsvLineOrder? CreateLineOrder(
        string source,
        string target,
        CsvSourceEdit edit,
        int[] rowOrder,
        CancellationToken cancellationToken)
    {
        var sourceRows = CsvDocumentParser.ParseSource(source, cancellationToken)?.Rows;
        var targetRows = CsvDocumentParser.ParseSource(target, cancellationToken)?.Rows;
        if (sourceRows is null || targetRows is null
            || sourceRows.Count != rowOrder.Length || targetRows.Count != rowOrder.Length)
        {
            return null;
        }

        var sourceStarts = LineStarts(source);
        var targetStarts = LineStarts(target);
        var first = LineAt(sourceStarts, edit.Offset);
        var forward = new int[LineAt(sourceStarts, edit.Offset + edit.Length) - first + 1];
        var backward = new int[forward.Length];
        for (var index = 0; index < rowOrder.Length; index++)
        {
            var from = sourceRows[rowOrder[index]];
            if (from.Offset < edit.Offset || from.Offset > edit.Offset + edit.Length)
            {
                continue;
            }

            var fromLine = LineAt(sourceStarts, from.Offset);
            var count = LineAt(sourceStarts, from.Offset + from.ContentLength) - fromLine + 1;
            var toLine = LineAt(targetStarts, targetRows[index].Offset);
            for (var inner = 0; inner < count; inner++)
            {
                var old = fromLine - first + inner;
                var moved = toLine - first + inner;
                if (old >= forward.Length || moved < 0 || moved >= backward.Length)
                {
                    return null;
                }

                forward[old] = moved;
                backward[moved] = old;
            }
        }

        return new CsvLineOrder(forward, backward);
    }

    private static int[] LineStarts(string text)
    {
        var starts = new List<int> { 0 };
        for (var index = 0; index < text.Length; index++)
        {
            if (text[index] == '\n' || (text[index] == '\r' && (index + 1 == text.Length || text[index + 1] != '\n')))
            {
                starts.Add(index + 1);
            }
        }

        return [.. starts];
    }

    private static int LineAt(int[] starts, int offset)
    {
        var index = Array.BinarySearch(starts, offset);
        return index >= 0 ? index + 1 : ~index;
    }
}
