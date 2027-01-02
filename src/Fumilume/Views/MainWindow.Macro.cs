using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using AvaloniaEdit.Editing;
using AvaloniaEdit.Search;
using Fumilume.Services;
using Fumilume.ViewModels;

namespace Fumilume.Views;

public sealed partial class MainWindow
{
    private const int StepsPerRedraw = 100;

    private bool _typingForMacro;
    private int _playedMacroSteps;

    private static readonly (RoutedCommand Command, Func<MacroStep> Step)[] EditorSteps =
    [
        (EditingCommands.MoveLeftByCharacter, () => Motion(MacroMotion.CharacterLeft, false)),
        (EditingCommands.SelectLeftByCharacter, () => Motion(MacroMotion.CharacterLeft, true)),
        (EditingCommands.MoveRightByCharacter, () => Motion(MacroMotion.CharacterRight, false)),
        (EditingCommands.SelectRightByCharacter, () => Motion(MacroMotion.CharacterRight, true)),
        (EditingCommands.MoveLeftByWord, () => Motion(MacroMotion.WordLeft, false)),
        (EditingCommands.SelectLeftByWord, () => Motion(MacroMotion.WordLeft, true)),
        (EditingCommands.MoveRightByWord, () => Motion(MacroMotion.WordRight, false)),
        (EditingCommands.SelectRightByWord, () => Motion(MacroMotion.WordRight, true)),
        (EditingCommands.MoveUpByLine, () => Motion(MacroMotion.LineUp, false)),
        (EditingCommands.SelectUpByLine, () => Motion(MacroMotion.LineUp, true)),
        (EditingCommands.MoveDownByLine, () => Motion(MacroMotion.LineDown, false)),
        (EditingCommands.SelectDownByLine, () => Motion(MacroMotion.LineDown, true)),
        (EditingCommands.MoveToLineStart, () => Motion(MacroMotion.LineStart, false)),
        (EditingCommands.SelectToLineStart, () => Motion(MacroMotion.LineStart, true)),
        (EditingCommands.MoveToLineEnd, () => Motion(MacroMotion.LineEnd, false)),
        (EditingCommands.SelectToLineEnd, () => Motion(MacroMotion.LineEnd, true)),
        (EditingCommands.MoveToDocumentStart, () => Motion(MacroMotion.DocumentStart, false)),
        (EditingCommands.SelectToDocumentStart, () => Motion(MacroMotion.DocumentStart, true)),
        (EditingCommands.MoveToDocumentEnd, () => Motion(MacroMotion.DocumentEnd, false)),
        (EditingCommands.SelectToDocumentEnd, () => Motion(MacroMotion.DocumentEnd, true)),
        (EditingCommands.Backspace, () => new MacroStep { Kind = MacroStepKind.DeleteBack }),
        (EditingCommands.DeletePreviousWord,
            () => new MacroStep { Kind = MacroStepKind.DeleteBack, Motion = MacroMotion.WordLeft }),
        (EditingCommands.Delete, () => new MacroStep { Kind = MacroStepKind.DeleteForward }),
        (EditingCommands.DeleteNextWord,
            () => new MacroStep { Kind = MacroStepKind.DeleteForward, Motion = MacroMotion.WordRight }),
        (ApplicationCommands.SelectAll, () => new MacroStep { Kind = MacroStepKind.SelectAll }),
        (AvaloniaEditCommands.DeleteLine, () => new MacroStep { Kind = MacroStepKind.DeleteLine }),
        (AvaloniaEditCommands.ToggleOverstrike, () => new MacroStep { Kind = MacroStepKind.ToggleOverstrike }),
    ];

    private static readonly Dictionary<RoutedCommand, Func<MacroStep>> StepsByCommand =
        EditorSteps.ToDictionary(entry => entry.Command, entry => entry.Step);

    private static readonly Dictionary<(MacroStepKind, MacroMotion, bool), RoutedCommand> CommandsByStep =
        EditorSteps.ToDictionary(entry => StepKey(entry.Step()), entry => entry.Command);

    private static readonly HashSet<RoutedCommand> CommandsKeepingText =
    [
        ApplicationCommands.Copy,
        ApplicationCommands.Delete,
        ApplicationCommands.Find,
        ApplicationCommands.Replace,
        SearchCommands.CloseSearchPanel,
        EditingCommands.EnterParagraphBreak,
        EditingCommands.EnterLineBreak,
    ];

