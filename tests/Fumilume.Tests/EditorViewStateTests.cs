using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using AvaloniaEdit.Editing;
using AvaloniaEdit.Search;
using Fumilume.Services;
using Fumilume.ViewModels;
using Fumilume.Views;
using static Fumilume.Tests.MainWindowE2ETestHelper;

namespace Fumilume.Tests;

[Collection(HeadlessAppCollection.Name)]
public sealed class EditorViewStateTests(HeadlessAppFixture fixture)
{
    private static void Settle(Scope scope)
    {
        Dispatcher.UIThread.RunJobs();
        scope.Window.UpdateLayout();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick(1);
        Dispatcher.UIThread.RunJobs();
    }

    private static TextEditor Editor(Scope scope) => scope.Window.FindControl<TextEditor>("Editor")!;

    private static ScrollViewer Viewer(Scope scope) => Editor(scope).GetVisualDescendants().OfType<ScrollViewer>().First();

    private static SearchPanel Panel(Scope scope)
        => (SearchPanel)typeof(MainWindow)
            .GetField("_searchPanel", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(scope.Window)!;

    private static DocumentViewModel Open(Scope scope, string name, string text)
    {
        var path = Path.Combine(scope.Path, name);
        File.WriteAllText(path, text);
        Pump(scope.Model.OpenPathsAsync([path]));
        Settle(scope);
        return scope.Model.SelectedDocument!;
    }

    private static void ScrollTo(Scope scope, double y)
    {
        Settle(scope);
        Viewer(scope).Offset = new Vector(0, y);
        Settle(scope);
    }

    private static void Press(Scope scope, Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        scope.Window.KeyPress(key, modifiers, physical, null);
        scope.Window.KeyRelease(key, modifiers, physical, null);
        Settle(scope);
    }

    private static string Numbered(int count, string tail = "")
        => string.Join('\n', Enumerable.Range(1, count).Select(number => $"line {number} abcdef{tail}"));

    private static string TopLine(Scope scope)
    {
        var view = Editor(scope).TextArea.TextView;
        var line = view.GetDocumentLineByVisualTop(view.ScrollOffset.Y);
        return view.Document.GetText(line);
    }

    private static void SelectRectangle(Scope scope, int firstLine, int lastLine)
    {
        var area = Editor(scope).TextArea;
        area.Selection = new RectangleSelection(area, new TextViewPosition(firstLine, 3, 2), new TextViewPosition(lastLine, 6, 5));
        area.Caret.Position = new TextViewPosition(lastLine, 6, 5);
        Settle(scope);
    }

    private static (bool Rectangle, int First, int Last) Selected(Scope scope)
    {
        var selection = Editor(scope).TextArea.Selection;
        return selection is RectangleSelection
            ? (true, selection.StartPosition.Line, selection.EndPosition.Line)
            : (false, 0, 0);
    }

    private static void Reload(Scope scope, DocumentViewModel document, string text, bool external = false)
    {
        SettleOutsideChanges(scope.Window);
        File.WriteAllText(document.FilePath!, text);
        Pump(external
            ? scope.Model.ProcessExternalFileChangeAsync(document.FilePath!)
            : scope.Model.ReloadCommand.ExecuteAsync(null));
        Settle(scope);
    }

    [Fact]
    public void ReloadingWithTheRectangleOffScreenKeepsTheScreenAndMovesTheRectangle() => fixture.Run(() =>
    {
        using var scope = new Scope();
        var document = Open(scope, "a.txt", Numbered(400));
        SelectRectangle(scope, 3, 5);
        ScrollTo(scope, 4000);
        var top = TopLine(scope);

        Reload(scope, document, "inserted\n" + Numbered(400));

        Assert.Equal((top, (true, 4, 6)), (TopLine(scope), Selected(scope)));
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReloadingTwiceWhileAwayKeepsTheRectangleAndTheScreen(bool shorterBelow) => fixture.Run(() =>
    {
        using var scope = new Scope();
        var document = Open(scope, "a.txt", Numbered(200));
        SelectRectangle(scope, 3, 5);
        ScrollTo(scope, 2000);
        var top = TopLine(scope);
        Open(scope, "b.txt", "b");

        Reload(scope, document, "one\n" + Numbered(200), external: true);
        Reload(scope, document, "one\ntwo\n" + Numbered(shorterBelow ? 190 : 200), external: true);
        scope.Model.SelectedTab = document;
        Settle(scope);

        Assert.Equal((top, (true, 5, 7)), (TopLine(scope), Selected(scope)));
    });

    [Fact]
    public void ShorteningTheEndKeepsTheScreenWhenTheCaretIsThere() => fixture.Run(() =>
    {
        using var scope = new Scope();
        var document = Open(scope, "a.txt", Numbered(100));
        Editor(scope).CaretOffset = document.EditorDocument.TextLength;
        ScrollTo(scope, 500);
        var top = TopLine(scope);

        Reload(scope, document, Numbered(80));

        Assert.Equal(top, TopLine(scope));
    });

    [Theory]
    [InlineData(0)]
    [InlineData(10)]
    public void AnExternalRewriteReadHalfwayReturnsTheCaret(int halfway) => fixture.Run(() =>
    {
        using var scope = new Scope();
        var document = OpenAtLine40(scope);

        Rewrite(scope, document, halfway == 0 ? "" : Numbered(halfway));
        Rewrite(scope, document, Numbered(100, " changed"));

        Assert.Equal(40, Editor(scope).TextArea.Caret.Line);
    });

    [Theory]
    [InlineData(1, 4, 0, "")]
    [InlineData(11, 4, 10, "")]
    [InlineData(40, 6, 39, "lin")]
    [InlineData(100, 6, 20, "")]
    public void AHalfwayReadKeepsTheLineAndColumn(int line, int column, int lines, string tail) => fixture.Run(() =>
    {
        using var scope = new Scope();
        var document = Open(scope, "a.txt", Numbered(100));
        SettleOutsideChanges(scope.Window);
        Editor(scope).CaretOffset = document.EditorDocument.GetLineByNumber(line).Offset + column;
        Settle(scope);

        Rewrite(scope, document, lines == 0 ? "" : Numbered(lines) + '\n' + tail);
        Rewrite(scope, document, Numbered(100));

        Assert.Equal((line, column + 1), (Editor(scope).TextArea.Caret.Line, Editor(scope).TextArea.Caret.Column));
    });

    [Fact]
    public void AHalfwayReadKeepsBookmarksAndTheSelection() => fixture.Run(() =>
    {
        using var scope = new Scope();
        var document = OpenAtLine40(scope);
        document.Bookmarks.Restore([5, 60]);
        var start = document.EditorDocument.GetLineByNumber(40).Offset;
        Editor(scope).Select(start, 20);
        Settle(scope);

        Rewrite(scope, document, "");
        Rewrite(scope, document, Numbered(100));

        Assert.Equal([5, 60], document.Bookmarks.Lines);
        Assert.Equal((start, 20), (Editor(scope).SelectionStart, Editor(scope).SelectionLength));
    });

    [Fact]
    public void RemovingTheTopThenAppendingKeepsTheCaretOnItsLine() => fixture.Run(() =>
    {
        using var scope = new Scope();
        var document = Open(scope, "a.txt", Numbered(100));
        SettleOutsideChanges(scope.Window);
        Editor(scope).CaretOffset = document.EditorDocument.GetLineByNumber(95).Offset;
        Settle(scope);
        var lines = Numbered(100).Split('\n');
        var trimmed = string.Join('\n', lines.Skip(20));

        Rewrite(scope, document, trimmed);
        Rewrite(scope, document, trimmed + '\n' + Numbered(30, " more"));

        Assert.Equal(75, Editor(scope).TextArea.Caret.Line);
    });

    [Fact]
    public void ScrollingAfterAShrinkIsNotUndone() => fixture.Run(() =>
    {
        using var scope = new Scope();
        var document = Open(scope, "a.txt", Numbered(400));
        SettleOutsideChanges(scope.Window);

        Rewrite(scope, document, Numbered(399));
        var view = Editor(scope).TextArea.TextView;
        var before = TopLine(scope);
        view.RaiseEvent(new PointerWheelEventArgs(
            view,
            new Avalonia.Input.Pointer(Avalonia.Input.Pointer.GetNextFreeId(), PointerType.Mouse, isPrimary: true),
            scope.Window,
            view.TranslatePoint(new Point(50, 50), scope.Window)!.Value,
            timestamp: 0,
            new PointerPointProperties(),
            KeyModifiers.None,
            new Vector(0, -40))
        {
            RoutedEvent = InputElement.PointerWheelChangedEvent,
        });
        Settle(scope);
        var scrolled = TopLine(scope);
        Assert.NotEqual(before, scrolled);
        Rewrite(scope, document, Numbered(401));

        Assert.Equal(scrolled, TopLine(scope));
        Assert.Null(document.Place);
    });

    [Fact]
    public void ScrollingWhileDraggingAcrossAShrinkIsNotUndone() => fixture.Run(() =>
    {
        using var scope = new Scope();
        var document = Open(scope, "a.txt", Numbered(400));
        SettleOutsideChanges(scope.Window);

        Rewrite(scope, document, Numbered(399));
        var view = Editor(scope).TextArea.TextView;
        view.RaiseEvent(new PointerEventArgs(
            InputElement.PointerMovedEvent,
            view,
            new Avalonia.Input.Pointer(Avalonia.Input.Pointer.GetNextFreeId(), PointerType.Mouse, isPrimary: true),
            scope.Window,
            view.TranslatePoint(new Point(50, 50), scope.Window)!.Value,
            timestamp: 0,
            new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.Other),
            KeyModifiers.None));
        var before = TopLine(scope);
        ((Avalonia.Controls.Primitives.ILogicalScrollable)view).Offset = new Vector(0, view.DefaultLineHeight * 100);
        Settle(scope);
        var scrolled = TopLine(scope);
        Assert.NotEqual(before, scrolled);
        Rewrite(scope, document, Numbered(401));

        Assert.Equal(scrolled, TopLine(scope));
    });

    [Fact]
    public void ACaretMovedAfterAShrinkStaysWhereItWasPut() => fixture.Run(() =>
    {
        using var scope = new Scope();
        var document = OpenAtLine40(scope);

        Rewrite(scope, document, Numbered(10));
        Editor(scope).CaretOffset = document.EditorDocument.GetLineByNumber(3).Offset;
        Settle(scope);
        Rewrite(scope, document, Numbered(100, " changed"));

        Assert.Equal(3, Editor(scope).TextArea.Caret.Line);
    });

    [Fact]
    public void AShrinkThatLastsIsNotUndoneByLaterGrowth() => fixture.Run(() =>
    {
        using var scope = new Scope();
        var document = OpenAtLine40(scope);
        document.ShrinkRestoreWindow = TimeSpan.Zero;

        Rewrite(scope, document, Numbered(10));
        Rewrite(scope, document, Numbered(100, " changed"));

        Assert.True(Editor(scope).TextArea.Caret.Line <= 11);
    });

    private static DocumentViewModel OpenAtLine40(Scope scope)
    {
        var document = Open(scope, "a.txt", Numbered(100));
        SettleOutsideChanges(scope.Window);
        Editor(scope).CaretOffset = document.EditorDocument.GetLineByNumber(40).Offset;
        Settle(scope);
        return document;
    }

    private static void Rewrite(Scope scope, DocumentViewModel document, string text)
    {
        File.WriteAllText(document.FilePath!, text);
        Pump(scope.Model.ProcessExternalFileChangeAsync(document.FilePath!));
        Settle(scope);
    }

    [Fact]
    public void ReloadingWithATallRectangleKeepsOnlyTheCaret() => fixture.Run(() =>
    {
        using var scope = new Scope();
        var document = Open(scope, "a.txt", Numbered(1010));
        SelectRectangle(scope, 1, 1005);

        Reload(scope, document, Numbered(1010, " changed"));

        Assert.Equal((false, 0, 1005), (Selected(scope).Rectangle, Editor(scope).SelectionLength, Editor(scope).TextArea.Caret.Line));
    });

    [Theory]
    [InlineData(1000, true)]
    [InlineData(1001, false)]
    public void ARectangleIsRebuiltUpToAThousandLines(int lines, bool kept) => fixture.Run(() =>
    {
        using var scope = new Scope();
        var document = Open(scope, "a.txt", Numbered(1010));
        SelectRectangle(scope, 1, lines);

        Assert.True(document.ReplaceWholeDocument(Numbered(1010, " changed")));
        Settle(scope);

        Assert.Equal(kept, Selected(scope).Rectangle);
        document.EditorDocument.UndoStack.Undo();
        Settle(scope);
        Assert.Equal((true, 1, lines), Selected(scope));
    });

    [Fact]
    public void ReplacingTheLastMatchWithALongTextShowsTheCaret() => fixture.Run(() =>
    {
        using var scope = new Scope();
        Open(scope, "a.txt", "needle\n" + Numbered(30));
        var panel = Panel(scope);
        panel.IsReplaceMode = true;
        panel.Open();
        panel.SearchPattern = "needle";
        panel.ReplacePattern = new string('z', 500);
        Settle(scope);
        Editor(scope).TextArea.Focus();

        Press(scope, Key.R, PhysicalKey.R, RawInputModifiers.Alt);

        var area = Editor(scope).TextArea;
        var caret = area.Caret.CalculateCaretRectangle();
        Assert.True(caret.Right <= area.TextView.ScrollOffset.X + area.TextView.Bounds.Width + 0.5, caret.ToString());
        Assert.True(caret.Left >= area.TextView.ScrollOffset.X - 0.5, caret.ToString());
    });

    [Theory]
    [InlineData("f3")]
    [InlineData("reopen")]
    [InlineData("replaceAll")]
    public void SearchActionsThatMoveNothingLeaveTheScreen(string action) => fixture.Run(() =>
    {
        using var scope = new Scope();
        Open(scope, "a.txt", Numbered(400));
        var panel = Panel(scope);
        panel.IsReplaceMode = true;
        panel.Open();
        panel.SearchPattern = action == "f3" ? "nothing" : "LINE 1 ";
        panel.ReplacePattern = "x";
        Settle(scope);
        if (action == "reopen") panel.MatchCase = true;
        ScrollTo(scope, 2000);
        var shown = Viewer(scope).Offset;

        if (action == "f3")
        {
            Editor(scope).TextArea.Focus();
            Press(scope, Key.F3, PhysicalKey.F3);
        }
        else if (action == "reopen")
        {
            Editor(scope).TextArea.Focus();
            Press(scope, Key.F, PhysicalKey.F, RawInputModifiers.Control);
            Assert.Equal("PART_searchTextBox", (scope.Window.FocusManager!.GetFocusedElement() as Control)?.Name);
        }
        else
        {
            var all = panel.GetVisualDescendants().OfType<Button>()
                .First(button => ReferenceEquals(button.Command, SearchCommands.ReplaceAll));
            Assert.True(all.Focus());
            Press(scope, Key.Enter, PhysicalKey.Enter);
        }

        Assert.Equal(shown, Viewer(scope).Offset);
    });

    [Fact]
    public void AMacroThatFindsNothingLeavesTheScreen() => fixture.Run(() =>
    {
        using var scope = new Scope();
        Open(scope, "a.txt", Numbered(400));
        ScrollTo(scope, 2000);

        Pump(scope.Model.RunSavedMacroCommand.ExecuteAsync(new KeyboardMacro
        {
            Name = "find",
            Steps = [new MacroStep { Kind = MacroStepKind.FindNext, Text = "nothing" }],
        }));
        Settle(scope);

        Assert.Equal(2000, Viewer(scope).Offset.Y);
    });

    [Theory]
    [InlineData("width", false)]
    [InlineData("width", true)]
    [InlineData("font", false)]
    [InlineData("font", true)]
    [InlineData("wrap", false)]
    [InlineData("wrap", true)]
    public void ChangingTheLayoutInsideTheLastLongLineKeepsTheScreenFilled(string change, bool hidden) => fixture.Run(() =>
    {
        using var scope = new Scope();
        scope.Window.Width = 900;
        scope.Model.Options.WordWrap = true;
        var other = Open(scope, "b.txt", "b");
        var document = Open(scope, "a.txt", Numbered(20) + "\n" + new string('x', 8_000));
        var view = Editor(scope).TextArea.TextView;
        ScrollTo(scope, 100_000);
        ScrollTo(scope, Viewer(scope).Offset.Y - 600);
        int FirstCharacter()
        {
            var line = view.GetDocumentLineByVisualTop(view.ScrollOffset.Y);
            var visual = view.GetOrConstructVisualLine(line);
            var row = visual.GetTextLineByVisualYPosition(view.ScrollOffset.Y);
            return line.Offset + visual.GetRelativeOffset(visual.GetTextLineVisualStartColumn(row));
        }

        var first = FirstCharacter();
        if (hidden)
        {
            scope.Model.SelectedTab = other;
            Settle(scope);
        }

        if (change == "width") scope.Window.Width = 1600;
        if (change == "font") scope.Model.Options.EditorFontSize = 9;
        if (change == "wrap")
        {
            scope.Model.Options.WordWrap = false;
            Settle(scope);
            scope.Model.Options.WordWrap = true;
        }

        Settle(scope);
        scope.Model.SelectedTab = document;
        Settle(scope);

        Assert.True(view.DocumentHeight - view.ScrollOffset.Y > view.DefaultLineHeight,
            $"{view.ScrollOffset.Y} {view.DocumentHeight}");
        var charactersPerRow = (int)(view.Bounds.Width / view.WideSpaceWidth);
        Assert.InRange(FirstCharacter(), first - charactersPerRow * 2, first + charactersPerRow * 2);
    });

    [Fact]
    public void MovingPastLongWrappedLinesAlwaysShowsTheCaret() => fixture.Run(() =>
    {
        using var scope = new Scope();
        scope.Model.Options.WordWrap = true;
        var document = Open(scope, "a.txt", string.Join('\n', Enumerable.Range(1, 120)
            .Select(number => number % 6 == 0 ? new string('x', 2000 + number * 30) : $"line {number}")));
        var editor = Editor(scope);
        void Shows(string action)
        {
            Settle(scope);
            var area = editor.TextArea;
            var caret = area.Caret.CalculateCaretRectangle();
            var offset = area.TextView.ScrollOffset;
            Assert.True(caret.Top >= offset.Y - 0.5 && caret.Bottom <= offset.Y + area.TextView.Bounds.Height + 0.5,
                $"{action} {caret} {offset}");
        }

        foreach (var (width, height) in new[] { (900, 600), (640, 420), (1200, 700) })
        {
            scope.Window.Width = width;
            scope.Window.Height = height;
            Settle(scope);
            foreach (var target in new[] { 100, 25, 61 })
            {
                ScrollTo(scope, 0);
                scope.Dialogs.LineNumber = target;
                Pump(scope.Model.RunEditorCommandCommand.ExecuteAsync(EditorCommandId.GoToLine));
                Shows($"goto {width} {target}");
            }

            editor.TextArea.Focus();
            editor.TextArea.PerformTextInput("z");
            ScrollTo(scope, 0);
            Press(scope, Key.Z, PhysicalKey.Z, RawInputModifiers.Control);
            Shows($"undo {width}");
            ScrollTo(scope, 0);
            Press(scope, Key.End, PhysicalKey.End, RawInputModifiers.Control);
            Shows($"end {width}");
            for (var turn = 0; turn < 3; turn++)
            {
                ScrollTo(scope, Viewer(scope).Offset.Y / 2);
                Press(scope, Key.PageUp, PhysicalKey.PageUp);
                Shows($"pageUp {width} {turn}");
            }
        }
    });

    [Theory]
    [InlineData("a.csv", "column")]
    [InlineData("a.csv", "above")]
    public void ChangingAPreviewedDocumentKeepsItsTopLine(string name, string change) => fixture.Run(() =>
    {
        using var scope = new Scope();
        var text = string.Join('\n', Enumerable.Range(1, 400).Select(number
            => $"row{number},value"));
        var document = Open(scope, name, text);
        var other = Open(scope, "other.txt", "other");
        scope.Model.SelectedTab = document;
        ScrollTo(scope, Editor(scope).TextArea.TextView.GetVisualTopByDocumentLine(230));
        var top = TopLine(scope);
        document.TogglePreview();
        Settle(scope);

        if (change == "column")
        {
            foreach (var line in Enumerable.Range(1, 400).Reverse())
            {
                document.EditorDocument.Insert(document.EditorDocument.GetLineByNumber(line).EndOffset, ",added");
            }

            Settle(scope);
        }
        else
        {
            document.EditorDocument.Insert(0, string.Concat(Enumerable.Repeat("new\n", 20)));
            Settle(scope);
        }

        scope.Model.SelectedTab = other;
        Settle(scope);
        scope.Model.SelectedTab = document;
        Settle(scope);
        document.TogglePreview();
        Settle(scope);

        Assert.StartsWith(top[..top.IndexOf(',')] + ",", TopLine(scope));
    });

    [Fact]
    public void MovingTheCaretOfAHiddenDocumentDropsItsRectangle() => fixture.Run(() =>
    {
        using var scope = new Scope();
        var document = Open(scope, "a.txt", Numbered(400));
        SelectRectangle(scope, 3, 5);
        Open(scope, "other.txt", "other");

        document.GoToLine(200);
        scope.Model.SelectedTab = document;
        Settle(scope);

        Assert.Equal((false, 200), (Selected(scope).Rectangle, Editor(scope).TextArea.Caret.Line));
    });

    [Theory]
    [InlineData(0, 400, 1)]
    [InlineData(50, 200, 51)]
    public void AppendingFromOutsideKeepsTheCaretOnItsLine(int lines, int appended, int expected) => fixture.Run(() =>
    {
        using var scope = new Scope();
        var before = lines == 0 ? string.Empty : Numbered(lines) + "\n";
        var document = Open(scope, "a.log", before);
        document.CaretIndex = document.EditorDocument.TextLength;
        Settle(scope);

        Reload(scope, document, before + Numbered(appended) + "\n", external: true);

        Assert.Equal(expected, Editor(scope).TextArea.Caret.Line);
    });

    [Fact]
    public void AppendingWhileScrolledToTheBottomKeepsTheTopLine() => fixture.Run(() =>
    {
        using var scope = new Scope();
        var document = Open(scope, "a.log", Numbered(400) + "\n");
        ScrollTo(scope, Editor(scope).TextArea.TextView.GetVisualTopByDocumentLine(390));
        var top = TopLine(scope);

        Reload(scope, document, Numbered(400) + "\n" + Numbered(200, " appended") + "\n", external: true);

        Assert.Equal(top, TopLine(scope));
    });

    [Theory]
    [InlineData("sort", true)]
    [InlineData("sort", false)]
    [InlineData("reload", false)]
    public void ReorderingTheLinesKeepsTheLineNumbers(string change, bool preview) => fixture.Run(() =>
    {
        using var scope = new Scope();
        var text = string.Join('\n', Enumerable.Range(100, 300).Select(number => $"row{number},value"));
        var document = Open(scope, "a.csv", text);
        ScrollTo(scope, Editor(scope).TextArea.TextView.GetVisualTopByDocumentLine(150));
        Editor(scope).TextArea.Caret.Position = new TextViewPosition(155, 4);
        Settle(scope);
        var top = Editor(scope).TextArea.TextView.ScrollOffset.Y;
        if (preview)
        {
            document.TogglePreview();
            Settle(scope);
        }

        if (change == "sort")
        {
            var preparing = document.PrepareCsvSortAsync(document.Text, 0, true, false, default);
            Pump(preparing);
            Assert.True(document.TryApplyPreparedCsvEdit(preparing.Result!));
            Settle(scope);
        }
        else
        {
            Reload(scope, document, string.Join('\n', text.Split('\n').Reverse()));
        }

        if (preview)
        {
            document.TogglePreview();
            Settle(scope);
        }

        void AssertKept()
        {
            var caret = Editor(scope).TextArea.Caret;
            Assert.Equal((155, 4, top), (caret.Line, caret.Column, Editor(scope).TextArea.TextView.ScrollOffset.Y));
            Assert.Equal(Editor(scope).CaretOffset, document.CaretIndex);
        }

        AssertKept();
        document.EditorDocument.UndoStack.Undo();
        Settle(scope);
        Assert.Equal(155, Editor(scope).TextArea.Caret.Line);
        document.EditorDocument.UndoStack.Redo();
        Settle(scope);
        AssertKept();
    });

    [Fact]
    public void TheTopOfTheScreenStaysWhenRowsArriveThere() => fixture.Run(() =>
    {
        using var scope = new Scope();
        var failures = new List<string>();
        var number = 0;
        var rows = string.Join('\n', Enumerable.Range(100, 300).Select(value => $"row{value},value"));
        var added = string.Join('\n', Enumerable.Range(1, 60).Select(value => $"new{value},value"));

        double Y() => Editor(scope).TextArea.TextView.ScrollOffset.Y;

        double Show(DocumentViewModel document, int line)
        {
            ScrollTo(scope, Editor(scope).TextArea.TextView.GetVisualTopByDocumentLine(line));
            if (document.EditorDocument.LineCount > line + 5)
            {
                Editor(scope).TextArea.Caret.Position = new TextViewPosition(line + 5, 2);
                Settle(scope);
            }

            return Y();
        }

        foreach (var (line, change, preview) in
            from line in new[] { 1, 150 }
            from change in new[] { "insert", "paste", "delete", "sort", "emptyPaste" }
            from preview in new[] { false, true }
            where line == 1 || change != "emptyPaste"
            select (line, change, preview))
        {
            var document = Open(scope, $"{number++}.csv", change == "emptyPaste" ? "" : rows);
            var shown = Show(document, line);

            void During(Action action)
            {
                if (preview)
                {
                    document.TogglePreview();
                    Settle(scope);
                }

                action();
                Settle(scope);
                if (preview)
                {
                    document.TogglePreview();
                    Settle(scope);
                }
            }

            void Check(string stage)
            {
                if (Y() != shown) failures.Add($"{line} {change} preview={preview} {stage}: {shown} -> {Y()}");
            }

            During(() =>
            {
                var preparing = change switch
                {
                    "insert" => document.PrepareCsvStructureEditAsync(document.Text, CsvTableOperation.InsertRows, line - 1, 3, default),
                    "delete" => document.PrepareCsvStructureEditAsync(document.Text, CsvTableOperation.DeleteRows, line - 1, 3, default),
                    "sort" => document.PrepareCsvSortAsync(document.Text, 0, true, false, default),
                    _ => document.PrepareCsvPasteAsync(document.Text, line - 1, 0, added, default),
                };
                Pump(preparing);
                Assert.True(document.TryApplyPreparedCsvEdit(preparing.Result!));
            });
            Check("apply");
            During(document.EditorDocument.UndoStack.Undo);
            Check("undo");
            shown = Show(document, line);
            During(document.EditorDocument.UndoStack.Redo);
            Check("redo");
        }

        foreach (var (line, external) in
            from line in new[] { 1, 150 }
            from external in new[] { false, true }
            select (line, external))
        {
            var document = Open(scope, $"{number++}.csv", rows);
            Show(document, line);
            var top = TopLine(scope);

            Reload(scope, document, "a,1\nb,2\nc,3\n" + rows, external);

            var expected = line == 1 ? "a,1" : top;
            if (TopLine(scope) != expected) failures.Add($"{line} reload external={external}: {expected} -> {TopLine(scope)}");
        }

        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    });

    [Fact]
    public void BringingDeletedRowsBackInThePreviewKeepsTheTopLine() => fixture.Run(() =>
    {
        using var scope = new Scope();
        var failures = new List<string>();
        var number = 0;
        var rows = string.Join('\n', Enumerable.Range(100, 300).Select(value => $"row{value},value"));

        foreach (var (line, first, count, external) in new[]
        {
            (150, 100, 50, false), (150, 120, 60, false), (150, 150, 50, false), (280, 250, 50, false), (280, 201, 100, true),
        })
        {
            var document = Open(scope, $"{number++}.csv", rows);
            ScrollTo(scope, Editor(scope).TextArea.TextView.GetVisualTopByDocumentLine(line));
            var shown = Viewer(scope).Offset.Y;
            document.TogglePreview();
            Settle(scope);
            var preparing = document.PrepareCsvStructureEditAsync(
                document.Text, CsvTableOperation.DeleteRows, first - 1, count, default);
            Pump(preparing);
            Assert.True(document.TryApplyPreparedCsvEdit(preparing.Result!));
            Settle(scope);
            if (external)
            {
                Pump(scope.Model.SaveCommand.ExecuteAsync(null));
                Reload(scope, document, rows, external: true);
            }
            else
            {
                document.EditorDocument.UndoStack.Undo();
            }

            Settle(scope);
            document.TogglePreview();
            Settle(scope);

            if (Viewer(scope).Offset.Y != shown)
            {
                failures.Add($"{line} delete {first}+{count} external={external}: {shown} -> {Viewer(scope).Offset.Y}");
            }
        }

        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    });

    [Fact]
    public void AMacroOnAPreviewedTableDoesNotMoveToTheCaret() => fixture.Run(() =>
    {
        using var scope = new Scope();
        var document = Open(scope, "a.csv", string.Join('\n', Enumerable.Range(1, 400).Select(value => $"row{value},value")));
        ScrollTo(scope, 2000);
        var top = TopLine(scope);
        document.CaretIndex = document.EditorDocument.TextLength;
        Settle(scope);
        ScrollTo(scope, 2000);
        document.TogglePreview();
        Settle(scope);

        Pump(scope.Model.RunSavedMacroCommand.ExecuteAsync(new KeyboardMacro
        {
            Name = "append",
            Steps = [new MacroStep { Kind = MacroStepKind.Command, Command = EditorCommandId.AppendCsvRow }],
        }));
        Settle(scope);
        Assert.Equal(401, document.EditorDocument.LineCount);
        document.TogglePreview();
        Settle(scope);

        Assert.Equal(top, TopLine(scope));
    });
}
