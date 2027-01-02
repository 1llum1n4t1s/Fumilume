using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace Fumilume.Views;

public sealed partial class MainWindow
{
    private sealed record HeldInput(KeyBinding[] KeyBindings, bool AllowDrop, bool IsEnabled)
    {
        public TaskCompletionSource Released { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private HeldInput? _heldInput;

    private void InstallInputHold()
    {
        foreach (var routedEvent in new RoutedEvent[]
        {
            KeyDownEvent, KeyUpEvent, TextInputEvent,
            PointerPressedEvent, PointerMovedEvent, PointerReleasedEvent, PointerWheelChangedEvent,
        })
        {
            AddHandler(routedEvent, OnInputWhileHeld, RoutingStrategies.Tunnel, handledEventsToo: true);
        }
    }

    private void HoldInput()
    {
        if (_heldInput is not null)
        {
            return;
        }

        _heldInput = new HeldInput([.. KeyBindings], DragDrop.GetAllowDrop(this), IsEnabled);
        KeyBindings.Clear();
        DragDrop.SetAllowDrop(this, false);
        IsEnabled = false;
    }

    private void ReleaseInput()
    {
        if (_heldInput is not { } held)
        {
            return;
        }

        _heldInput = null;
        IsEnabled = held.IsEnabled;
        KeyBindings.AddRange(held.KeyBindings);
        DragDrop.SetAllowDrop(this, held.AllowDrop);
        held.Released.TrySetResult();
    }

    private async Task WaitUntilOutsideChangesAreAllowedAsync()
    {
        while (_heldInput is { } held)
        {
            await held.Released.Task;
        }
    }

    private void OnInputWhileHeld(object? sender, RoutedEventArgs args)
        => args.Handled |= _heldInput is not null;

    private bool RejectDragWhileHeld(DragEventArgs args)
    {
        if (_heldInput is null)
        {
            return false;
        }

        args.DragEffects = DragDropEffects.None;
        args.Handled = true;
        return true;
    }
}
