namespace Fumilume.ViewModels;

public sealed record ContextMenuEntry(
    string Header,
    Func<Task>? Run = null,
    string? Gesture = null,
    bool IsEnabled = true,
    IReadOnlyList<ContextMenuEntry>? Children = null,
    string? ToolTip = null)
{
    public bool IsSeparator { get; init; }

    public static ContextMenuEntry Separator { get; } = new(string.Empty, IsEnabled: false) { IsSeparator = true };

    public bool HasChildren => Children is { Count: > 0 };
}
