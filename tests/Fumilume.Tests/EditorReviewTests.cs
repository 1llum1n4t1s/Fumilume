using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using AvaloniaEdit.Editing;
using Fumilume.Models;
using Fumilume.Services;
using Fumilume.ViewModels;
using Fumilume.Views;
using static Fumilume.Tests.MainWindowE2ETestHelper;

namespace Fumilume.Tests;

[Collection(HeadlessAppCollection.Name)]
public sealed class EditorReviewTests(HeadlessAppFixture fixture)
{
    private static void Settle(Scope scope)
    {
        for (var round = 0; round < 3; round++)
        {
            Dispatcher.UIThread.RunJobs();
            scope.Window.UpdateLayout();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick(3);
        }

        Dispatcher.UIThread.RunJobs();
    }

    private static TextEditor Editor(Scope scope) => scope.Window.FindControl<TextEditor>("Editor")!;

    private static DocumentViewModel Open(Scope scope, string name, string text)
    {
        var path = Path.Combine(scope.Path, name);
        File.WriteAllText(path, text);
        Pump(scope.Model.OpenPathsAsync([path]));
        Settle(scope);
        return scope.Model.SelectedDocument!;
    }

    private static void Run(Scope scope, EditorCommandId command)
    {
        Pump(scope.Model.RunEditorCommandCommand.ExecuteAsync(command));
        Settle(scope);
    }

    private static void WaitFor(Func<bool> condition)
    {
        var watch = Stopwatch.StartNew();
        while (!condition() && watch.Elapsed < TimeSpan.FromSeconds(30))
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Yield();
        }

