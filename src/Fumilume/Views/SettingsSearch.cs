using System.Text;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;

namespace Fumilume.Views;

internal static class SettingsSearch
{
    internal const string CardClass = "settingscard";

    public static List<Control> FindCards(object? root)
    {
        var cards = new List<Control>();
        CollectCards(root, cards);
        return cards;
    }

    public static string CollectText(object? node)
    {
        var builder = new StringBuilder();
        AppendText(node, builder);
        return builder.ToString();
    }

    private static void CollectCards(object? node, List<Control> cards)
    {
        if (node is HeaderedContentControl headered && headered.Classes.Contains(CardClass))
        {
            cards.Add(headered);
            return;
        }

        foreach (var child in Children(node))
        {
            CollectCards(child, cards);
        }
    }

    private static void AppendText(object? node, StringBuilder builder)
    {
        switch (node)
        {
            case null:
                return;
            case string text:
                builder.Append(text).Append('\n');
                return;
            case TextBlock textBlock:
                builder.Append(textBlock.Text).Append('\n');
                return;
            case TextBox textBox:
                builder.Append(textBox.PlaceholderText).Append('\n');
                return;
        }

        foreach (var child in Children(node))
        {
            AppendText(child, builder);
        }
    }

    private static IEnumerable<object?> Children(object? node)
    {
        switch (node)
        {
            case HeaderedContentControl headered:
                yield return headered.Header;
                yield return headered.Content;
                break;
            case ContentControl content:
                yield return content.Content;
                break;
            case ItemsControl items:
                foreach (var item in items.Items)
                {
                    yield return item;
                }

                break;
            case Panel panel:
                foreach (var child in panel.Children)
                {
                    yield return child;
                }

                break;
            case Decorator decorator:
                yield return decorator.Child;
                break;
        }
    }
}
