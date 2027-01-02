using System.Text.RegularExpressions;
using AvaloniaEdit.Document;
using CommunityToolkit.Mvvm.ComponentModel;
using Fumilume.Models;
using Fumilume.Services;

namespace Fumilume.ViewModels;

public sealed partial class DocumentViewModel
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    private int _selectionStart;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    private int _selectionLength;

    public bool HasSelection => SelectionLength > 0;

    public string SelectedText
    {
        get
        {
            var (offset, length) = ClampRange(SelectionStart, SelectionLength);
            return length == 0 ? string.Empty : EditorDocument.GetText(offset, length);
        }
    }

    public bool TransformSelection(Func<string, string> transform)
    {
        if (RectangleLines is { } rectangle)
        {
            return TransformRectangle(rectangle, transform);
        }

        var (offset, length) = ClampRange(SelectionStart, SelectionLength);
        if (length == 0)
        {
            return false;
        }

        ReplaceAndSelect(offset, length, transform(EditorDocument.GetText(offset, length)));
        return true;
    }

    public bool TryTransformSelection(Func<string, string?> transform)
    {
        if (RectangleLines is { } rectangle)
        {
            return TransformRectangle(rectangle, transform);
        }

        var (offset, length) = ClampRange(SelectionStart, SelectionLength);
        if (length == 0)
        {
            return false;
        }

        var converted = transform(EditorDocument.GetText(offset, length));
        if (converted is null)
        {
            return false;
        }

        ReplaceAndSelect(offset, length, converted);
        return true;
    }

    public void TransformSelectedLines(Func<string, string> transform)
    {
        var (offset, length) = GetLineRange();
        ReplaceAndSelect(offset, length, transform(EditorDocument.GetText(offset, length)));
    }

    public void ReorderSelectedLines(Func<string, string> reorder, Func<string[], int[]>? arrange = null)
    {
        var (offset, length) = GetLineRange();
        var text = EditorDocument.GetText(offset, length);
        var emptyLastLine = text.EndsWith("\r\n", StringComparison.Ordinal) ? "\r\n"
            : text.EndsWith('\n') ? "\n"
            : text.EndsWith('\r') ? "\r"
            : string.Empty;
        var result = reorder(text + emptyLastLine);
        var added = result.EndsWith("\r\n", StringComparison.Ordinal) ? 2 : 1;
        var replacement = emptyLastLine.Length == 0 ? result : result[..^added];
        if (arrange is null || string.Equals(text, replacement, StringComparison.Ordinal))
        {
            ReplaceAndSelect(offset, length, replacement);
            return;
        }

        var first = EditorDocument.GetLineByOffset(offset).LineNumber;
        var targets = arrange(DocumentNewLines.SplitLines(text));
        var sources = new int[targets.Max() + 1];
        for (var index = targets.Length - 1; index >= 0; index--)
        {
            sources[targets[index]] = index;
        }

        var before = targets.Length;
        var after = sources.Length;
        Bookmarks.EditAs(
            () => line => line < first ? line
                : line >= first + before ? line + after - before
                : first + targets[line - first],
            () => line => line < first ? line
                : line >= first + after ? line + before - after
                : first + sources[line - first],
            () => ReplaceAndSelect(offset, length, replacement));
    }

    public bool ReplaceWholeDocument(string replacement)
    {
        if (string.Equals(EditorDocument.Text, replacement, StringComparison.Ordinal))
        {
            return false;
        }

        var previous = EditorDocument.CreateSnapshot();
        Bookmarks.EditAs(
            () => MapByContent(previous.Text, replacement),
            () => MapByContent(replacement, previous.Text),
            () => ReplaceWholeText(replacement));

        return true;
    }

    public void DuplicateLines()
    {
        var (offset, length) = GetLineRange();
        var text = EditorDocument.GetText(offset, length);
        var newLine = GetDocumentNewLine();
        var last = EditorDocument.GetLineByOffset(offset + length).LineNumber;
        var count = last - EditorDocument.GetLineByOffset(offset).LineNumber + 1;
        Bookmarks.EditAs(
            () => line => line <= last ? line : line + count,
            () => line => line <= last ? line : line <= last + count ? null : line - count,
            () => EditorDocument.Insert(offset + length, newLine + text));
        SetSelection(offset, length);
    }

    public void DeleteLines()
    {
        var (offset, length) = GetLineRange();
        var lastLine = EditorDocument.GetLineByOffset(offset + length);
        var end = Math.Min(lastLine.Offset + lastLine.TotalLength, EditorDocument.TextLength);

        var first = EditorDocument.GetLineByOffset(offset).LineNumber;
        var last = lastLine.LineNumber;
        var count = last - first + 1;

        if (lastLine.DelimiterLength == 0 &&
            EditorDocument.GetLineByOffset(offset).PreviousLine is { } previous)
        {
            offset = previous.Offset + previous.Length;
        }

        if (end == offset)
        {
            return;
        }

        Bookmarks.EditAs(
            () => line => line < first ? line : line > last ? line - count : null,
            () => line => line < first ? line : line + count,
            () => EditorDocument.Remove(offset, end - offset));
        SetSelection(Math.Min(offset, EditorDocument.TextLength), 0);
    }

    public void SelectCurrentLine()
    {
        var (offset, length) = GetLineRange();
        SetSelection(offset, length);
    }

    public void IndentLines(string indent)
        => TransformSelectedLines(text => DocumentNewLines.TransformLines(text, line => indent + line));

    public void UnindentLines(string indent, int tabWidth = 4)
        => TransformSelectedLines(text => DocumentNewLines.TransformLines(text, line => Unindent(line, indent, tabWidth)));

    public void DeleteToLineStart()
    {
        var caret = ClampOffset(CaretIndex);
        var line = EditorDocument.GetLineByOffset(caret);
        var start = line.Offset;
        if (caret > start)
        {
            EditorDocument.Remove(start, caret - start);
            SetSelection(start, 0);
        }
    }

    public void DeleteToLineEnd()
    {
        var caret = ClampOffset(CaretIndex);
        var line = EditorDocument.GetLineByOffset(caret);
        var end = line.Offset + line.Length;
        if (end > caret)
        {
            EditorDocument.Remove(caret, end - caret);
            SetSelection(caret, 0);
        }
    }

    public void InsertText(string text)
    {
        var newLine = GetDocumentNewLine();
        var normalized = newLine == "\n"
            ? text
            : text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace("\n", newLine, StringComparison.Ordinal);

        if (RectangleLines is { } rectangle)
        {
            InsertIntoRectangle(rectangle, normalized, newLine);
            return;
        }

        var (offset, length) = ClampRange(SelectionStart, SelectionLength);
        if (length == 0)
        {
            offset = ClampOffset(CaretIndex);
        }

        if (length == 0 && normalized.Length == 0)
        {
            return;
        }

        EditorDocument.Replace(offset, length, normalized);
        SetSelection(offset + normalized.Length, 0);
    }

    private readonly DocumentBookmarks _bookmarks;

    public DocumentBookmarks Bookmarks => _bookmarks;

    public bool HasBookmarks => _bookmarks.Lines.Count > 0;

    public bool ToggleBookmark() => Bookmarks.Toggle(CurrentLine);

    public bool GoToNextBookmark() => GoToLineIfAny(Bookmarks.Next(CurrentLine));

    public bool GoToPreviousBookmark() => GoToLineIfAny(Bookmarks.Previous(CurrentLine));

    public void GoToLine(int lineNumber) => GoToLineIfAny(lineNumber);

    private bool GoToLineIfAny(int? lineNumber)
    {
        if (lineNumber is not { } line)
        {
            return false;
        }

        CaretIndex = GetLineStartOffset(line);
        SelectionStart = CaretIndex;
        SelectionLength = 0;
        RequestReveal();
        return true;
    }

    internal (int Offset, int Length)? FindMatch(MacroStep step, int caret, int selectionLength)
    {
        if (string.IsNullOrEmpty(step.Text))
        {
            return null;
        }

        var text = EditorDocument.Text;
        var from = step.Kind == MacroStepKind.FindNext ? caret : Math.Max(caret - selectionLength, 0);
        var options = step.MatchCase ? RegexOptions.Multiline : RegexOptions.Multiline | RegexOptions.IgnoreCase;
        try
        {
            var regex = new Regex(step.UseRegex ? step.Text : Regex.Escape(step.Text), options, TimeSpan.FromSeconds(2));
            (int, int)? first = null, previous = null, next = null, last = null;
            foreach (var match in regex.EnumerateMatches(text))
            {
                if (step.WholeWords && !(IsWordBorder(match.Index) && IsWordBorder(match.Index + match.Length)))
                {
                    continue;
                }

                var found = (match.Index, match.Length);
                first ??= found;
                last = found;
                if (match.Index < from)
                {
                    previous = found;
                }
                else if (next is null)
                {
                    next = found;
                    if (step.Kind != MacroStepKind.FindPrevious || previous is not null)
                    {
                        break;
                    }
                }
            }

            return step.Kind == MacroStepKind.FindPrevious ? previous ?? last : next ?? first;
        }
        catch (Exception exception) when (exception is ArgumentException or RegexMatchTimeoutException)
        {
            return null;
        }
    }

    private bool IsWordBorder(int offset)
        => TextUtilities.GetNextCaretPosition(
            EditorDocument, offset - 1, LogicalDirection.Forward, CaretPositioningMode.WordBorder) == offset;

    private const string OpenBrackets = "([{<「『（【〔｛［〈《";
    private const string CloseBrackets = ")]}>」』）】〕｝］〉》";

    public int? FindMatchingBracket()
    {
        var caret = ClampOffset(CaretIndex);
        var text = EditorDocument.Text;

        foreach (var position in new[] { caret, caret - 1 })
        {
            if (position < 0 || position >= text.Length)
            {
                continue;
            }

            var open = OpenBrackets.IndexOf(text[position]);
            if (open >= 0)
            {
                return Scan(text, position, text[position], CloseBrackets[open], step: 1);
            }

            var close = CloseBrackets.IndexOf(text[position]);
            if (close >= 0)
            {
                return Scan(text, position, text[position], OpenBrackets[close], step: -1);
            }
        }

        return null;
    }

    private static int? Scan(string text, int start, char from, char to, int step)
    {
        var depth = 0;
        for (var index = start; index >= 0 && index < text.Length; index += step)
        {
            if (text[index] == from)
            {
                depth++;
            }
            else if (text[index] == to && --depth == 0)
            {
                return index;
            }
        }

        return null;
    }

    public bool GoToMatchingBracket()
    {
        if (FindMatchingBracket() is not { } position)
        {
            return false;
        }

        CaretIndex = position;
        SelectionStart = position;
        SelectionLength = 0;
        RequestReveal();
        return true;
    }

    private (int Offset, int Length) GetLineRange()
    {
        var start = ClampOffset(SelectionStart);
        var end = ClampOffset(SelectionLength > 0 ? SelectionStart + SelectionLength : CaretIndex);
        if (SelectionLength == 0)
        {
            start = end = ClampOffset(CaretIndex);
        }

        var firstLine = EditorDocument.GetLineByOffset(Math.Min(start, end));
        var lastOffset = Math.Max(start, end);
        if (lastOffset > firstLine.Offset && lastOffset == EditorDocument.GetLineByOffset(lastOffset).Offset)
        {
            lastOffset--;
        }

        var lastLine = EditorDocument.GetLineByOffset(lastOffset);
        return (firstLine.Offset, lastLine.Offset + lastLine.Length - firstLine.Offset);
    }

    private void ReplaceAndSelect(int offset, int length, string replacement)
    {
        var current = EditorDocument.GetText(offset, length);
        if (string.Equals(current, replacement, StringComparison.Ordinal))
        {
            return;
        }

        EditorDocument.Replace(offset, length, replacement);
        SetSelection(offset, replacement.Length);
    }

    private void SetSelection(int offset, int length)
    {
        SetRectangleSelection(null);
        SelectionStart = ClampOffset(offset);
        SelectionLength = Math.Clamp(length, 0, EditorDocument.TextLength - SelectionStart);
        CaretIndex = SelectionStart + SelectionLength;
        ForgetKeptRectangle();
        SelectionPlaced?.Invoke();
        RequestReveal();
    }

    private int ClampOffset(int offset) => Math.Clamp(offset, 0, EditorDocument.TextLength);

    private (int Offset, int Length) ClampRange(int offset, int length)
    {
        var start = ClampOffset(offset);
        return (start, Math.Clamp(length, 0, EditorDocument.TextLength - start));
    }

    private string GetDocumentNewLine()
    {
        var first = EditorDocument.GetLineByNumber(1);
        return first.DelimiterLength switch
        {
            0 => NewLine,
            _ => EditorDocument.GetText(first.Offset + first.Length, first.DelimiterLength),
        };
    }

    private static string Unindent(string line, string indent, int tabWidth)
    {
        if (line.StartsWith(indent, StringComparison.Ordinal))
        {
            return line[indent.Length..];
        }

        if (indent == "\t" && line.StartsWith(' '))
        {
            var spaces = 0;
            while (spaces < line.Length && spaces < Math.Max(1, tabWidth) && line[spaces] == ' ')
            {
                spaces++;
            }

            return line[spaces..];
        }

        return line.StartsWith(' ') || line.StartsWith('\t') ? line[1..] : line;
    }
}
