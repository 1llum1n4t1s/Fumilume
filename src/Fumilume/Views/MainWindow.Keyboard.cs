using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit.Search;
using Fumilume.Services;
using Fumilume.ViewModels;

namespace Fumilume.Views;

public sealed partial class MainWindow
{
    private static readonly IDisposable KeyBindingChordCancellation = InputElement.KeyDownEvent.AddClassHandler<MainWindow>(
        (window, args) =>
        {
            if (args.Handled && !IsModifierKey(args.Key))
            {
                window._formatDocumentChordPending = false;
            }
        },
        RoutingStrategies.Tunnel,
        handledEventsToo: true);

    private static bool IsModifierKey(Key key)
        => key is Key.LeftCtrl or Key.RightCtrl or Key.LWin or Key.RWin
            or Key.LeftShift or Key.RightShift or Key.LeftAlt or Key.RightAlt;

    private void OnGlobalKeyDown(object? sender, KeyEventArgs args)
    {
        if (_heldInput is not null)
        {
            args.Handled = true;
            return;
        }

        if (args.Key == Key.Escape && _dragTab is not null)
        {
            EndTabDrag();
            args.Handled = true;
            return;
        }

        if (IsModifierKey(args.Key))
        {
            return;
        }

        var chordPending = _formatDocumentChordPending
            && DateTime.UtcNow - _workspaceChordStarted <= TimeSpan.FromSeconds(3);
        _formatDocumentChordPending = false;
        var primaryOnly = args.KeyModifiers == (UsesMacPlatformConventions ? KeyModifiers.Meta : KeyModifiers.Control);
        if (_viewModel.SelectedPdf is { } pdf && !_viewModel.IsCommandPaletteOpen
            && FocusManager?.GetFocusedElement() is not TextBox)
        {
            if (primaryOnly && args.Key == Key.C)
            {
                _viewModel.CopyPdfSelectionCommand.Execute(null);
                args.Handled = true;
                return;
            }
            if (primaryOnly && args.Key == Key.A)
            {
                pdf.SelectAllTextCommand.Execute(null);
                args.Handled = true;
                return;
            }
            if (HandlePdfNavigationKey(pdf, args, FocusManager?.GetFocusedElement()))
            {
                args.Handled = true;
                return;
            }
        }
        if (chordPending && primaryOnly && args.Key == Key.O)
        {
            _viewModel.OpenFolderCommand.Execute(null);
            args.Handled = true;
            return;
        }
        if (args.Key == Key.B
            && args.KeyModifiers == ((UsesMacPlatformConventions ? KeyModifiers.Meta : KeyModifiers.Control) | KeyModifiers.Shift))
        {
            _viewModel.SidePanel.ToggleSidePanelCommand.Execute(null);
            args.Handled = true;
            return;
        }
        if (primaryOnly && args.Key == Key.B)
        {
            _viewModel.ToggleFolderTreeCommand.Execute(null);
            args.Handled = true;
            return;
        }
        if (UsesMacPlatformConventions && primaryOnly && args.Key == Key.K)
        {
            _formatDocumentChordPending = true;
            _workspaceChordStarted = DateTime.UtcNow;
            _viewModel.StatusMessage = "⌘K が押されました。⌘O でフォルダを開きます";
            args.Handled = true;
            return;
        }
        if (TryHandleMacShortcut(args))
        {
            return;
        }

        var controlOnly = args.KeyModifiers == KeyModifiers.Control;
        if (chordPending && controlOnly && args.Key == Key.D && _viewModel.IsDocumentSelected)
        {
            _viewModel.RunEditorCommandCommand.Execute(EditorCommandId.FormatDocument);
            args.Handled = true;
            return;
        }

        if (controlOnly && args.Key == Key.K)
        {
            _formatDocumentChordPending = true;
            _workspaceChordStarted = DateTime.UtcNow;
            _viewModel.StatusMessage = ControlKChordMessage(UsesMacPlatformConventions);
            args.Handled = true;
            return;
        }

        if (controlOnly && args.Key == Key.O)
        {
            _viewModel.OpenCommand.Execute(null);
            args.Handled = true;
            return;
        }

        var primaryModifier = UsesMacPlatformConventions ? KeyModifiers.Meta : KeyModifiers.Control;
        if (args.KeyModifiers.HasFlag(primaryModifier)
            && args.KeyModifiers.HasFlag(KeyModifiers.Shift)
            && args.Key == Key.F)
        {
            _viewModel.GrepCommand.Execute(null);
            args.Handled = true;
            return;
        }

        if (!_viewModel.IsDocumentSelected)
        {
            return;
        }

        if (args.KeyModifiers.HasFlag(primaryModifier) && args.Key == Key.F)
        {
            OpenSearch(replace: false);
            args.Handled = true;
        }
        else if (args.KeyModifiers.HasFlag(primaryModifier) && args.Key == Key.H)
        {
            OpenSearch(replace: true);
            args.Handled = true;
        }
        else if (args.Key == Key.F3)
        {
            ShowEditorForSearch();
            if (!_searchPanel.IsOpened)
            {
                OpenSearch(replace: false);
            }
            else if (args.KeyModifiers.HasFlag(KeyModifiers.Shift))
            {
                SearchCommands.FindPrevious.Execute(null, _editor.TextArea);
            }
            else
            {
                SearchCommands.FindNext.Execute(null, _editor.TextArea);
            }

            args.Handled = true;
        }
    }