    private static (MacroStepKind, MacroMotion, bool) StepKey(MacroStep step) => step.Kind switch
    {
        MacroStepKind.MoveCaret => (step.Kind, step.Motion, step.ExtendSelection),
        MacroStepKind.DeleteBack when step.Motion == MacroMotion.WordLeft => (step.Kind, step.Motion, false),
        MacroStepKind.DeleteForward when step.Motion == MacroMotion.WordRight => (step.Kind, step.Motion, false),
        _ => (step.Kind, MacroMotion.CharacterLeft, false),
    };

    private static MacroStep Motion(MacroMotion motion, bool extendSelection)
        => new() { Kind = MacroStepKind.MoveCaret, Motion = motion, ExtendSelection = extendSelection };

    private static string NotRecordedReason(RoutedCommand command)
    {
        if (command == EditingCommands.MoveUpByPage || command == EditingCommands.MoveDownByPage
            || command == EditingCommands.SelectUpByPage || command == EditingCommands.SelectDownByPage)
        {
            return "移動量がウィンドウの高さで変わります";
        }

        if (command.Name.StartsWith("BoxSelect", StringComparison.Ordinal))
        {
            return "矩形選択は再生できません";
        }

        if (command == ApplicationCommands.Cut || command == ApplicationCommands.Paste)
        {
            return "クリップボードの内容に依存します";
        }

        if (command == SearchCommands.ReplaceNext || command == SearchCommands.ReplaceAll)
        {
            return "置換は再生できません";
        }

        return command == ApplicationCommands.Undo || command == ApplicationCommands.Redo
            ? "元に戻す・やり直すは再生できません"
            : "再生に対応していない操作です";
    }

