namespace Fumilume.ViewModels;

public sealed partial class DocumentViewModel
{
    private sealed record BeforeShrink(
        string Text,
        int SelectionStart,
        int SelectionLength,
        int CaretIndex,
        EditorPlace? Place,
        RectanglePlace? Rectangle,
        int[] Marks,
        long Expires);

    private sealed record ShrunkState(
        BeforeShrink Before, int SelectionStart, int SelectionLength, int CaretIndex, int[] Marks);

    private ShrunkState? _shrunk;

    internal TimeSpan ShrinkRestoreWindow { get; set; } = TimeSpan.FromSeconds(10);

    internal void ForgetShrunk() => _shrunk = null;

    private BeforeShrink? RewindShrunk(string path)
    {
        var shrunk = _shrunk;
        _shrunk = null;
        if (shrunk is null
            || FilePath is not { } current
            || !Services.FileNameRules.ArePathsEqual(current, path)
            || Environment.TickCount64 >= shrunk.Before.Expires
            || (shrunk.SelectionStart, shrunk.SelectionLength, shrunk.CaretIndex)
                != (SelectionStart, SelectionLength, CaretIndex)
            || !shrunk.Marks.SequenceEqual(Bookmarks.Lines))
        {
            return null;
        }

        var before = shrunk.Before;
        EditorDocument.Replace(0, EditorDocument.TextLength, before.Text);
        Bookmarks.Restore(before.Marks);
        SelectionStart = before.SelectionStart;
        SelectionLength = before.SelectionLength;
        CaretIndex = before.CaretIndex;
        Place = before.Place;
        Rectangle = before.Rectangle;
        SelectionPlaced?.Invoke();
        return before;
    }

    private BeforeShrink? ReloadText(string text, BeforeShrink? before)
    {
        if (string.Equals(Text, text, StringComparison.Ordinal))
        {
            return before;
        }

        ReplaceCarryingPlaces(false, () =>
        {
            if (before is null && text.Length < EditorDocument.TextLength)
            {
                before = new BeforeShrink(
                    EditorDocument.Text,
                    SelectionStart,
                    SelectionLength,
                    CaretIndex,
                    Place,
                    Rectangle is { } rectangle ? rectangle with { Shape = null } : null,
                    [.. Bookmarks.Lines],
                    Environment.TickCount64 + (long)ShrinkRestoreWindow.TotalMilliseconds);
            }

            EditorDocument.Replace(0, EditorDocument.TextLength, text);
        });
        return before;
    }

    private void KeepShrunk(BeforeShrink? before)
    {
        _shrunk = before is not null && EditorDocument.TextLength < before.Text.Length
            ? new ShrunkState(before, SelectionStart, SelectionLength, CaretIndex, [.. Bookmarks.Lines])
            : null;
        if (Place is not null)
        {
            RevealRequested?.Invoke();
        }
    }
}
