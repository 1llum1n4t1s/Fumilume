using AvaloniaEdit.Document;
using Fumilume.Models;

namespace Fumilume.ViewModels;

public readonly record struct RectangleLine(int Offset, int Length, int Padding);

public sealed partial class DocumentViewModel
{
    private Func<IReadOnlyList<RectangleLine>?>? _rectangleSource;
    private IReadOnlyList<RectangleLine>? _rectangleLines;
    private ITextSourceVersion? _rectangleVersion;

    public IReadOnlyList<RectangleLine>? RectangleLines
    {
        get
        {
            if (_rectangleSource is null)
            {
                return null;
            }

            if (_rectangleLines is null || !ReferenceEquals(EditorDocument.Version, _rectangleVersion))
            {
                _rectangleVersion = EditorDocument.Version;
                _rectangleLines = _rectangleSource() ?? [];
            }

            return _rectangleLines;
        }
    }

    public void SetRectangleSelection(Func<IReadOnlyList<RectangleLine>?>? lines)
    {
        _rectangleSource = lines;
        _rectangleLines = null;
        _rectangleVersion = lines is null ? null : EditorDocument.Version;
    }

    partial void OnSelectionStartChanged(int value)
    {
        ForgetKeptRectangle();
        SetRectangleSelection(null);
    }

    partial void OnSelectionLengthChanged(int value)
    {
        ForgetKeptRectangle();
        SetRectangleSelection(null);
    }

    private bool TransformRectangle(IReadOnlyList<RectangleLine> lines, Func<string, string?> transform)
    {
        var edits = new List<(int Offset, int Length, string Text)>();
        foreach (var line in lines.Where(line => line.Length > 0))
        {
            if (transform(EditorDocument.GetText(line.Offset, line.Length)) is not { } converted)
            {
                return false;
            }

            edits.Add((line.Offset, line.Length, converted));
        }

        if (edits.Count == 0)
        {
            return false;
        }

        ReplaceRectangle(edits);
        return true;
    }

    private void InsertIntoRectangle(IReadOnlyList<RectangleLine> lines, string text, string newLine)
    {
        var parts = text.Contains(newLine, StringComparison.Ordinal)
            ? text.Split(newLine, lines.Count)
            : [.. Enumerable.Repeat(text, lines.Count)];
        var edits = lines
            .Zip(parts, (line, part) => (line.Offset, line.Length,
                Text: line.Length == 0 && part.Length > 0 ? new string(' ', line.Padding) + part : part))
            .ToList();
        ReplaceRectangle(edits);
    }

    private void ReplaceRectangle(List<(int Offset, int Length, string Text)> edits)
    {
        var changed = edits.Any(edit =>
            !string.Equals(EditorDocument.GetText(edit.Offset, edit.Length), edit.Text, StringComparison.Ordinal));
        if (!changed)
        {
            return;
        }

        var last = edits[^1];
        var caret = last.Offset + last.Text.Length + edits.SkipLast(1).Sum(edit => edit.Text.Length - edit.Length);
        var grown = edits
            .Select(edit =>
            {
                var line = EditorDocument.GetLineByOffset(edit.Offset);
                return (
                    Line: line.LineNumber,
                    Count: DocumentNewLines.SplitLines(edit.Text).Length
                        - DocumentNewLines.SplitLines(EditorDocument.GetText(edit.Offset, edit.Length)).Length,
                    ContentMovesDown: edit.Offset == line.Offset && edit.Offset + edit.Length < line.EndOffset);
            })
            .Where(edit => edit.Count != 0)
            .ToList();

        var first = edits[0].Offset;
        using (EditorDocument.RunUpdate())
        {
            EditorDocument.UndoStack.Push(new UndoableStep(() => { }, () => SetSelection(first, 0)));
            SetSelection(first, 0);
            Bookmarks.EditAs(
                () => line => line + grown
                    .Where(edit => edit.Line < line || (edit.Line == line && edit.ContentMovesDown))
                    .Sum(edit => edit.Count),
                () => line =>
                {
                    foreach (var edit in grown)
                    {
                        if (line <= edit.Line)
                        {
                            break;
                        }

                        line = Math.Max(edit.Line, line - edit.Count);
                    }

                    return line;
                },
                () => ReplaceAtOnce(edits));
            SetSelection(caret, 0);
            EditorDocument.UndoStack.Push(new UndoableStep(() => SetSelection(first, 0), () => SetSelection(caret, 0)));
        }
    }

    private sealed class UndoableStep(Action undo, Action redo) : IUndoableOperation
    {
        public void Undo() => undo();

        public void Redo() => redo();
    }

    private void ReplaceAtOnce(List<(int Offset, int Length, string Text)> edits)
    {
        var start = edits[0].Offset;
        var end = edits[^1].Offset + edits[^1].Length;
        var text = new System.Text.StringBuilder();
        var copied = start;
        foreach (var edit in edits)
        {
            text.Append(EditorDocument.GetText(copied, edit.Offset - copied)).Append(edit.Text);
            copied = edit.Offset + edit.Length;
        }

        var changes = new OffsetChangeMap();
        for (var index = edits.Count - 1; index >= 0; index--)
        {
            changes.Add(new OffsetChangeMapEntry(edits[index].Offset, edits[index].Length, edits[index].Text.Length));
        }

        EditorDocument.Replace(start, end - start, text.ToString(), changes);
    }
}
