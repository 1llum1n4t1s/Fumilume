using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using AvaloniaEdit.Rendering;
using Fumilume.ViewModels;

namespace Fumilume.Views;

internal sealed class BookmarkRenderer(Func<DocumentViewModel?> getDocument) : IBackgroundRenderer
{
    public KnownLayer Layer => KnownLayer.Background;

    public void Draw(TextView textView, DrawingContext drawingContext)
    {
        if (getDocument() is not { } document || textView.VisualLinesValid is false)
        {
            return;
        }

        var lines = document.Bookmarks.Lines;
        if (lines.Count == 0)
        {
            return;
        }

        if (FindBrush(textView, "BookmarkTint") is not { } tint ||
            FindBrush(textView, "AccentBrush") is not { } accent)
        {
            return;
        }

        foreach (var visualLine in textView.VisualLines)
        {
            if (!lines.Contains(visualLine.FirstDocumentLine.LineNumber))
            {
                continue;
            }

            var top = visualLine.VisualTop - textView.VerticalOffset;
            var height = visualLine.Height;
            drawingContext.FillRectangle(tint, new Rect(0, top, textView.Bounds.Width, height));
            drawingContext.FillRectangle(accent, new Rect(0, top, 3, height));
        }
    }

    private static IBrush? FindBrush(TextView textView, string key)
        => textView.TryFindResource(key, textView.ActualThemeVariant, out var value)
            ? value as IBrush
            : null;
}