    internal static string ControlKChordMessage(bool macOS)
        => macOS
            ? "Ctrl+K が押されました。⌘O でフォルダを開く、Ctrl+D で書式整形します"
            : "Ctrl+K が押されました。Ctrl+O でフォルダを開く、Ctrl+D で書式整形します";

    internal bool EditorBodyHasFocus()
        => _editor.IsKeyboardFocusWithin && FocusManager?.GetFocusedElement() is not TextBox;

    private bool TryHandleMacShortcut(KeyEventArgs args)
    {
        if (!UsesMacPlatformConventions)
        {
            return false;
        }

        var commandOnly = args.KeyModifiers == KeyModifiers.Meta;
        var commandShift = args.KeyModifiers == (KeyModifiers.Meta | KeyModifiers.Shift);
        var commandAlt = args.KeyModifiers == (KeyModifiers.Meta | KeyModifiers.Alt);
        if (commandShift)
        {
            switch (args.Key)
            {
                case Key.Z when EditorBodyHasFocus():
                    _viewModel.RedoCommand.Execute(null);
                    break;
                case Key.S:
                    _viewModel.SaveAsCommand.Execute(null);
                    break;
                case Key.R:
                    _viewModel.ReloadCommand.Execute(null);
                    break;
                case Key.M:
                    _viewModel.TogglePreviewCommand.Execute(null);
                    break;
                case Key.P:
                    _viewModel.OpenCommandPaletteCommand.Execute(null);
                    break;
                case Key.T:
                    _viewModel.ReopenLastClosedTabCommand.Execute(null);
                    break;
                default:
                    return false;
            }
        }
        else if (commandOnly)
        {
            switch (args.Key)
            {
                case Key.N:
                    _viewModel.NewDocumentCommand.Execute(null);
                    break;
                case Key.O:
                    _viewModel.OpenCommand.Execute(null);
                    break;
                case Key.S:
                    _viewModel.SaveCommand.Execute(null);
                    break;
                case Key.W:
                    _viewModel.CloseTabCommand.Execute(_viewModel.SelectedTab);
                    break;
                case Key.G:
                    _viewModel.GoToLineCommand.Execute(null);
                    break;
                case Key.OemComma:
                    _viewModel.OpenSettingsCommand.Execute(null);
                    break;
                case Key.Z when EditorBodyHasFocus():
                    _viewModel.UndoCommand.Execute(null);
                    break;
                case Key.X when EditorBodyHasFocus():
                    _editor.Cut();
                    break;
                case Key.C when EditorBodyHasFocus():
                    _editor.Copy();
                    break;
                case Key.V when EditorBodyHasFocus():
                    _editor.Paste();
                    break;
                case Key.A when EditorBodyHasFocus():
                    _editor.SelectAll();
                    break;
                default:
                    return false;
            }
        }
        else if (commandAlt && args.Key == Key.S)
        {
            _viewModel.SaveAllCommand.Execute(null);
        }
        else
        {
            return false;
        }

        args.Handled = true;
        return true;
    }
}
