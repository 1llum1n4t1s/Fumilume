using AvaloniaEdit.Document;
using AvaloniaEdit.Editing;

namespace Fumilume.ViewModels;

internal sealed record EditorPlace(int Line, int Column, double Rows, double Horizontal, bool CaretWasVisible);

internal readonly record struct RectangleCorner(int Offset, int VisualColumn, bool IsAtEndOfLine);

internal sealed record RectanglePlace(RectangleCorner Start, RectangleCorner End, Selection? Shape);

public sealed partial class DocumentViewModel
{
    internal event EventHandler? LoadStarting;

    internal event Action? Leaving;

    internal event Action? SelectionPlaced;

    internal event Action? RevealRequested;

    internal EditorPlace? Place { get; set; }

    internal RectanglePlace? Rectangle { get; set; }

    internal bool IsCarrying { get; private set; }

    internal bool IsRevealPending { get; set; }

    private bool _keepsLineNumbers;

    private int? _topBeforeChange;

    public void RequestReveal()
    {
        IsRevealPending = true;
        RevealRequested?.Invoke();
    }

    private void ForgetKeptRectangle()
    {
        if (!IsCarrying)
        {
            Rectangle = null;
        }
    }

    private void ReplaceWholeText(string text)
        => ReplaceCarryingPlaces(false, () => EditorDocument.Replace(0, EditorDocument.TextLength, text));

    private void ReplaceCarryingPlaces(bool keepsLineNumbers, Action replace)
    {
        void Leave() => LeaveWithPlace(keepsLineNumbers);
        using (EditorDocument.RunUpdate())
        {
            EditorDocument.UndoStack.Push(new UndoableStep(ArriveWithPlace, Leave));
            Leave();
            replace();
            ArriveWithPlace();
            EditorDocument.UndoStack.Push(new UndoableStep(Leave, ArriveWithPlace));
        }
    }

    private void LeaveWithPlace(bool keepsLineNumbers)
    {
        Leaving?.Invoke();
        IsCarrying = true;
        _keepsLineNumbers = keepsLineNumbers;
    }

    private void ArriveWithPlace()
    {
        IsCarrying = false;
        SelectionPlaced?.Invoke();
    }

    internal int OffsetOfTop(EditorPlace place)
    {
        var line = EditorDocument.GetLineByNumber(Math.Min(place.Line, EditorDocument.LineCount));
        return line.Offset + Math.Min(place.Column, line.Length);
    }

    private void RememberTop(object? sender, DocumentChangeEventArgs args)
    {
        _topBeforeChange = Place is { } place && place.Line <= EditorDocument.LineCount ? OffsetOfTop(place) : null;
    }

    private void CarryPlaces(object? sender, DocumentChangeEventArgs args)
    {
        if (!IsCarrying && Place is null && Rectangle is null)
        {
            return;
        }

        var carry = IsCarrying && !_keepsLineNumbers ? new TextCarry(args.RemovedText.Text, args.InsertedText.Text) : null;
        int Move(int offset, bool forward)
            => carry?.Carry(offset, forward)
                ?? (IsCarrying ? KeepLineNumber(args, offset) : args.GetNewOffset(offset, AnchorMovementType.Default));
        RectangleCorner MoveCorner(RectangleCorner corner) => corner with { Offset = Move(corner.Offset, false) };

        if (Place is { } place)
        {
            var stays = IsCarrying && _keepsLineNumbers || place is { Line: 1, Column: 0, Rows: 0 };
            var moved = stays || _topBeforeChange is not { } top
                ? place
                : PlacedAt(place, carry?.Carry(top, true)
                    ?? args.GetNewOffset(top, AnchorMovementType.BeforeInsertion));
            Place = moved with { CaretWasVisible = place.CaretWasVisible && !IsCarrying };
        }

        if (Rectangle is { } rectangle)
        {
            Rectangle = new(MoveCorner(rectangle.Start), MoveCorner(rectangle.End), null);
        }

        if (!IsCarrying)
        {
            return;
        }

        var (start, end, caret) = (SelectionStart, SelectionStart + SelectionLength, CaretIndex);
        var selected = end > start;
        var newStart = Move(start, selected || carry?.IsLineStart(start) == true);
        var newEnd = selected ? Math.Max(newStart, Move(end, false)) : newStart;
        SelectionStart = newStart;
        SelectionLength = newEnd - newStart;
        CaretIndex = selected && caret == start ? newStart
            : selected && caret == end ? newEnd
            : Move(caret, carry?.IsLineStart(caret) == true);
    }

    private EditorPlace PlacedAt(EditorPlace place, int offset)
    {
        var line = EditorDocument.GetLineByOffset(offset);
        return place with { Line = line.LineNumber, Column = offset - line.Offset };
    }

    private int KeepLineNumber(DocumentChangeEventArgs args, int offset)
    {
        var within = offset - args.Offset;
        if (within <= 0 || within >= args.RemovalLength)
        {
            return args.GetNewOffset(offset, AnchorMovementType.Default);
        }

        var first = EditorDocument.GetLineByOffset(args.Offset);
        var number = first.LineNumber;
        var column = args.Offset - first.Offset;
        var removed = args.RemovedText.Text;
        for (var index = 0; index < within; index++)
        {
            if (removed[index] == '\n' || (removed[index] == '\r' && removed[index + 1] != '\n'))
            {
                number++;
                column = 0;
            }
            else
            {
                column++;
            }
        }

        var line = EditorDocument.GetLineByNumber(Math.Min(number, EditorDocument.LineCount));
        var kept = line.Offset + Math.Min(column, line.Length);
        return kept > 0 && kept < EditorDocument.TextLength && char.IsLowSurrogate(EditorDocument.GetCharAt(kept)) ? kept - 1 : kept;
    }
}
