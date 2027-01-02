using System.Windows.Input;
using Fumilume.Services;

namespace Fumilume.ViewModels;

public sealed class EditorMenuNode
{
    private EditorMenuNode(
        string title,
        IReadOnlyList<EditorMenuNode> children,
        ICommand? command,
        object? commandParameter,
        string? gesture)
    {
        Title = title;
        Children = children;
        Command = command;
        CommandParameter = commandParameter;
        Gesture = gesture;
    }

    public string Title { get; }

    public IReadOnlyList<EditorMenuNode> Children { get; }

    public ICommand? Command { get; }

    public object? CommandParameter { get; }

    public string? Gesture { get; }

    public static IReadOnlyList<EditorMenuNode> BuildMenu(ICommand runCommand)
        =>
        [
            .. EditorCommandCatalog.Groups.Select(group => new EditorMenuNode(
                group.Category,
                [.. group.Commands.Select(command => Leaf(command, runCommand))],
                command: null,
                commandParameter: null,
                gesture: null)),
        ];

    private static EditorMenuNode Leaf(EditorCommandDefinition definition, ICommand runCommand)
        => new(definition.Title, [], runCommand, definition.Id, definition.Gesture);
}
