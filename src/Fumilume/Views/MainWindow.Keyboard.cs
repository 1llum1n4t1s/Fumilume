using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using AvaloniaEdit.Editing;
using Fumilume.Services;
using Fumilume.ViewModels;

namespace Fumilume.Views;

/// <summary>ウィンドウ全体のキー操作と、キーボードマクロの記録。</summary>
public sealed partial class MainWindow
{
    private void OnGlobalKeyDown(object? sender, KeyEventArgs args)
    {
        if (_formatDocumentChordPending)
        {
            if (DateTime.UtcNow - _workspaceChordStarted > TimeSpan.FromSeconds(3))
                _formatDocumentChordPending = false;
            else if (args.Key is Key.LeftCtrl or Key.RightCtrl or Key.LWin or Key.RWin
                or Key.LeftShift or Key.RightShift or Key.LeftAlt or Key.RightAlt)
                return;
        }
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
        if (_formatDocumentChordPending && primaryOnly && args.Key == Key.O)
        {
            _formatDocumentChordPending = false;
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
        if (_formatDocumentChordPending)
        {
            _formatDocumentChordPending = false;
            if (controlOnly && args.Key == Key.D && _viewModel.IsDocumentSelected)
            {
                _viewModel.RunEditorCommandCommand.Execute(EditorCommandId.FormatDocument);
                args.Handled = true;
                return;
            }
        }

        // 複数ストロークは KeyBinding で表せないため、フォルダを開く Ctrl+K, Ctrl+O と
        // 文書全体を書式整形する Ctrl+K, Ctrl+D をここで受ける。
        if (controlOnly && args.Key == Key.K)
        {
            _formatDocumentChordPending = true;
            _workspaceChordStarted = DateTime.UtcNow;
            _viewModel.StatusMessage = ControlKChordMessage(UsesMacPlatformConventions);
            args.Handled = true;
            return;
        }

        // Ctrl+O 単独は二打目として使われる Ctrl+K, Ctrl+O より後に判定する（XAML の KeyBinding だと先に奪う）。
        if (controlOnly && args.Key == Key.O)
        {
            _viewModel.OpenCommand.Execute(null);
            args.Handled = true;
            return;
        }

        // フォルダ横断検索はどのタブを見ていても始められる（結果タブからの再検索を含む）。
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
                _searchPanel.FindPrevious();
            }
            else
            {
                _searchPanel.FindNext(_editor.CaretOffset);
                _viewModel.RecordMacroStep(new MacroStep
                {
                    Kind = MacroStepKind.FindNext,
                    Text = _searchPanel.SearchPattern ?? string.Empty,
                    MatchCase = _searchPanel.MatchCase,
                    UseRegex = _searchPanel.UseRegex,
                });
            }

            args.Handled = true;
        }
    }

    /// <summary>macOS では二打目のフォルダを開く操作が ⌘O なので、実際に効くキーだけを案内する。</summary>
    internal static string ControlKChordMessage(bool macOS)
        => macOS
            ? "Ctrl+K が押されました。⌘O でフォルダを開く、Ctrl+D で書式整形します"
            : "Ctrl+K が押されました。Ctrl+O でフォルダを開く、Ctrl+D で書式整形します";

    /// <summary>
    /// 本文向けの編集ショートカットを受けてよいか。検索・置換パネルは本文エディタの子なので
    /// <c>IsKeyboardFocusWithin</c> だけでは真になるため、入力欄（TextBox）にいるときは除く。
    /// </summary>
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
                    // Command+Shift+F は下の検索処理で扱う。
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
                    // Command+F / Command+H は下の検索処理で扱う。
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

    // ===== キーボードマクロの記録 =====

    /// <summary>
    /// カーソル移動・削除・改行・タブを 1 手として記録する。文字入力は
    /// <see cref="OnEditorTextEnteredForMacro"/> が受けるので、ここでは扱わない。
    /// </summary>
    private void OnEditorKeyDownForMacro(object? sender, KeyEventArgs args)
    {
        if (!_viewModel.IsCapturingMacro)
        {
            return;
        }

        var shift = args.KeyModifiers.HasFlag(KeyModifiers.Shift);
        var step = ResolveRecordedMotion(args.Key, args.KeyModifiers) is { } motion
            ? Motion(motion, shift)
            : args.Key switch
        {
            // 削除の binding は OS 共通。Alt / Meta など無操作の組み合わせは記録しない。
            Key.Back when args.KeyModifiers is KeyModifiers.None or KeyModifiers.Shift
                => new MacroStep { Kind = MacroStepKind.DeleteBack },
            Key.Back when args.KeyModifiers == KeyModifiers.Control
                => new MacroStep { Kind = MacroStepKind.DeleteBack, Motion = MacroMotion.WordLeft },
            Key.Delete when args.KeyModifiers == KeyModifiers.None
                => new MacroStep { Kind = MacroStepKind.DeleteForward },
            Key.Delete when args.KeyModifiers == KeyModifiers.Control
                => new MacroStep { Kind = MacroStepKind.DeleteForward, Motion = MacroMotion.WordRight },
            Key.Enter or Key.Return => new MacroStep { Kind = MacroStepKind.InsertNewLine },

            // Tab / Shift+Tab は、AcceptsTab が有効なときだけ記録する（切れているとフォーカス移動になる）。
            // 再生時の設定（TAB か空白か、字下げ幅）に従わせるため、文字ではなく操作として記録する。
            Key.Tab when args.KeyModifiers == KeyModifiers.None && _editor.Options.AcceptsTab
                => new MacroStep
                {
                    Kind = _editor.SelectionLength == 0 ? MacroStepKind.InsertTab : MacroStepKind.Indent,
                },
            Key.Tab when args.KeyModifiers == KeyModifiers.Shift && _editor.Options.AcceptsTab
                => new MacroStep { Kind = MacroStepKind.Unindent },
            _ => null,
        };

        if (step is not null)
        {
            _viewModel.RecordMacroStep(step);
        }
    }

    private static MacroMotion? ResolveRecordedMotion(Key key, KeyModifiers modifiers)
    {
        if (!UsesMacPlatformConventions)
        {
            var ctrl = modifiers.HasFlag(KeyModifiers.Control);
            return key switch
            {
                Key.Left => ctrl ? MacroMotion.WordLeft : MacroMotion.CharacterLeft,
                Key.Right => ctrl ? MacroMotion.WordRight : MacroMotion.CharacterRight,
                Key.Up => MacroMotion.LineUp,
                Key.Down => MacroMotion.LineDown,
                Key.Home => ctrl ? MacroMotion.DocumentStart : MacroMotion.LineStart,
                Key.End => ctrl ? MacroMotion.DocumentEnd : MacroMotion.LineEnd,
                _ => null,
            };
        }

        // AvaloniaEdit は Avalonia.Native の macOS 用 hotkey 設定をそのまま使う。
        // Shift は選択範囲の拡張なので、移動単位を決めるときだけ除く。
        var navigationModifiers = modifiers & ~KeyModifiers.Shift;
        return (key, navigationModifiers) switch
        {
            (Key.Left, KeyModifiers.None) => MacroMotion.CharacterLeft,
            (Key.Right, KeyModifiers.None) => MacroMotion.CharacterRight,
            (Key.Left, KeyModifiers.Alt) => MacroMotion.WordLeft,
            (Key.Right, KeyModifiers.Alt) => MacroMotion.WordRight,
            (Key.Left, KeyModifiers.Meta) => MacroMotion.LineStart,
            (Key.Right, KeyModifiers.Meta) => MacroMotion.LineEnd,
            (Key.Up, KeyModifiers.None) => MacroMotion.LineUp,
            (Key.Down, KeyModifiers.None) => MacroMotion.LineDown,
            (Key.Home, KeyModifiers.None) => MacroMotion.LineStart,
            (Key.End, KeyModifiers.None) => MacroMotion.LineEnd,
            (Key.Home, KeyModifiers.Meta) => MacroMotion.DocumentStart,
            (Key.End, KeyModifiers.Meta) => MacroMotion.DocumentEnd,
            _ => null,
        };
    }

    private void OnEditorTextEnteredForMacro(object? sender, TextInputEventArgs args)
    {
        if (_viewModel.IsCapturingMacro && !string.IsNullOrEmpty(args.Text))
        {
            _viewModel.RecordMacroStep(new MacroStep { Kind = MacroStepKind.InsertText, Text = args.Text });
        }
    }

    private static MacroStep Motion(MacroMotion motion, bool extendSelection)
        => new() { Kind = MacroStepKind.MoveCaret, Motion = motion, ExtendSelection = extendSelection };
}
