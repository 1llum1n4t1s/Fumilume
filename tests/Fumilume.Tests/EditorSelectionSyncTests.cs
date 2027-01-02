using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using AvaloniaEdit.Editing;
using Fumilume.Services;
using Fumilume.ViewModels;
using static Fumilume.Tests.MainWindowTestKit;

namespace Fumilume.Tests;

[Collection(HeadlessAppCollection.Name)]
public sealed class EditorSelectionSyncTests(HeadlessAppFixture fixture)
{
    private static TextEditor Editor(WindowScope scope) => scope.Window.FindControl<TextEditor>("Editor")!;

    private static DocumentViewModel NewDocument(WindowScope scope, string text)
    {
        scope.ViewModel.NewDocumentCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        var document = scope.ViewModel.SelectedDocument!;
        Editor(scope).Document.Text = text;
        Dispatcher.UIThread.RunJobs();
        return document;
    }

    private static void Show(WindowScope scope, WorkspaceTabViewModel tab)
    {
        scope.ViewModel.SelectedTab = tab;
        Dispatcher.UIThread.RunJobs();
    }

    private static void Run(WindowScope scope, EditorCommandId command)
    {
        scope.ViewModel.RunEditorCommandCommand.Execute(command);
        Dispatcher.UIThread.RunJobs();
    }

    [Theory]
    [InlineData(0, 4, 3, 7)]
    [InlineData(5, 4, 3, 4)]
    [InlineData(5, 4, 3, 5)]
    [InlineData(0, 4, 0, 2)]
    [InlineData(5, 0, 0, 6)]
    public void SwitchingTabsKeepsCaretAndSelection(int sourceCaret, int start, int length, int caret)
        => fixture.Run(() =>
    {
        if (length == 0) start = caret;
        using var scope = new WindowScope();
        var source = NewDocument(scope, "source text");
        var target = NewDocument(scope, "abc def ghi");
        if (length > 0)
        {
            Editor(scope).TextArea.Selection = caret == start
                ? Selection.Create(Editor(scope).TextArea, start + length, start)
                : Selection.Create(Editor(scope).TextArea, start, start + length);
        }
        Editor(scope).CaretOffset = caret;
        Show(scope, source);
        Editor(scope).CaretOffset = sourceCaret;

        foreach (var other in new WorkspaceTabViewModel?[] { null, source })
        {
            if (other is null)
            {
                scope.ViewModel.OpenSettingsCommand.Execute(null);
                Dispatcher.UIThread.RunJobs();
            }
            else
            {
                Show(scope, other);
            }

            Show(scope, target);

            var editor = Editor(scope);
            Assert.Equal(caret, editor.CaretOffset);
            Assert.Equal(caret, target.CaretIndex);
            Assert.Equal(length, editor.SelectionLength);
            Assert.Equal(length, target.SelectionLength);
            if (length > 0) Assert.Equal(start, editor.SelectionStart);
        }

        Run(scope, EditorCommandId.ToUpper);
        Assert.Equal(
            length == 0 ? "abc def ghi" : "abc def ghi"[..start] + "abc def ghi".Substring(start, length).ToUpperInvariant()
                + "abc def ghi"[(start + length)..],
            target.Text);
    });

    [Fact]
    public void SelectionSetBeforeTheTabIsShownIsRestored() => fixture.Run(() =>
    {
        using var scope = new WindowScope();
        var target = NewDocument(scope, "abc\ndef\n");
        NewDocument(scope, "other");
        target.CaretIndex = 5;
        target.SelectionStart = 4;
        target.SelectionLength = 3;

        Show(scope, target);

        Assert.Equal(5, Editor(scope).CaretOffset);
        Assert.Equal("def", Editor(scope).SelectedText);
    });

    [Fact]
    public void JumpOnTheShownDocumentKeepsTheCaretInsideTheSelectedLine() => fixture.Run(() =>
    {
        using var scope = new WindowScope();
        var document = NewDocument(scope, "abc\ndefgh\n");

        document.CaretIndex = 6;
        document.SelectionStart = 4;
        document.SelectionLength = 5;
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(6, Editor(scope).CaretOffset);
        Assert.Equal("defgh", Editor(scope).SelectedText);
    });