    private void InstallMacro()
    {
        var area = _editor.TextArea;
        area.TextEntering += (_, _) => _typingForMacro = true;
        area.TextEntered += OnEditorTextEnteredForMacro;
        area.AddHandler(RoutedCommand.ExecutedEvent, OnEditorCommandExecutedForMacro,
            RoutingStrategies.Bubble, handledEventsToo: true);
        area.AddHandler(KeyDownEvent, OnEditorTabForMacro, RoutingStrategies.Tunnel);
        area.AddHandler(DragDrop.DropEvent, OnEditorDropForMacro, RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(CsvPreview.TableEditedEvent, (_, _) => _viewModel.ReportNotRecorded("CSVの表の編集は再生できません"));
        _searchPanel.PropertyChanged += OnSearchConditionChangedForMacro;
        InstallInputHold();
        _searchPanel.AddHandler(KeyDownEvent, OnSearchEnterForMacro, RoutingStrategies.Bubble, handledEventsToo: true);
        _viewModel.PlayEditorStep = PlayMacroStep;
        _viewModel.CanStartPlayback = () => !IsClosingInProgress && _heldInput is null;
        _viewModel.FinishPlayback = RequestContentFocusIfLost;
        AddHandler(KeyDownEvent, OnEscapeWhileWaitingForMacro, RoutingStrategies.Tunnel);
        _viewModel.AlignCaretColumn = () =>
        {
            if (area.Selection is not RectangleSelection)
            {
                area.Caret.VisualColumn = -1;
                SettleCaretColumn(area);
            }
        };
        _viewModel.PreparePlayback = () =>
        {
            _playedMacroSteps = 0;
            _editor.UpdateLayout();
        };
    }

    private void OnEscapeWhileWaitingForMacro(object? sender, KeyEventArgs args)
    {
        if (args.Key == Key.Escape && _viewModel.IsWaitingToPlayMacro)
        {
            _viewModel.StopMacro();
            args.Handled = true;
        }
    }

    private void OnSearchConditionChangedForMacro(object? sender, AvaloniaPropertyChangedEventArgs args)
    {
        if (args.Property != SearchPanel.SearchPatternProperty && args.Property != SearchPanel.MatchCaseProperty
            && args.Property != SearchPanel.UseRegexProperty && args.Property != SearchPanel.WholeWordsProperty)
        {
            return;
        }

        if (!_viewModel.IsCapturingMacro || !_searchPanel.IsOpened)
        {
            return;
        }

        try
        {
            _ = SearchStrategyFactory.Create(_searchPanel.SearchPattern ?? string.Empty, !_searchPanel.MatchCase,
                _searchPanel.WholeWords, _searchPanel.UseRegex ? SearchMode.RegEx : SearchMode.Normal);
        }
        catch (SearchPatternException)
        {
            _viewModel.ReportNotRecorded("正規表現が正しくありません");
            return;
        }

        _viewModel.RecordMacroStep(SearchStep(MacroStepKind.FindAsTyped));
    }

    private void OnEditorDropForMacro(object? sender, DragEventArgs args)
    {
        if (!args.DataTransfer.Contains(DataFormat.File))
        {
            _viewModel.ReportNotRecorded("ドラッグ＆ドロップは再生できません");
        }
    }

    private MacroStep SearchStep(MacroStepKind kind) => new()
    {
        Kind = kind,
        Text = _searchPanel.SearchPattern ?? string.Empty,
        MatchCase = _searchPanel.MatchCase,
        UseRegex = _searchPanel.UseRegex,
        WholeWords = _searchPanel.WholeWords,
    };

    private void OnSearchEnterForMacro(object? sender, KeyEventArgs args)
    {
        if (args.Key == Key.Enter && _viewModel.IsCapturingMacro && args.Source is Visual source
            && (source is TextBox || source.FindAncestorOfType<TextBox>() is not null))
        {
            _viewModel.RecordMacroStep(SearchStep(args.KeyModifiers.HasFlag(KeyModifiers.Shift)
                ? MacroStepKind.FindPrevious
                : MacroStepKind.FindNext));
        }
    }

    private void OnEditorTextEnteredForMacro(object? sender, TextInputEventArgs args)
    {
        _typingForMacro = false;
        if (_viewModel.IsCapturingMacro && !string.IsNullOrEmpty(args.Text))
        {
            _viewModel.RecordMacroStep(args.Text is "\n" or "\r" or "\r\n"
                ? new MacroStep { Kind = MacroStepKind.InsertNewLine }
                : new MacroStep { Kind = MacroStepKind.InsertText, Text = args.Text });
        }
    }

    private void OnEditorCommandExecutedForMacro(object? sender, ExecutedRoutedEventArgs args)
    {
        if (_typingForMacro || !args.Handled || !_viewModel.IsCapturingMacro || args.Command is not RoutedCommand command)
        {
            return;
        }

        if (command == SearchCommands.FindNext)
        {
            _viewModel.RecordMacroStep(SearchStep(MacroStepKind.FindNext));
        }
        else if (command == SearchCommands.FindPrevious)
        {
            _viewModel.RecordMacroStep(SearchStep(MacroStepKind.FindPrevious));
        }
        else if (ActsOnSearchBox(command, args.Source))
        {
        }
        else if (command == AvaloniaEditCommands.ToggleOverstrike && !_editor.Options.AllowToggleOverstrikeMode)
        {
        }
        else if (StepsByCommand.TryGetValue(command, out var step))
        {
            _viewModel.RecordMacroStep(step());
        }
        else if (!CommandsKeepingText.Contains(command))
        {
            _viewModel.ReportNotRecorded(NotRecordedReason(command));
        }
    }

    private bool ActsOnSearchBox(RoutedCommand command, object? source)
        => command != SearchCommands.ReplaceNext && command != SearchCommands.ReplaceAll
            && source is Visual visual
            && (ReferenceEquals(visual, _searchPanel) || _searchPanel.IsVisualAncestorOf(visual))
            && _searchPanel.CommandBindings.Any(binding => binding.Command == command);

    private void OnEditorTabForMacro(object? sender, KeyEventArgs args)
    {
        _typingForMacro = false;
        var area = _editor.TextArea;
        if (args.Key != Key.Tab || !area.IsFocused || !_editor.Options.AcceptsTab)
        {
            return;
        }

        _viewModel.RecordMacroStep(new MacroStep
        {
            Kind = args.KeyModifiers == KeyModifiers.Shift ? MacroStepKind.Unindent : MacroStepKind.InsertTab,
        });
        if (args.KeyModifiers == KeyModifiers.Shift)
        {
            RemoveIndentation(area);
            args.Handled = true;
        }
    }

    private void PlayMacroStep(MacroStep step)
    {
        var area = _editor.TextArea;
        if (++_playedMacroSteps % StepsPerRedraw == 0)
        {
            area.TextView.Redraw();
        }

        if (step.Kind == MacroStepKind.MoveCaret)
        {
            _editor.UpdateLayout();
        }

        switch (step.Kind)
        {
            case MacroStepKind.InsertText:
                ReplayText(area, step);
                break;
            case MacroStepKind.InsertNewLine:
                area.PerformTextInput("\n");
                break;
            case MacroStepKind.InsertTab:
            case MacroStepKind.Indent:
                ReplayTab(area);
                break;
            case MacroStepKind.Unindent:
                RemoveIndentation(area);
                break;
            case MacroStepKind.FindNext:
            case MacroStepKind.FindPrevious:
            case MacroStepKind.FindAsTyped:
                ReplayFind(area, step);
                break;
            default:
                if (CommandsByStep.TryGetValue(StepKey(step), out var command))
                {
                    command.Execute(null, area);
                    if (command == EditingCommands.Delete)
                    {
                        ApplicationCommands.Delete.Execute(null, area);
                    }
                }

                break;
        }

        SettleCaretColumn(area);
    }

    private static void SettleCaretColumn(TextArea area) => _ = area.Caret.VisualColumn;

    private static void ReplayText(TextArea area, MacroStep step)
    {
        var text = step.Text;
        if (step.Commits is { } commits)
        {
            var offset = 0;
            foreach (var length in commits)
            {
                area.PerformTextInput(text.Substring(offset, length));
                offset += length;
            }
        }
        else if (text.AsSpan().IndexOfAny('\r', '\n') >= 0)
        {
            area.Selection.ReplaceSelectionWithText(
                text.ReplaceLineEndings(TextUtilities.GetNewLineFromDocument(area.Document, area.Caret.Line)));
        }
        else
        {
            var elements = StringInfo.GetTextElementEnumerator(text);
            while (elements.MoveNext())
            {
                area.PerformTextInput(elements.GetTextElement());
            }
        }
    }

    private static void ReplayTab(TextArea area)
    {
        var document = area.Document;
        using (document.RunUpdate())
        {
            if (area.Selection.IsMultiline)
            {
                var (first, last) = SelectedLines(area);
                for (var line = first; ; line = line.NextLine)
                {
                    document.Replace(line.Offset, 0, area.Options.IndentationString,
                        OffsetChangeMappingType.KeepAnchorBeforeInsertion);
                    if (line == last)
                    {
                        break;
                    }
                }
            }
            else
            {
                area.Selection.ReplaceSelectionWithText(area.Options.GetIndentationString(area.Caret.Column));
            }
        }

        area.Caret.BringCaretToView();
    }

    private static void RemoveIndentation(TextArea area)
    {
        var document = area.Document;
        using (document.RunUpdate())
        {
            var (first, last) = SelectedLines(area);
            var firstNumber = first.LineNumber;
            for (var number = last.LineNumber; number >= firstNumber; number--)
            {
                var offset = document.GetLineByNumber(number).Offset;
                var indent = TextUtilities.GetSingleIndentationSegment(document, offset, area.Options.IndentationSize);
                if (indent.Length > 0
                    && area.ReadOnlySectionProvider.GetDeletableSegments(indent).FirstOrDefault() is { Length: > 0 } deletable)
                {
                    document.Remove(deletable.Offset, deletable.Length);
                }
            }
        }

        area.Caret.BringCaretToView();
    }

    private static (DocumentLine First, DocumentLine Last) SelectedLines(TextArea area)
    {
        var document = area.Document;
        if (area.Selection.IsEmpty)
        {
            var current = document.GetLineByNumber(area.Caret.Line);
            return (current, current);
        }

        var segment = area.Selection.SurroundingSegment;
        var first = document.GetLineByOffset(segment.Offset);
        var last = document.GetLineByOffset(segment.EndOffset);
        return (first, first != last && last.Offset == segment.EndOffset ? last.PreviousLine : last);
    }

    private void ReplayFind(TextArea area, MacroStep step)
    {
        var match = _boundDocument?.FindMatch(step, area.Caret.Offset, area.Selection.Length);
        if (step.Kind == MacroStepKind.FindAsTyped)
        {
            area.ClearSelection();
        }

        if (match is not { } found)
        {
            return;
        }

        var end = found.Offset + found.Length;
        area.Caret.Offset = end;
        area.Selection = Selection.Create(area, found.Offset, end);
        area.Caret.BringCaretToView();
    }
}