        Assert.True(condition());
    }

    private static GrepResultTabViewModel Search(Scope scope, string text, string pattern = "needle")
    {
        var folder = Directory.CreateDirectory(Path.Combine(scope.Path, Guid.NewGuid().ToString("N"))).FullName;
        File.WriteAllText(Path.Combine(folder, "found.txt"), text);
        scope.Dialogs.Query = new GrepQuery(pattern, folder, "*.txt", true, false, false);
        Pump(scope.Model.GrepCommand.ExecuteAsync(null));
        WaitFor(() => scope.Model.SelectedGrep is { IsSearching: false });
        Settle(scope);
        return scope.Model.SelectedGrep!;
    }

    private static DocumentViewModel Document(string text, string name = "test.txt")
    {
        var document = new DocumentViewModel(name, _ => Task.CompletedTask);
        document.Load(Path.Combine(Path.GetTempPath(), name), new TextDocumentContent(text, document.Encoding, "\n"));
        return document;
    }

    private static void RandomStep(Random random, DocumentViewModel document)
    {
        var editor = document.EditorDocument;
        var offset = random.Next(editor.TextLength + 1);
        var length = random.Next(Math.Min(12, editor.TextLength - offset) + 1);
        string[] pieces = ["a", "\n", "bb\ncc", "", "\n\n", "foo ", "x\n", "\r", "\r\n", "a\r", "\ny"];
        var piece = pieces[random.Next(pieces.Length)];
        document.SelectionStart = offset;
        document.SelectionLength = length;
        document.CaretIndex = offset + length;
        switch (random.Next(14))
        {
            case 13:
                using (editor.RunUpdate())
                {
                    for (var count = random.Next(2, 5); count > 0; count--)
                    {
                        var at = random.Next(editor.TextLength + 1);
                        editor.Replace(at, random.Next(Math.Min(6, editor.TextLength - at) + 1), pieces[random.Next(pieces.Length)]);
                    }
                }

                break;
            case 0: editor.Insert(offset, piece); break;
            case 1: editor.Remove(offset, length); break;
            case 2: editor.Replace(offset, length, piece); break;
            case 3:
                if (document.CaretIndex > 0) editor.Remove(Math.Min(document.CaretIndex, editor.TextLength) - 1, 1);
                break;
            case 4: document.DeleteLines(); break;
            case 5: document.DuplicateLines(); break;
            case 6:
                using (editor.RunUpdate())
                {
                    for (var at = editor.Text.LastIndexOf('a'); at >= 0;
                         at = at == 0 ? -1 : editor.Text.LastIndexOf('a', at - 1))
                    {
                        editor.Replace(at, 1, piece);
                        if (piece.Contains('a')) break;
                    }
                }

                break;
            case 7: document.ReplaceWholeDocument("head\n" + editor.Text.Replace("\n\n", "\n")); break;
            case 8:
                var lines = Enumerable.Range(1, Math.Min(3, editor.LineCount))
                    .Select(number => editor.GetLineByNumber(number))
                    .Select(line => new RectangleLine(line.Offset, Math.Min(1, line.Length), 0))
                    .ToArray();
                document.SetRectangleSelection(() => lines);
                document.InsertText(piece);
                break;
            case 9: document.Bookmarks.Toggle(random.Next(editor.LineCount) + 1); break;
            case 10: document.ReorderSelectedLines(text => string.Join('\n', text.Split('\n').Reverse())); break;
            case 11: document.InsertText(piece); break;
            default: document.TransformSelectedLines(text => "\t" + text); break;
        }
    }

    private static void AssertOrderedMarks(DocumentViewModel document, int seed)
    {
        var previous = 0;
        foreach (var line in document.Bookmarks.Lines)
        {
            Assert.True(line > previous && line <= document.EditorDocument.LineCount,
                $"seed {seed}: {string.Join(',', document.Bookmarks.Lines)}");
            previous = line;
        }
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, 3)]
    [InlineData(3, 4)]
    [InlineData(4, 6)]
    public void AMarkAddedBetweenUndoAndRedoOfSeveralEditsStaysWithItsLine(int added, int expected)
    {
        var document = Document("a\nb\nc\nd");
        var editor = document.EditorDocument;
        using (editor.RunUpdate())
        {
            editor.Insert(5, "\n");
            editor.Insert(1, "\n");
        }

        editor.UndoStack.Undo();
        document.Bookmarks.Toggle(added);
        editor.UndoStack.Redo();

        Assert.Equal([expected], document.Bookmarks.Lines);
        editor.UndoStack.Undo();
        Assert.Equal([added], document.Bookmarks.Lines);
    }

    [Fact]
    public void AMarkSetBeforeUndoStaysOnItsTextAfterAnotherMarkAndRedo()
    {
        var document = Document("a\nb\nc");
        var editor = document.EditorDocument;
        editor.Insert(2, "x\ny\n");
        document.Bookmarks.Toggle(3);
        editor.UndoStack.Undo();
        document.Bookmarks.Toggle(3);
        editor.UndoStack.Redo();

        Assert.Equal([3, 5], document.Bookmarks.Lines);
    }

    private static DocumentViewModel ManyMarkedLines(int marks)
    {
        var document = Document(new string('\n', 100_000));
        document.Bookmarks.Restore(Enumerable.Range(2, marks));
        return document;
    }

    private static long[] AllocationsPerBookmarkUndoStep(int marks)
    {
        const int steps = 200;
        var document = ManyMarkedLines(marks);
        var editor = document.EditorDocument;
        long Measure(Action action)
        {
            var before = GC.GetAllocatedBytesForCurrentThread();
            for (var step = 0; step < steps; step++) action();
            return (GC.GetAllocatedBytesForCurrentThread() - before) / steps;
        }

        return
        [
            Measure(() => editor.Insert(0, "\n")),
            Measure(() => editor.UndoStack.Undo()),
            Measure(() => editor.UndoStack.Redo()),
        ];
    }

    [Fact]
    public void AnUndoStepDoesNotGrowWithTheNumberOfBookmarks()
    {
        AllocationsPerBookmarkUndoStep(100);

        var few = AllocationsPerBookmarkUndoStep(100);
        var many = AllocationsPerBookmarkUndoStep(99_000);

        Assert.All(few.Zip(many), pair => Assert.True(pair.Second - pair.First <= 64,
            $"{string.Join('/', few)} -> {string.Join('/', many)}"));
    }

    [Fact]
    public void UndoingManyLineInsertionsWithManyBookmarksStaysFast()
    {
        var document = ManyMarkedLines(99_000);
        var editor = document.EditorDocument;
        for (var step = 0; step < 1000; step++) editor.Insert(0, "\n");

        var watch = Stopwatch.StartNew();
        while (editor.UndoStack.CanUndo) editor.UndoStack.Undo();

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), watch.Elapsed.ToString());
        Assert.Equal(99_000, document.Bookmarks.Lines.Count);
        Assert.Equal(2, document.Bookmarks.Lines[0]);
    }

    [Fact]
    public void RandomEditSequencesUndoAndRedoToTheSameBookmarks() => fixture.Run(() =>
    {
        for (var seed = 0; seed < 3000; seed++)
        {
            var random = new Random(seed);
            var document = Document("foo a\nb\n\nfoo a\nc");
            document.Bookmarks.Toggle(2);
            document.Bookmarks.Toggle(3);
            document.Bookmarks.Toggle(5);
            for (var step = 0; step < 15; step++)
            {
                RandomStep(random, document);
                AssertOrderedMarks(document, seed);
            }

            var stack = document.EditorDocument.UndoStack;
            var finalText = document.Text;
            var finalMarks = document.Bookmarks.Lines.ToArray();
            (string, string) Snapshot() => (document.Text, string.Join(',', document.Bookmarks.Lines));
            var undone = new List<(string, string)>();
            for (var round = 0; round < 2; round++)
            {
                var index = 0;
                var count = 0;
                while (stack.CanUndo)
                {
                    stack.Undo();
                    var snapshot = Snapshot();
                    AssertOrderedMarks(document, seed);
                    if (round == 0) undone.Add(snapshot);
                    else Assert.True(undone[index] == snapshot, $"seed {seed} undo {index}");
                    index++;
                    count++;
                }

                for (; count > 0; count--)
                {
                    stack.Redo();
                    AssertOrderedMarks(document, seed);
                }

                Assert.Equal(finalText, document.Text);
                Assert.True(finalMarks.SequenceEqual(document.Bookmarks.Lines),
                    $"seed {seed}: {string.Join(',', finalMarks)} / {string.Join(',', document.Bookmarks.Lines)}");
            }
        }
    });

    [Theory]
    [InlineData("aa\nbb\ncc", 3, 0, "x", "2", "2")]
    [InlineData("aa\n\ncc", 3, 0, "x", "2", "2")]
    [InlineData("aa\nbb\ncc", 3, 0, "\n", "2", "3")]
    [InlineData("aa\nbb\ncc", 4, 0, "\n", "2", "2")]
    [InlineData("aa\nbb\ncc", 2, 1, "", "2", "1")]
    [InlineData("aa\nbb\ncc", 3, 3, "", "2", "")]
    [InlineData("aa\nbb\ncc", 3, 3, "", "3", "2")]
    [InlineData("aa\nbb\ncc", 5, 3, "", "3", "")]
    [InlineData("aa\nbb\ncc", 1, 3, "", "2", "1")]
    [InlineData("foo fo\no", 6, 1, "", "2", "1")]
    public void BookmarksFollowOneRule(string text, int offset, int length, string insert, string marked, string expected)
    {
        var document = Document(text);
        static int[] Numbers(string value) => [.. value.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse)];
        foreach (var line in Numbers(marked)) document.Bookmarks.Toggle(line);

        document.EditorDocument.Replace(offset, length, insert);

        Assert.Equal(Numbers(expected), document.Bookmarks.Lines);
        var after = document.Text;
        document.EditorDocument.UndoStack.Undo();
        Assert.Equal(Numbers(marked), document.Bookmarks.Lines);
        document.EditorDocument.UndoStack.Redo();
        Assert.Equal(after, document.Text);
        Assert.Equal(Numbers(expected), document.Bookmarks.Lines);
    }

    [Fact]
    public void ReplaceAllAfterJoiningAMarkedLineDoesNotFail()
    {
        var document = Document("foo fo\no");
        document.Bookmarks.Toggle(2);
        document.EditorDocument.Remove(6, 1);
        using (document.EditorDocument.RunUpdate())
        {
            document.EditorDocument.Replace(4, 3, "bar");
            document.EditorDocument.Replace(0, 3, "bar");
        }

        Assert.Equal("bar bar", document.Text);
        Assert.Equal([1], document.Bookmarks.Lines);
        while (document.EditorDocument.UndoStack.CanUndo) document.EditorDocument.UndoStack.Undo();
        Assert.Equal([2], document.Bookmarks.Lines);
        while (document.EditorDocument.UndoStack.CanRedo) document.EditorDocument.UndoStack.Redo();
        Assert.Equal([1], document.Bookmarks.Lines);
    }

    [Theory]
    [InlineData(EditorCommandId.DeleteLine)]
    [InlineData(EditorCommandId.ToUpper)]
    [InlineData(EditorCommandId.UnindentTab)]
    [InlineData(EditorCommandId.SortLinesAscending)]
    [InlineData(EditorCommandId.MergeLines)]
    [InlineData(EditorCommandId.TrimLineEnds)]
    [InlineData(EditorCommandId.DeleteToLineStart)]
    [InlineData(EditorCommandId.DeleteToLineEnd)]
    [InlineData(EditorCommandId.FormatDocument)]
    public void ACommandThatChangesNothingAddsNoUndoStep(EditorCommandId command) => fixture.Run(() =>
    {
        using var scope = new Scope();
        var document = Open(scope, "a.json", string.Empty);

        Run(scope, command);

        Assert.False(document.CanUndo);
        Assert.False(document.IsModified);
    });

    [Theory]
    [InlineData("OutlineList")]
    [InlineData("BookmarkList")]
    public void OnlyAClickOnAListItemMovesTheCaret(string list) => fixture.Run(() =>
    {
        using var scope = new Scope();
        var document = Open(scope, "a.md", "# one\ntext\n# two\ntext");
        document.Bookmarks.Toggle(1);
        document.Bookmarks.Toggle(3);
        var panel = scope.Model.SidePanel;
        (list == "OutlineList" ? panel.ShowOutlineCommand : panel.ShowBookmarksCommand).Execute(null);
        Pump(Task.Delay(600));
        Settle(scope);
        var items = scope.Window.FindControl<ListBox>(list)!;
        Point Center(Control control)
            => control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), scope.Window)!.Value;
        var second = Center((Control)items.ContainerFromIndex(1)!);
        scope.Window.MouseDown(second, MouseButton.Right);
        scope.Window.MouseUp(second, MouseButton.Right);
        Settle(scope);
        Assert.Equal(1, document.CurrentLine);

        var first = Center((Control)items.ContainerFromIndex(0)!);
        scope.Window.MouseDown(first, MouseButton.Left);
        scope.Window.MouseUp(first, MouseButton.Left);
        Settle(scope);
        document.CaretIndex = document.EditorDocument.TextLength;
        Settle(scope);
        var blank = items.TranslatePoint(new Point(items.Bounds.Width / 2, items.Bounds.Height - 4), scope.Window)!.Value;
        scope.Window.MouseDown(blank, MouseButton.Left);
        scope.Window.MouseUp(blank, MouseButton.Left);
        Settle(scope);

        Assert.Equal(4, document.CurrentLine);
    });

    [Theory]
    [InlineData("insert")]
    [InlineData("upper")]
    [InlineData("delete")]
    public void UndoRestoresTheRectangleSelection(string operation) => fixture.Run(() =>
    {
        using var scope = new Scope();
        var document = Open(scope, "a.txt", "abcd\nefgh\nijkl");
        var area = Editor(scope).TextArea;
        var start = new TextViewPosition(3, 4, 3);
        var end = new TextViewPosition(1, 2, 1);
        area.Caret.Position = end;
        area.Selection = new RectangleSelection(area, start, end);
        Settle(scope);
        Assert.IsType<RectangleSelection>(area.Selection);

        if (operation == "insert") document.InsertText("ZZZ");
        else if (operation == "upper") document.TransformSelection(text => text.ToUpperInvariant());
        else document.TransformSelection(_ => string.Empty);
        Settle(scope);
        var edited = document.Text;
        var caret = area.Caret.Offset;

        for (var round = 0; round < 2; round++)
        {
            document.EditorDocument.UndoStack.Undo();
            Settle(scope);
            var restored = Assert.IsType<RectangleSelection>(area.Selection);
            Assert.Equal((3, 3, 1, 1), (restored.StartPosition.Line, restored.StartPosition.VisualColumn,
                restored.EndPosition.Line, restored.EndPosition.VisualColumn));
            document.EditorDocument.UndoStack.Redo();
            Settle(scope);
            Assert.Equal(edited, document.Text);
            Assert.True(area.Selection.IsEmpty);
            Assert.Equal(caret, area.Caret.Offset);
        }
    });

    [Fact]
    public void AStaleRectangleThatCannotBeReadAgainDoesNothing()
    {
        var document = Document("abcd\nefgh");
        var available = true;
        document.SelectionStart = 1;
        document.SelectionLength = 6;
        document.SetRectangleSelection(() => available ? [new RectangleLine(1, 1, 0)] : null);
        document.EditorDocument.Insert(0, "x");
        available = false;

        Assert.False(document.TransformSelection(text => text.ToUpperInvariant()));
        Assert.False(document.TransformSelection(_ => string.Empty));
        document.InsertText("zz");

        Assert.Equal("xabcd\nefgh", document.Text);
    }

    private static string LongLines()
        => string.Join('\n', Enumerable.Range(1, 400)
            .Select(line => $"line {line} " + string.Concat(Enumerable.Repeat("word ", 60))));

    private static bool CaretIsVisible(Scope scope)
    {
        var view = Editor(scope).TextArea.TextView;
        var position = Editor(scope).TextArea.Caret.Position;
        var top = view.GetVisualPosition(position, AvaloniaEdit.Rendering.VisualYPosition.LineTop).Y - view.ScrollOffset.Y;
        return view.Bounds.Height > 0 && top >= -1 && top < view.Bounds.Height;
    }

    [Theory]
    [InlineData("none")]
    [InlineData("wrap")]
    [InlineData("font")]
    [InlineData("resize")]
    [InlineData("reload")]
    public void AVisibleCaretStaysVisibleAfterReturningToTheTab(string change) => fixture.Run(() =>
    {
        using var scope = new Scope();
        var document = Open(scope, "a.txt", LongLines());
        var editor = Editor(scope);
        editor.CaretOffset = document.EditorDocument.GetLineByNumber(200).Offset;
        editor.ScrollTo(200, 1);
        Settle(scope);
        Assert.True(CaretIsVisible(scope));
        var top = editor.TextArea.TextView.ScrollOffset.Y;
        Open(scope, "b.txt", "short");

        if (change == "wrap") scope.Model.Options.WordWrap = true;
        else if (change == "font") scope.Model.Options.EditorFontSize += 8;
        else if (change == "resize") scope.Window.Height = 300;
        else if (change == "reload") document.Load(document.FilePath!,
            new TextDocumentContent(new string('\n', 50) + LongLines(), document.Encoding, "\n"));
        Settle(scope);
        scope.Model.SelectedTab = document;
        Settle(scope);


        Assert.True(CaretIsVisible(scope), editor.TextArea.TextView.ScrollOffset.ToString());
        if (change == "none") Assert.Equal(top, editor.TextArea.TextView.ScrollOffset.Y, 1.0);
    });

    [Fact]
    public void ADocumentWithoutAScrollMemoShowsItsCaret() => fixture.Run(() =>
    {
        using var scope = new Scope();
        Open(scope, "a.txt", "first");
        var document = new DocumentViewModel("b.txt", _ => Task.CompletedTask);
        document.Load(Path.Combine(scope.Path, "b.txt"), new TextDocumentContent(LongLines(), document.Encoding, "\n"));
        document.CaretIndex = document.EditorDocument.GetLineByNumber(300).Offset;
        scope.Model.Tabs.Add(document);
        document.RequestReveal();

        scope.Model.SelectedTab = document;
        Settle(scope);

        Assert.True(CaretIsVisible(scope));
    });

    [Fact]
    public void AMacroReplayShowsTheCaretAfterItMoves() => fixture.Run(() =>
    {
        using var scope = new Scope();
        var document = Open(scope, "a.txt", LongLines());
        scope.Model.ToggleMacroRecordingCommand.Execute(null);
        scope.Model.RecordMacroStep(new MacroStep { Kind = MacroStepKind.MoveCaret, Motion = MacroMotion.DocumentEnd });
        scope.Model.ToggleMacroRecordingCommand.Execute(null);

        scope.Model.RunMacroCommand.Execute(null);
        Settle(scope);

        Assert.Equal(document.EditorDocument.TextLength, document.CaretIndex);
        Assert.True(CaretIsVisible(scope));
    });

    private static string Focused(Scope scope)
    {
        var focused = scope.Window.FocusManager?.GetFocusedElement() as Control;
        if (focused is null || !focused.IsEffectivelyVisible) return "nowhere";
        if (focused is TextArea) return "editor";
        if (focused is CsvPreview) return "csv";
        if (focused is MarkdownPreview) return "markdown";
        if (focused is TextBox box) return box.Name ?? "textbox";
        if (focused.FindAncestorOfType<ListBox>(includeSelf: true) is { } list) return list.Name ?? "list";
        return focused.Name ?? focused.GetType().Name;
    }

    [Fact]
    public void KeyInputGoesToSomethingVisibleAfterEveryScreenChange() => fixture.Run(() =>
    {
        using var scope = new Scope();
        Settle(scope);
        var seen = new List<(string, string)>();
        void Check(string step)
        {
            Settle(scope);
            seen.Add((step, Focused(scope)));
        }

        Check("start");
        scope.Model.NewDocumentCommand.Execute(null);
        Check("new");
        var markdown = Open(scope, "a.md", "# title");
        Check("open");
        markdown.TogglePreview();
        Check("preview");
        markdown.TogglePreview();
        Check("edit");
        var grep = Search(scope, "needle 1\nneedle 2");
        Check("search");
        Pump(grep.SearchAgainCommand.ExecuteAsync(null));
        WaitFor(() => !grep.IsSearching);
        Check("again");
        Pump(grep.OpenSelectedCommand.ExecuteAsync(null));
        Check("result");
        scope.Model.OpenSettingsCommand.Execute(null);
        Check("settings");
        scope.Model.SelectedTab = markdown;
        Check("back");
        Pump(markdown.CloseTabCommand.ExecuteAsync(null));
        Check("close");

        Assert.Equal(
            [
                ("start", "editor"), ("new", "editor"), ("open", "editor"), ("preview", "markdown"), ("edit", "editor"),
                ("search", "GrepResultList"), ("again", "GrepResultList"), ("result", "editor"),
                ("settings", "SettingsSearchBox"), ("back", "editor"), ("close", "GrepResultList"),
            ],
            seen);
    });

    [Theory]
    [InlineData(KeyModifiers.Control)]
    [InlineData(KeyModifiers.Shift)]
    public void AModifiedEnterOnAResultStaysInTheList(KeyModifiers modifiers) => fixture.Run(() =>
    {
        using var scope = new Scope();
        var grep = Search(scope, "needle 1\nneedle 2");
        var item = (Control)scope.Window.FindControl<ListBox>("GrepResultList")!.ContainerFromIndex(0)!;

        item.RaiseEvent(new KeyEventArgs
        {
            RoutedEvent = InputElement.KeyDownEvent, Source = item, Key = Key.Enter, KeyModifiers = modifiers,
        });
        Pump(Task.Delay(500));
        Settle(scope);

        Assert.NotEqual("nowhere", Focused(scope));
        Assert.Same(grep.Matches[0], grep.SelectedMatch);
    });

    [Fact]
    public void EmptyAndTruncatedResultsKeepTheirState() => fixture.Run(() =>
    {
        using var scope = new Scope();
        var empty = Search(scope, "nothing here");
        var full = Search(scope, string.Join('\n', Enumerable.Repeat("needle", GrepService.MaximumMatches + 10)));
        var results = scope.Window.FindControl<ListBox>("GrepResultList")!;
        results.SelectedIndex = GrepService.MaximumMatches - 1;
        results.ScrollIntoView(results.SelectedIndex);
        Settle(scope);
        var offset = results.GetVisualDescendants().OfType<ScrollViewer>().First().Offset;

        scope.Model.SelectedTab = empty;
        Settle(scope);
        Assert.Null(empty.SelectedMatch);
        Assert.False(empty.OpenSelectedCommand.CanExecute(null));
        scope.Model.SelectedTab = full;
        Settle(scope);

        Assert.Same(full.Matches[^1], full.SelectedMatch);
        Assert.Equal(offset, results.GetVisualDescendants().OfType<ScrollViewer>().First().Offset);
    });

    [Theory]
    [InlineData("a\nb\nc\nd", 4, "x\n", 4)]
    [InlineData("a\nb\nc\nd", 2, "x\ny\n", 6)]
    public void AMarkAddedAfterAnEditThatMovedNoMarkFollowsUndoAndRedo(
        string text, int offset, string insert, int added)
    {
        var document = Document(text);
        document.Bookmarks.Toggle(1);
        document.EditorDocument.Insert(offset, insert);
        document.Bookmarks.Toggle(added);
        var content = document.EditorDocument.GetText(document.EditorDocument.GetLineByNumber(added));

        document.EditorDocument.UndoStack.Undo();
        var line = document.Bookmarks.Lines[^1];
        Assert.Equal(content, document.EditorDocument.GetText(document.EditorDocument.GetLineByNumber(line)));
        document.EditorDocument.UndoStack.Redo();

        Assert.Equal([1, added], document.Bookmarks.Lines);
    }

    [Theory]
    [InlineData("paste")]
    [InlineData("clear")]
    [InlineData("sort")]
    [InlineData("fill")]
    [InlineData("cell")]
    public async Task ACsvEditWithTheSameResultAddsNoUndoStep(string operation)
    {
        const string Source = "a,\na,";
        var token = TestContext.Current.CancellationToken;
        var document = Document(Source, "same.csv");

        if (operation == "cell")
        {
            Assert.True(document.TryUpdateCsvCell(Source, 0, 0, "a"));
        }
        else
        {
            var edit = await (operation switch
            {
                "paste" => document.PrepareCsvPasteAsync(Source, 0, 0, "a", token),
                "clear" => document.PrepareCsvClearAsync(Source, new CsvCellRange(0, 1, 2, 1), token),
                "sort" => document.PrepareCsvSortAsync(Source, 0, false, false, token),
                _ => document.PrepareCsvFillAsync(Source, new CsvCellRange(0, 0, 2, 1), true, token),
            });
            if (edit is not null) Assert.True(document.TryApplyPreparedCsvEdit(edit));
        }

        Assert.Equal(Source, document.Text);
        Assert.False(document.CanUndo);
        Assert.False(document.IsModified);
    }

    private static Point CenterOf(Scope scope, Visual control)
        => control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), scope.Window)!.Value;

    private static void Press(Scope scope, Point from, Point to)
    {
        scope.Window.MouseDown(from, MouseButton.Left);
        scope.Window.MouseMove(to, RawInputModifiers.LeftMouseButton);
        scope.Window.MouseUp(to, MouseButton.Left);
        Settle(scope);
    }

    [Theory]
    [InlineData("OutlineList", "scrollbar")]
    [InlineData("OutlineList", "heading")]
    [InlineData("OutlineList", "drag")]
    [InlineData("BookmarkList", "scrollbar")]
    [InlineData("BookmarkList", "heading")]
    [InlineData("BookmarkList", "drag")]
    public void PressingOutsideAnItemOrDraggingDoesNotMoveTheCaret(string list, string action) => fixture.Run(() =>
    {
        using var scope = new Scope();
        var document = Open(scope, "a.md", string.Join('\n', Enumerable.Range(1, 200).Select(line => $"# {line}")));
        for (var line = 1; line <= 200; line++) document.Bookmarks.Toggle(line);
        var panel = scope.Model.SidePanel;
        (list == "OutlineList" ? panel.ShowOutlineCommand : panel.ShowBookmarksCommand).Execute(null);
        Pump(Task.Delay(600));
        Settle(scope);
        var items = scope.Window.FindControl<ListBox>(list)!;
        document.CaretIndex = document.EditorDocument.GetLineByNumber(100).Offset;
        Settle(scope);

        if (action == "drag")
        {
            Press(scope, CenterOf(scope, items.ContainerFromIndex(2)!), CenterOf(scope, items.ContainerFromIndex(8)!));
        }
        else if (action == "scrollbar")
        {
            var bar = items.GetVisualDescendants().OfType<ScrollBar>()
                .First(candidate => candidate.Orientation == Avalonia.Layout.Orientation.Vertical);
            Assert.True(bar.IsEffectivelyVisible);
            var point = CenterOf(scope, bar);
            Press(scope, point, point);
        }
        else
        {
            var title = list == "OutlineList" ? "アウトライン" : "ブックマーク";
            var point = CenterOf(scope, scope.Window.GetVisualDescendants().OfType<TextBlock>()
                .First(block => block.Classes.Contains("sidetitle") && block.Text == title && block.IsEffectivelyVisible));
            Press(scope, point, point);
        }

        Assert.Equal(100, document.CurrentLine);
    });

    [Fact]
    public void RestoringASessionLeavesTheFocusInTheEditor() => fixture.Run(() =>
    {
        using var storage = new TemporaryStorage();
        var path = Path.Combine(storage.Path, "kept.txt");
        File.WriteAllText(path, "kept");
        MainWindow Create()
        {
            var window = new MainWindow(new AppSettings { RestoreSession = true, CheckUpdatesOnStartup = false });
            window.Show();
            Dispatcher.UIThread.RunJobs();
            return window;
        }

        var first = Create();
        var model = (MainWindowViewModel)first.DataContext!;
        Pump(model.OpenPathsAsync([path]));
        Pump(model.PersistSessionStateAsync());
        first.Close();
        WaitFor(() => !first.IsVisible);

        var second = Create();
        var restored = (MainWindowViewModel)second.DataContext!;
        WaitFor(() => restored.SelectedDocument?.FilePath == path);
        Pump(Task.Delay(500));
        second.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        Assert.IsType<TextArea>(second.FocusManager?.GetFocusedElement());
        restored.Options.RestoreSession = false;
        second.Close();
        WaitFor(() => !second.IsVisible);
    });

    [Theory]
    [InlineData("sidebar", "search")]
    [InlineData("sidebar", "reload")]
    [InlineData("sidebar", "forwarded")]
    [InlineData("searchbox", "search")]
    [InlineData("searchbox", "reload")]
    [InlineData("searchbox", "forwarded")]
    [InlineData("palette", "search")]
    [InlineData("palette", "reload")]
    [InlineData("palette", "forwarded")]
    [InlineData("dialog", "search")]
    [InlineData("dialog", "reload")]
    [InlineData("dialog", "forwarded")]
    public void BackgroundWorkDoesNotTakeTheFocusAway(string place, string work) => fixture.Run(() =>
    {
        using var scope = new Scope();
        var document = Open(scope, "a.md", "# one\n# two");
        var grep = work == "search" ? Search(scope, "needle") : null;
        if (work == "search") scope.Model.SelectedTab = grep;
        Settle(scope);
        Window? dialog = null;
        if (place == "sidebar")
        {
            scope.Model.SidePanel.ShowOutlineCommand.Execute(null);
            document.Bookmarks.Toggle(1);
            scope.Model.SidePanel.ShowBookmarksCommand.Execute(null);
            Settle(scope);
            if (work == "search")
            {
                scope.Model.SelectedTab = document;
                Settle(scope);
                scope.Window.FindControl<Button>("SidePanelToggleButton")!.Focus();
            }
            else
            {
                var items = scope.Window.FindControl<ListBox>("BookmarkList")!;
                Assert.True(((Control)items.ContainerFromIndex(0)!).Focus());
            }
        }
        else if (place == "searchbox")
        {
            if (work == "search") scope.Model.SelectedTab = document;
            Settle(scope);
            var panel = (AvaloniaEdit.Search.SearchPanel)typeof(MainWindow)
                .GetField("_searchPanel", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .GetValue(scope.Window)!;
            panel.Open();
            Settle(scope);
            Assert.True(panel.GetVisualDescendants().OfType<TextBox>().First().Focus());
        }
        else if (place == "palette")
        {
            scope.Model.OpenCommandPaletteCommand.Execute(null);
        }
        else
        {
            var box = new TextBox();
            dialog = new Window { Content = box };
            _ = dialog.ShowDialog(scope.Window);
            Settle(scope);
            box.Focus();
        }

        Settle(scope);
        var host = (TopLevel?)dialog ?? scope.Window;
        var before = host.FocusManager?.GetFocusedElement();
        Assert.NotNull(before);

        if (work == "search")
        {
            Pump(grep!.SearchAgainCommand.ExecuteAsync(null));
            WaitFor(() => !grep.IsSearching);
        }
        else if (work == "reload")
        {
            File.WriteAllText(document.FilePath!, "# changed\n# two\n# three");
            Pump(scope.Model.ProcessExternalFileChangeAsync(document.FilePath!));
        }
        else
        {
            var other = Path.Combine(scope.Path, "forwarded.txt");
            File.WriteAllText(other, "forwarded");
            scope.Window.ReceiveForwardedArguments([other]);
            WaitFor(() => scope.Model.SelectedDocument?.FilePath == other);
        }

        Pump(Task.Delay(300));
        Settle(scope);
        var after = host.FocusManager?.GetFocusedElement();
        dialog?.Close();

        Assert.True(after is Control { IsEffectivelyVisible: true }, after?.ToString() ?? "nowhere");
        var bookmarks = scope.Window.FindControl<ListBox>("BookmarkList")!;
        if (place == "sidebar" && work != "search")
        {
            Assert.True(bookmarks.ItemCount == 0 ? after is TextArea : bookmarks.IsVisualAncestorOf((Visual)after!));
        }
        else if (!(place == "searchbox" && work == "search"))
        {
            Assert.Same(before, after);
        }
    });

    [Fact]
    public void ALimitedUndoHistoryKeepsBookmarksAndTheSavedMarkConsistent()
    {
        var document = Document("a\nb\nc");
        document.Bookmarks.Toggle(2);
        document.EditorDocument.UndoStack.SizeLimit = 2;
        for (var round = 0; round < 3; round++)
        {
            document.EditorDocument.Insert(0, "x\n");
        }

        document.MarkSaved(document.FilePath!);
        document.EditorDocument.UndoStack.Undo();
        document.EditorDocument.UndoStack.Undo();
        Assert.False(document.CanUndo);
        Assert.Equal([3], document.Bookmarks.Lines);
        Assert.True(document.IsModified);
        document.EditorDocument.UndoStack.Redo();
        document.EditorDocument.UndoStack.Redo();

        Assert.Equal([5], document.Bookmarks.Lines);
        Assert.False(document.IsModified);
    }
}