    private static (DocumentViewModel Document, TextEditor Editor) Rectangle(
        WindowScope scope, string text, int startColumn = 0, int endColumn = 2, int lines = 3)
    {
        var document = NewDocument(scope, text);
        var editor = Editor(scope);
        editor.TextArea.Selection = new RectangleSelection(
            editor.TextArea,
            new AvaloniaEdit.TextViewPosition(1, startColumn + 1, startColumn),
            new AvaloniaEdit.TextViewPosition(lines, endColumn + 1, endColumn));
        var bottom = editor.Document.GetLineByNumber(lines);
        editor.CaretOffset = bottom.Offset + Math.Min(endColumn, bottom.Length);
        Dispatcher.UIThread.RunJobs();
        return (document, editor);
    }

    [Fact]
    public void RectangleTransformChangesOnlyTheRectangle() => fixture.Run(() =>
    {
        using var scope = new WindowScope();
        var (document, editor) = Rectangle(scope, "aaaa\nbbbb\ncccc");
        Assert.Equal(3, document.RectangleLines?.Count);
        NewDocument(scope, "x");
        Assert.Equal(3, document.RectangleLines?.Count);
        Show(scope, document);
        Assert.Equal(3, document.RectangleLines?.Count);
        Assert.IsType<RectangleSelection>(editor.TextArea.Selection);

        Run(scope, EditorCommandId.ToUpper);

        Assert.Equal("AAaa\nBBbb\nCCcc", document.Text);
        Assert.Equal(0, editor.SelectionLength);
        document.EditorDocument.UndoStack.Undo();
        Assert.Equal("aaaa\nbbbb\ncccc", document.Text);
    });

    [Theory]
    [InlineData("aaaa\nbbbb\ncccc", 1, 3)]
    [InlineData("aaaa\nb\ncccc", 2, 3)]
    [InlineData("aaaa\nbbbb\ncccc", 2, 2)]
    [InlineData("a\tz\nbbbbbbbb\ncccccccc", 5, 6)]
    public void RectangleInsertMatchesAvaloniaEdit(string text, int startColumn, int endColumn) => fixture.Run(() =>
    {
        using var scope = new WindowScope();
        var (expected, editor) = Rectangle(scope, text, startColumn, endColumn);
        editor.TextArea.Selection.ReplaceSelectionWithText("XY");
        Dispatcher.UIThread.RunJobs();
        var (actual, _) = Rectangle(scope, text, startColumn, endColumn);

        actual.InsertText("XY");

        Assert.Equal(expected.Text, actual.Text);
    });

    [Fact]
    public void FailedDecodeLeavesEveryRectangleLineUntouched() => fixture.Run(() =>
    {
        using var scope = new WindowScope();
        var (document, _) = Rectangle(scope, "YQ==\n????\nYg==", 0, 4);

        Run(scope, EditorCommandId.Base64Decode);

        Assert.Equal("YQ==\n????\nYg==", document.Text);
    });

