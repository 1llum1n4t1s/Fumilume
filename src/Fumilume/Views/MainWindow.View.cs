using Avalonia;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using AvaloniaEdit.Editing;
using AvaloniaEdit.Rendering;
using AvaloniaEdit.Search;
using Fumilume.ViewModels;

namespace Fumilume.Views;

public sealed partial class MainWindow
{
    private const double StillClickDistance = 2;
    private const double CaretBorder = 5;
    private const int MaximumRebuiltRectangleRows = 1000;

    private static readonly HashSet<RoutedCommand> CommandsKeepingView =
    [
        ApplicationCommands.Copy,
        ApplicationCommands.SelectAll,
        ApplicationCommands.Find,
        ApplicationCommands.Replace,
        AvaloniaEditCommands.ToggleOverstrike,
        SearchCommands.FindNext,
        SearchCommands.FindPrevious,
        SearchCommands.ReplaceNext,
        SearchCommands.ReplaceAll,
        SearchCommands.CloseSearchPanel,
    ];

    private EditorPlace? _shownPlace;
    private bool _hasMoved = true;
    private bool _viewUpdateQueued;
    private CutOffPress? _cutOffPress;

    private sealed record CutOffPress(Point Point, Vector Scroll, Selection Selection, TextViewPosition Caret, bool PicksWords);

