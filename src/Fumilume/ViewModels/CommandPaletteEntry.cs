namespace Fumilume.ViewModels;

public sealed class CommandPaletteEntry(string category, string title, string? gesture, Func<Task> run)
{
    public string Category { get; } = category;

    public string Title { get; } = title;

    public string? Gesture { get; } = ToDisplayGesture(gesture);

    public string AutomationName
        => string.IsNullOrEmpty(Gesture) ? $"{Category} {Title}" : $"{Category} {Title} ({Gesture})";

    private static readonly (string Name, string Symbol)[] OemKeyNames =
    [
        ("OemOpenBrackets", "["),
        ("OemCloseBrackets", "]"),
        ("OemComma", ","),
        ("OemPeriod", "."),
        ("OemMinus", "-"),
        ("OemSemicolon", ";"),
        ("OemQuestion", "/"),
        ("OemTilde", "`"),
        ("OemPipe", "\\"),
        ("OemQuotes", "'"),
    ];

    internal static string? ToDisplayGesture(string? gesture)
    {
        if (string.IsNullOrEmpty(gesture))
        {
            return gesture;
        }

        var display = gesture;
        foreach (var (name, symbol) in OemKeyNames)
        {
            display = display.Replace(name, symbol, StringComparison.Ordinal);
        }

        return display;
    }

    internal static string? ToMacGesture(string? gesture)
        => gesture?
            .Replace("Ctrl+Shift+", "⇧⌘", StringComparison.Ordinal)
            .Replace("Ctrl+", "⌘", StringComparison.Ordinal);

    public Task RunAsync() => run();
}