    [Theory]
    [InlineData(Key.Escape)]
    [InlineData(Key.Enter)]
    public void PaletteReturnsFocusToTheContent(Key key) => fixture.Run(() =>
    {
        using var scope = new WindowScope();
        Assert.True(Editor(scope).TextArea.Focus());
        Dispatcher.UIThread.RunJobs();

        foreach (var open in new Action[]
                 {
                     () => { },
                     () => scope.ViewModel.OpenSettingsCommand.Execute(null),
                 })
        {
            open();
            Dispatcher.UIThread.RunJobs();
            var before = scope.Window.FocusManager!.GetFocusedElement();
            scope.ViewModel.OpenCommandPaletteCommand.Execute(null);
            Dispatcher.UIThread.RunJobs();
            var input = scope.Window.FindControl<TextBox>("CommandPaletteInput")!;
            Assert.True(input.IsFocused);
            if (key == Key.Enter)
            {
                scope.ViewModel.CommandPaletteQuery = "ブックマークをすべて外す";
                if (scope.ViewModel.SelectedPaletteCommand is null) scope.ViewModel.CommandPaletteQuery = "サイドパネル";
            }

            input.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Source = input, Key = key });
            Dispatcher.UIThread.RunJobs();

            var focused = scope.Window.FocusManager!.GetFocusedElement();
            Assert.True(focused is Control, $"before={before} tab={scope.ViewModel.SelectedTab} open={scope.ViewModel.IsCommandPaletteOpen} command={scope.ViewModel.SelectedPaletteCommand?.Title}");
            var after = (Control)focused!;
            Assert.True(after.IsEffectivelyVisible);
            if (before is Control { IsEffectivelyVisible: true } visible) Assert.Same(visible, after);
        }
    });

    [Fact]
    public void PaletteReturnsFocusToTheMarkdownPreview() => fixture.Run(() =>
    {
        using var scope = new WindowScope();
        NewDocument(scope, "# title");
        scope.ViewModel.SelectedDocument!.IsMarkdownPreview = true;
        Dispatcher.UIThread.RunJobs();
        scope.ViewModel.OpenCommandPaletteCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        var input = scope.Window.FindControl<TextBox>("CommandPaletteInput")!;
        Assert.True(input.IsFocused);

        input.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Source = input, Key = Key.Escape });
        Dispatcher.UIThread.RunJobs();

        Assert.IsType<Fumilume.Views.MarkdownPreview>(scope.Window.FocusManager!.GetFocusedElement());
    });

    [Fact]
    public void PaletteGoToLineKeepsFocusInTheDialog() => fixture.Run(() =>
    {
        using var scope = new WindowScope();
        NewDocument(scope, "a\nb");
        Editor(scope).Focus();
        scope.ViewModel.OpenCommandPaletteCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        scope.ViewModel.CommandPaletteQuery = EditorCommandCatalog.TitleOf(EditorCommandId.GoToLine);
        var input = scope.Window.FindControl<TextBox>("CommandPaletteInput")!;

        input.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Source = input, Key = Key.Enter });
        Dispatcher.UIThread.RunJobs();

        var dialog = Assert.Single(scope.Window.OwnedWindows);
        Assert.Contains(dialog.GetVisualDescendants().OfType<TextBox>(), box => box.IsFocused);
        dialog.Close();
        Dispatcher.UIThread.RunJobs();
    });

    [Fact]
    public void RevealingKeepsTheVirtualColumnOfARectangle() => fixture.Run(() =>
    {
        using var scope = new WindowScope(900, 600);
        var document = NewDocument(scope, "cdefgh\nij");
        var area = Editor(scope).TextArea;
        Editor(scope).CaretOffset = 6;
        Dispatcher.UIThread.RunJobs();
        RectangleSelection.BoxSelectDownByLine.Execute(null, area);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(6, area.Caret.VisualColumn);

        document.RequestReveal();
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(6, area.Caret.VisualColumn);
        Assert.IsType<RectangleSelection>(area.Selection);
    });

    [Fact]
    public void RedoingARectangleMacroRestoresTheCaretAfterTheLaterSteps() => fixture.Run(() =>
    {
        using var scope = new WindowScope(900, 600);
        var (document, editor) = Rectangle(scope, "abc\ndef\nghi", 0, 1);
        var model = scope.ViewModel;
        model.ToggleMacroRecordingCommand.Execute(null);
        model.RecordMacroStep(new MacroStep { Kind = MacroStepKind.InsertText, Text = "Q" });
        model.RecordMacroStep(new MacroStep { Kind = MacroStepKind.MoveCaret, Motion = MacroMotion.DocumentEnd });
        model.RecordMacroStep(new MacroStep { Kind = MacroStepKind.InsertText, Text = "END" });
        model.ToggleMacroRecordingCommand.Execute(null);
        model.RunMacroCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        var after = (document.Text, document.CaretIndex, editor.CaretOffset, editor.SelectionLength);

        model.UndoCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        model.RedoCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();

        Assert.EndsWith("END", after.Text, StringComparison.Ordinal);
        Assert.Equal(after, (document.Text, document.CaretIndex, editor.CaretOffset, editor.SelectionLength));
    });

    public static TheoryData<string, string, bool> RectangleReloads()
    {
        var data = new TheoryData<string, string, bool>();
        foreach (var via in new[] { "manual", "external" })
            foreach (var where in new[] { "edit", "preview", "tab" })
                foreach (var shrunk in new[] { false, true })
                    data.Add(via, where, shrunk);
        return data;
    }

    [Theory]
    [MemberData(nameof(RectangleReloads))]
    public void ReloadingChangedTextKeepsTheRectangleOrOnlyTheCaret(string via, string where, bool shrunk)
        => fixture.Run(() =>
    {
        using var storage = new TemporaryStorage();
        using var scope = new WindowScope(900, 600);
        var model = scope.ViewModel;
        var path = Path.Combine(storage.Path, "a.md");
        File.WriteAllText(path, "abcdef\nghijkl\nmnopqr");
        MainWindowE2ETestHelper.Pump(model.OpenPathsAsync([path]));
        Dispatcher.UIThread.RunJobs();
        var document = model.SelectedDocument!;
        var editor = Editor(scope);
        editor.TextArea.Selection = new RectangleSelection(
            editor.TextArea, new AvaloniaEdit.TextViewPosition(1, 2, 1), new AvaloniaEdit.TextViewPosition(3, 4, 3));
        editor.TextArea.Caret.Position = new AvaloniaEdit.TextViewPosition(3, 4, 3);
        Dispatcher.UIThread.RunJobs();

        void Reload()
        {
            File.WriteAllText(path, shrunk ? "abc" : "abcdef\nghijkl\nmnopqr\nadded");
            MainWindowE2ETestHelper.Pump(via == "manual"
                ? model.ReloadCommand.ExecuteAsync(null)
                : model.ProcessExternalFileChangeAsync(path));
            Dispatcher.UIThread.RunJobs();
        }

        if (where == "preview") model.TogglePreviewCommand.Execute(null);
        if (where == "tab")
        {
            NewDocument(scope, "other");
            if (via == "manual")
            {
                model.SelectedTab = document;
                Dispatcher.UIThread.RunJobs();
            }
        }

        Reload();
        if (where == "preview") model.TogglePreviewCommand.Execute(null);
        model.SelectedTab = document;
        Dispatcher.UIThread.RunJobs();

        var selection = Assert.IsType<RectangleSelection>(editor.TextArea.Selection);
        Assert.Equal(shrunk ? ("bc", 1, 1) : ("bc\nhi\nno", 1, 3),
            (selection.GetText().ReplaceLineEndings("\n"), selection.StartPosition.Line, selection.EndPosition.Line));
    });

    private static string LongText(int lines)
        => string.Join('\n', Enumerable.Range(1, lines).Select(line => $"line {line} " + new string('x', 300)));

    private static Avalonia.Vector Scroll(WindowScope scope) => Editor(scope).TextArea.TextView.ScrollOffset;

    private static void ScrollTo(WindowScope scope, double x, double y)
    {
        scope.Window.UpdateLayout();
        Editor(scope).GetVisualDescendants().OfType<ScrollViewer>().First().Offset = new Avalonia.Vector(x, y);
        Editor(scope).UpdateLayout();
        Dispatcher.UIThread.RunJobs();
    }

    [Theory]
    [InlineData("tab")]
    [InlineData("settings")]
    [InlineData("markdown")]
    [InlineData("reload")]
    public void ReturningToADocumentKeepsItsScrollPosition(string route) => fixture.Run(() =>
    {
        using var scope = new WindowScope(900, 600);
        var other = NewDocument(scope, "other");
        var document = NewDocument(scope, LongText(400));
        ScrollTo(scope, 150, 2000);
        var before = Scroll(scope);
        Assert.Equal(new Avalonia.Vector(150, 2000), before);

        if (route == "tab") Show(scope, other);
        else if (route == "settings") scope.ViewModel.OpenSettingsCommand.Execute(null);
        else if (route == "markdown") document.IsMarkdownPreview = true;
        else
        {
            var caret = document.CaretIndex;
            document.Load(Path.Combine(scope.StoragePath, "a.txt"), new Fumilume.Models.TextDocumentContent(
                document.Text + "\nadded", document.Encoding, document.NewLine));
            document.CaretIndex = caret;
        }
        Dispatcher.UIThread.RunJobs();
        if (route == "markdown") document.IsMarkdownPreview = false;
        else if (route != "reload") Show(scope, document);
        Dispatcher.UIThread.RunJobs();
        Editor(scope).UpdateLayout();

        Assert.Equal(before, Scroll(scope));
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MovingToTheCurrentLineBringsItIntoView(bool whileAway) => fixture.Run(() =>
    {
        using var scope = new WindowScope(900, 600);
        var other = NewDocument(scope, "other");
        var document = NewDocument(scope, LongText(400));
        document.GoToLine(200);
        Dispatcher.UIThread.RunJobs();
        ScrollTo(scope, 0, 0);
        if (whileAway) Show(scope, other);

        document.GoToLine(200);
        Dispatcher.UIThread.RunJobs();
        if (whileAway) Show(scope, document);
        Editor(scope).UpdateLayout();

        Assert.True(Scroll(scope).Y > 1000, Scroll(scope).ToString());
    });

    [Theory]
    [InlineData("reload")]
    [InlineData("macro")]
    [InlineData("tab")]
    public void BackwardSelectionKeepsItsDirection(string route) => fixture.Run(() =>
    {
        using var scope = new WindowScope();
        var other = NewDocument(scope, "other");
        var document = NewDocument(scope, "abc def ghi");
        var editor = Editor(scope);
        editor.TextArea.Selection = Selection.Create(editor.TextArea, 7, 4);
        editor.CaretOffset = 4;
        Dispatcher.UIThread.RunJobs();

        if (route == "reload")
        {
            document.Load(Path.Combine(scope.StoragePath, "a.txt"), new Fumilume.Models.TextDocumentContent(
                document.Text + "!", document.Encoding, document.NewLine));
            document.SelectionStart = 4;
            document.SelectionLength = 3;
            document.CaretIndex = 4;
        }
        else if (route == "macro")
        {
            scope.ViewModel.RunSavedMacroCommand.Execute(new KeyboardMacro
            {
                Name = "select",
                Steps =
                [
                    new MacroStep { Kind = MacroStepKind.MoveCaret, Motion = MacroMotion.CharacterLeft, ExtendSelection = true },
                    new MacroStep { Kind = MacroStepKind.MoveCaret, Motion = MacroMotion.CharacterRight, ExtendSelection = true },
                ],
            });
        }
        else
        {
            Show(scope, other);
            Show(scope, document);
        }
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(4, editor.CaretOffset);
        Assert.Equal(4, editor.SelectionStart);
        Assert.Equal(3, editor.SelectionLength);
        editor.TextArea.Selection = editor.TextArea.Selection.StartSelectionOrSetEndpoint(
            editor.TextArea.Selection.StartPosition, new AvaloniaEdit.TextViewPosition(editor.Document.GetLocation(3)));
        Assert.Equal(3, editor.SelectionStart);
        Assert.Equal(4, editor.SelectionLength);
    });

    [Fact]
    public void ALargeRectangleIsEditedInOneStep()
    {
        var output = TestContext.Current.TestOutputHelper!;
        fixture.Run(() =>
    {
        const int Lines = 2000;
        using var scope = new WindowScope();
        var source = string.Join('\n', Enumerable.Repeat("aaaa", Lines));
        var (document, editor) = Rectangle(scope, source, lines: Lines);
        document.Bookmarks.Toggle(1000);
        var changes = 0;
        editor.Document.Changed += (_, _) => changes++;
        var watch = System.Diagnostics.Stopwatch.StartNew();

        Run(scope, EditorCommandId.ToUpper);

        output.WriteLine($"transform {watch.ElapsedMilliseconds} ms");
        Assert.Equal(1, changes);
        Assert.Equal(string.Join('\n', Enumerable.Repeat("AAaa", Lines)), document.Text);
        Assert.Equal([1000], document.Bookmarks.Lines);
        watch.Restart();
        document.EditorDocument.UndoStack.Undo();
        Dispatcher.UIThread.RunJobs();
        output.WriteLine($"undo {watch.ElapsedMilliseconds} ms");
        Assert.Equal(source, document.Text);
        document.EditorDocument.UndoStack.Redo();
        Assert.StartsWith("AAaa\nAAaa", document.Text, StringComparison.Ordinal);
        Assert.Equal([1000], document.Bookmarks.Lines);

        var (inserted, _) = Rectangle(scope, source, lines: Lines);
        watch.Restart();
        inserted.InsertText("XY");
        Dispatcher.UIThread.RunJobs();
        output.WriteLine($"insert {watch.ElapsedMilliseconds} ms");
        Assert.Equal(string.Join('\n', Enumerable.Repeat("XYaa", Lines)), inserted.Text);

        var (deleted, _) = Rectangle(scope, source, lines: Lines);
        watch.Restart();
        deleted.TransformSelection(_ => string.Empty);
        Dispatcher.UIThread.RunJobs();
        output.WriteLine($"delete {watch.ElapsedMilliseconds} ms");
        Assert.Equal(string.Join('\n', Enumerable.Repeat("aa", Lines)), deleted.Text);
    });
    }

    [Fact]
    public void OpeningSettingsFromThePaletteForTheFirstTimeFocusesTheSearchBox() => fixture.Run(() =>
    {
        using var scope = new WindowScope();
        Assert.True(Editor(scope).TextArea.Focus());
        scope.ViewModel.OpenCommandPaletteCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        scope.ViewModel.CommandPaletteQuery = "設定を開く";
        var input = scope.Window.FindControl<TextBox>("CommandPaletteInput")!;

        input.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Source = input, Key = Key.Enter });
        Dispatcher.UIThread.RunJobs();

        Assert.True(scope.ViewModel.IsSettingsSelected);
        var focused = Assert.IsType<TextBox>(scope.Window.FocusManager!.GetFocusedElement());
        Assert.Equal("SettingsSearchBox", focused.Name);
    });
}