    private void InstallView()
    {
        var area = _editor.TextArea;
        area.TextView.SizeChanged += (_, args) =>
        {
            if (args.WidthChanged && _editor.WordWrap && _boundDocument is { Place: null } document)
            {
                document.Place = _shownPlace;
            }

            QueueViewUpdate();
        };
        area.TextView.LayoutUpdated += (_, _) => RememberShownPlace();
        area.TextView.ScrollOffsetChanged += (_, _) => _hasMoved = true;
        _editor.TextChanged += (_, _) => _hasMoved = true;
        _editor.PropertyChanged += (_, args) =>
        {
            if (args.Property == IsVisibleProperty && !_editor.IsVisible
                && ReferenceEquals(_boundDocument, _viewModel.SelectedDocument))
            {
                KeepView();
            }
        };
        area.TextEntered += (_, _) => _boundDocument?.RequestReveal();
        area.AddHandler(RoutedCommand.ExecutedEvent, (_, args) =>
        {
            if (args.Handled && args.Command is RoutedCommand command && !CommandsKeepingView.Contains(command)
                && !IsInSearchPanel(args.Source))
            {
                _boundDocument?.RequestReveal();
            }
        }, RoutingStrategies.Bubble, handledEventsToo: true);
        area.AddHandler(PointerPressedEvent, OnEditorPressed, RoutingStrategies.Bubble, handledEventsToo: true);
        area.AddHandler(PointerMovedEvent, OnEditorPointerMoving, RoutingStrategies.Tunnel);
        area.AddHandler(PointerReleasedEvent, OnEditorReleasing, RoutingStrategies.Tunnel);
        area.AddHandler(PointerReleasedEvent, OnEditorReleased, RoutingStrategies.Bubble, handledEventsToo: true);
        _editor.AddHandler(PointerWheelChangedEvent, (_, _) => _boundDocument?.ForgetShrunk(), RoutingStrategies.Tunnel, handledEventsToo: true);
        _editor.AddHandler(PointerPressedEvent, (_, _) => _boundDocument?.ForgetShrunk(), RoutingStrategies.Tunnel, handledEventsToo: true);
        _editor.AddHandler(KeyDownEvent, (_, _) => _boundDocument?.ForgetShrunk(), RoutingStrategies.Tunnel, handledEventsToo: true);
        _editor.AddHandler(PointerMovedEvent, (_, args) =>
        {
            if (args.GetCurrentPoint(_editor).Properties.IsLeftButtonPressed)
            {
                _boundDocument?.ForgetShrunk();
            }
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        InstallSearchMoves();
    }

    private bool IsInSearchPanel(object? source)
        => source is Visual visual && (ReferenceEquals(visual, _searchPanel) || _searchPanel.IsVisualAncestorOf(visual));

    private bool IsEditorLaidOut
        => _editor.IsEffectivelyVisible && _editor.TextArea.TextView is { Document: not null, Bounds.Height: > 0 };

    private bool IsWrappedForItsWidth
        => _editor.TextArea.TextView is var view && Math.Abs(((IScrollable)view).Viewport.Width - view.Bounds.Width) < 1;

    private void KeepView()
    {
        if (_boundDocument is not { Place: null } document)
        {
            return;
        }

        RememberShownPlace();
        document.Place = (_shownPlace ?? new EditorPlace(1, 0, 0, 0, false)) with { CaretWasVisible = IsCaretVisible() };
        QueueViewUpdate();
    }

    private void KeepPlace()
    {
        if (_boundDocument is not { } document)
        {
            return;
        }

        KeepView();
        document.Rectangle = _editor.TextArea.Selection is RectangleSelection shape
            ? new(CornerOf(shape.StartPosition), CornerOf(shape.EndPosition), shape)
            : null;
    }

    private RectangleCorner CornerOf(TextViewPosition position)
        => new(_editor.Document.GetOffset(position.Location), position.VisualColumn, position.IsAtEndOfLine);

    private int RowsOf(RectanglePlace rectangle)
        => Math.Abs(_editor.Document.GetLineByOffset(rectangle.End.Offset).LineNumber
            - _editor.Document.GetLineByOffset(rectangle.Start.Offset).LineNumber) + 1;

    private TextViewPosition PositionOf(RectangleCorner corner)
    {
        var line = _editor.Document.GetLineByOffset(corner.Offset);
        var column = corner.Offset - line.Offset;
        var visual = _editor.TextArea.TextView.GetOrConstructVisualLine(line).GetVisualColumn(column);
        return new TextViewPosition(line.LineNumber, column + 1,
            column == line.Length ? Math.Max(visual, corner.VisualColumn) : visual)
        {
            IsAtEndOfLine = corner.IsAtEndOfLine,
        };
    }

    private void OnBoundDocumentLeaving()
    {
        KeepPlace();
        var syncing = _syncingCaret;
        _syncingCaret = true;
        _editor.TextArea.ClearSelection();
        _syncingCaret = syncing;
    }

    private void ShowSelection()
    {
        if (_boundDocument is not { } document)
        {
            return;
        }

        if (document.Rectangle is { Shape: null } tall && RowsOf(tall) > MaximumRebuiltRectangleRows)
        {
            document.Rectangle = null;
            document.SelectionLength = 0;
        }

        if (document.Rectangle is not { } rectangle)
        {
            RestoreSelectionFromDocument();
            RestoreCaretFromDocument();
            return;
        }

        document.Rectangle = null;
        var area = _editor.TextArea;
        var syncing = _syncingCaret;
        _syncingCaret = true;
        try
        {
            var end = PositionOf(rectangle.End);
            area.Caret.Position = end;
            area.Selection = rectangle.Shape ?? new RectangleSelection(area, PositionOf(rectangle.Start), end);
            PushSelectionToDocument();
        }
        finally
        {
            _syncingCaret = syncing;
        }
    }

    private void RememberShownPlace()
    {
        if (!_hasMoved || _boundDocument is not { Place: null } || !IsEditorLaidOut || !IsWrappedForItsWidth)
        {
            return;
        }

        _hasMoved = false;
        var view = _editor.TextArea.TextView;
        var y = view.ScrollOffset.Y;
        var line = view.GetDocumentLineByVisualTop(y);
        var visual = view.GetOrConstructVisualLine(line);
        var row = visual.GetTextLineByVisualYPosition(y);
        var (top, height) = RowOf(visual, row);
        _shownPlace = new EditorPlace(
            line.LineNumber,
            visual.GetRelativeOffset(visual.GetTextLineVisualStartColumn(row)),
            (y - top) / height,
            view.ScrollOffset.X,
            false);
    }

    private static (double Top, double Height) RowOf(VisualLine line, Avalonia.Media.TextFormatting.TextLine row)
    {
        var top = line.GetTextLineVisualYPosition(row, VisualYPosition.LineTop);
        return (top, line.GetTextLineVisualYPosition(row, VisualYPosition.LineBottom) - top);
    }

    private Vector OffsetOf(EditorPlace place)
    {
        var view = _editor.TextArea.TextView;
        var offset = _boundDocument!.OffsetOfTop(place);
        var line = view.Document.GetLineByOffset(offset);
        var visual = view.GetOrConstructVisualLine(line);
        var row = visual.GetTextLine(visual.GetVisualColumn(offset - line.Offset));
        var (top, height) = RowOf(visual, row);
        var isLast = line.NextLine is null && ReferenceEquals(row, visual.TextLines[^1]);
        return new Vector(place.Horizontal, top + (isLast || place.Rows < 1 ? place.Rows * height : 0));
    }

    private void QueueViewUpdate()
    {
        if (!_viewUpdateQueued)
        {
            _viewUpdateQueued = true;
            Dispatcher.UIThread.Post(UpdateView, DispatcherPriority.Background);
        }
    }

    private void UpdateView()
    {
        _viewUpdateQueued = false;
        if (_boundDocument is not { } document || (document.Place is null && !document.IsRevealPending))
        {
            return;
        }

        _editor.UpdateLayout();
        if (!IsEditorLaidOut)
        {
            return;
        }

        if (document.Place is { } place)
        {
            MoveView(() => OffsetOf(place));
            document.Place = null;
            _shownPlace = place;
            _hasMoved = place.Line > _editor.Document.LineCount;
            if (place.CaretWasVisible)
            {
                MoveView(() => OffsetShowingCaret(centered: false));
            }
        }

        if (document.IsRevealPending)
        {
            document.IsRevealPending = false;
            MoveView(() => OffsetShowingCaret(centered: true));
        }
    }

    private void MoveView(Func<Vector> target)
    {
        var view = _editor.TextArea.TextView;
        var rowsOnScreen = (int)(view.Bounds.Height / view.DefaultLineHeight) + 2;
        for (var attempt = 0; attempt < rowsOnScreen; attempt++)
        {
            var before = view.ScrollOffset;
            var wanted = target();
            if (wanted.NearlyEquals(before))
            {
                return;
            }

            view.MakeVisible(new Rect((Point)wanted, view.Bounds.Size));
            _editor.UpdateLayout();
            if (view.ScrollOffset.NearlyEquals(before))
            {
                return;
            }
        }
    }

    private bool IsCaretVisible()
    {
        var view = _editor.TextArea.TextView;
        if (!IsEditorLaidOut)
        {
            return false;
        }

        var line = _editor.TextArea.Caret.Line;
        var top = view.ScrollOffset.Y;
        if (view.GetVisualTopByDocumentLine(line) > top + view.Bounds.Height
            || (line < view.Document.LineCount && view.GetVisualTopByDocumentLine(line + 1) <= top))
        {
            return false;
        }

        return OffsetShowingCaret(centered: false).NearlyEquals(view.ScrollOffset);
    }

    private Vector OffsetShowingCaret(bool centered)
    {
        const double tolerance = 0.5;
        var view = _editor.TextArea.TextView;
        var caret = _editor.TextArea.Caret.CalculateCaretRectangle();
        var (left, top) = (view.ScrollOffset.X, view.ScrollOffset.Y);
        var (width, height) = (view.Bounds.Width, Math.Max(view.Bounds.Height, caret.Height));
        var margin = Math.Min(width / 4, 48);
        if (!_editor.WordWrap)
        {
            left = caret.Left < left - tolerance ? caret.Left - margin
                : caret.Right > left + width + tolerance ? caret.Right + margin - width
                : left;
        }

        var above = caret.Top < top - tolerance;
        if (above || caret.Bottom > top + height + tolerance)
        {
            top = centered ? caret.Center.Y - height / 2 : above ? caret.Top : caret.Bottom - height;
        }

        return new Vector(Math.Max(0, left), Math.Max(0, top));
    }

    private void OnEditorPressed(object? sender, PointerPressedEventArgs args)
    {
        _cutOffPress = null;
        var area = _editor.TextArea;
        var view = area.TextView;
        var mayDragSelection = args.ClickCount == 1 && !args.KeyModifiers.HasFlag(KeyModifiers.Shift) && !area.Selection.IsEmpty;
        if (mayDragSelection || !args.GetCurrentPoint(view).Properties.IsLeftButtonPressed
            || !ReferenceEquals(args.Pointer.Captured, area))
        {
            return;
        }

        var shown = new Rect((Point)view.ScrollOffset, view.Bounds.Size);
        var caret = area.Caret.CalculateCaretRectangle().Inflate(CaretBorder);
        if (caret.Top < shown.Top && shown.Top > 0 || caret.Bottom > shown.Bottom
            || caret.Left < shown.Left && shown.Left > 0 || caret.Right > shown.Right)
        {
            _cutOffPress = new(args.GetPosition(view), view.ScrollOffset, area.Selection, area.Caret.Position,
                args.ClickCount > 1);
        }
    }

    private void ForgetPressWhenMoved(PointerEventArgs args)
    {
        var view = _editor.TextArea.TextView;
        if (_cutOffPress is { } press
            && (press.Scroll != view.ScrollOffset
                || Point.Distance(press.Point, args.GetPosition(view)) > StillClickDistance))
        {
            _cutOffPress = null;
        }
    }

    private void OnEditorPointerMoving(object? sender, PointerEventArgs args)
    {
        ForgetPressWhenMoved(args);
        args.Handled |= _cutOffPress is not null;
    }

    private void OnEditorReleasing(object? sender, PointerReleasedEventArgs args) => ForgetPressWhenMoved(args);

    private void OnEditorReleased(object? sender, PointerReleasedEventArgs args)
    {
        if (_cutOffPress is not { } press)
        {
            return;
        }

        _cutOffPress = null;
        var area = _editor.TextArea;
        if (area.Selection.IsEmpty && area.Caret.Position == press.Caret)
        {
            return;
        }

        area.Selection = area.Selection is RectangleSelection && press.Selection is not RectangleSelection
            ? new RectangleSelection(area, press.Caret, press.Caret)
            : press.Selection;
        if (press.PicksWords && !press.Selection.IsEmpty)
        {
            area.Caret.Offset = press.Selection.SurroundingSegment.EndOffset;
        }
        else
        {
            area.Caret.Position = press.Caret;
        }

        area.TextView.MakeVisible(new Rect((Point)press.Scroll, area.TextView.Bounds.Size));
        area.Caret.BringCaretToView(CaretBorder);
    }

    private void InstallSearchMoves()
    {
        var bindings = _editor.TextArea.DefaultInputHandler.NestedInputHandlers
            .OfType<TextAreaInputHandler>()
            .Select(handler => handler.CommandBindings)
            .Append(_searchPanel.CommandBindings);
        (RoutedCommand Command, Action Search)[] searches =
        [
            (SearchCommands.FindNext, () => _searchPanel.FindNext()),
            (SearchCommands.FindPrevious, _searchPanel.FindPrevious),
            (SearchCommands.ReplaceNext, _searchPanel.ReplaceNext),
        ];
        foreach (var commands in bindings)
        {
            foreach (var (command, search) in searches)
            {
                if (commands.FirstOrDefault(binding => binding.Command == command) is { } original)
                {
                    commands.Remove(original);
                    commands.Add(new RoutedCommandBinding(
                        command,
                        (_, args) =>
                        {
                            MoveBySearch(search);
                            args.Handled = true;
                        },
                        (_, args) => args.CanExecute = args.Handled = _searchPanel.IsOpened));
                }
            }
        }

        _searchPanel.SearchOptionsChanged += (_, _) =>
        {
            var before = Look();
            Dispatcher.UIThread.Post(() => RevealIfMoved(before), DispatcherPriority.Send);
        };
        _searchPanel.AddHandler(KeyDownEvent, (_, args) =>
        {
            if (args.Key == Key.Enter && args.Source is Visual source
                && source.FindAncestorOfType<Avalonia.Controls.TextBox>(includeSelf: true) is not null)
            {
                MoveBySearch(args.KeyModifiers.HasFlag(KeyModifiers.Shift)
                    ? _searchPanel.FindPrevious
                    : () => _searchPanel.FindNext());
                args.Handled = true;
            }
        }, RoutingStrategies.Tunnel);
    }

    private (DocumentViewModel?, int, Vector) Look()
        => (_boundDocument, _editor.CaretOffset, _editor.TextArea.TextView.ScrollOffset);

    private void MoveBySearch(Action search)
    {
        var before = Look();
        search();
        RevealIfMoved(before);
    }

    private void RevealIfMoved((DocumentViewModel?, int, Vector) before)
    {
        if (Look() != before)
        {
            _boundDocument?.RequestReveal();
        }
    }
}
