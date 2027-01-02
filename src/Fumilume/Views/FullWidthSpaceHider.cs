using Avalonia.Media;
using AvaloniaEdit.Document;
using AvaloniaEdit.Rendering;

namespace Fumilume.Views;

internal sealed class FullWidthSpaceHider : DocumentColorizingTransformer
{
    private const char FullWidthSpace = '　';

    public bool IsEnabled { get; set; }

    protected override void ColorizeLine(DocumentLine line)
    {
        if (!IsEnabled)
        {
            return;
        }

        var text = CurrentContext.Document.GetText(line);
        for (var index = text.IndexOf(FullWidthSpace);
             index >= 0;
             index = text.IndexOf(FullWidthSpace, index + 1))
        {
            var offset = line.Offset + index;
            ChangeLinePart(offset, offset + 1, element =>
                element.TextRunProperties.SetForegroundBrush(Brushes.Transparent));
        }
    }
}
