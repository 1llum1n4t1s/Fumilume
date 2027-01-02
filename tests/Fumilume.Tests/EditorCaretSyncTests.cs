using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using AvaloniaEdit.Editing;
using AvaloniaEdit.Search;
using Fumilume.Services;
using Fumilume.ViewModels;
using Fumilume.Views;
using static Fumilume.Tests.MainWindowE2ETestHelper;

namespace Fumilume.Tests;

[Collection(HeadlessAppCollection.Name)]
public sealed class EditorCaretSyncTests(HeadlessAppFixture fixture)
{
    private static readonly string[] Changes =
    [
        "replaceAll", "replaceOne", "undo", "redo", "csvCell", "csvClear", "csvPaste", "csvRows", "csvColumn",
        "csvSort", "lineCommand", "wholeDocument", "reload", "external", "macro", "typing", "textDrag",
    ];

    private static void Settle(Scope scope)
    {
        Dispatcher.UIThread.RunJobs();
        scope.Window.UpdateLayout();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick(1);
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

    private static string Rows(int count)
        => string.Join('\n', Enumerable.Range(1, count).Select(number => $"line {number},abcdef,{number % 7}"));

    private static SearchPanel Search(Scope scope, string pattern, string replacement)
    {
        var panel = (SearchPanel)typeof(MainWindow)
            .GetField("_searchPanel", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(scope.Window)!;
        panel.IsReplaceMode = true;
        panel.Open();
        panel.SearchPattern = pattern;
        panel.ReplacePattern = replacement;
        Settle(scope);
        return panel;
    }

    private static void Run(Scope scope, EditorCommandId command)
    {
        if (scope.Model.RunEditorCommandCommand.CanExecute(command))
        {
            Pump(scope.Model.RunEditorCommandCommand.ExecuteAsync(command));
        }
    }

    private static void Apply(Scope scope, DocumentViewModel document, Task<CsvPreparedEdit?> preparing)
    {
        Pump(preparing);
        if (preparing.Result is { } edit)
        {
            document.TryApplyPreparedCsvEdit(edit);
        }
    }

    private static void AssertSynchronized(Scope scope, DocumentViewModel document, string step)
    {
        var editor = Editor(scope);
        Assert.Equal(
            (step, editor.CaretOffset, editor.SelectionStart, editor.SelectionLength),
            (step, document.CaretIndex, document.SelectionStart, document.SelectionLength));
    }

    private static void Select(Scope scope, Random random, string shape)
    {
        var editor = Editor(scope);
        var area = editor.TextArea;
        area.ClearSelection();
        var length = editor.Document.TextLength;
        var offset = random.Next(length + 1);
        if (shape == "range")
        {
            editor.Select(offset, Math.Min(random.Next(1, 40), length - offset));
        }
        else if (shape == "rectangle")
        {
            var line = random.Next(1, Math.Max(2, editor.Document.LineCount - 3));
            var last = Math.Min(line + random.Next(1, 4), editor.Document.LineCount);
            area.Selection = new RectangleSelection(area, new TextViewPosition(line, 3, 2), new TextViewPosition(last, 6, 5));
            area.Caret.Position = new TextViewPosition(last, 6, 5);
        }
        else
        {
            editor.CaretOffset = offset;
        }

        Settle(scope);
    }

    private static void Change(Scope scope, DocumentViewModel document, Random random, string change)
    {
        var text = document.Text;
        switch (change)
        {
            case "replaceAll":
                var longer = random.Next(2) == 0;
                Search(scope, longer ? "abc" : "abcabc", longer ? "abcabc" : "abc").ReplaceAll();
                break;
            case "replaceOne":
                var panel = Search(scope, "line", random.Next(2) == 0 ? "linee" : "lin");
                panel.FindNext();
                panel.ReplaceNext();
                break;
            case "undo":
                document.EditorDocument.UndoStack.Undo();
                break;
            case "redo":
                document.EditorDocument.UndoStack.Undo();
                Settle(scope);
                AssertSynchronized(scope, document, "undo before redo");
                document.EditorDocument.UndoStack.Redo();
                break;
            case "csvCell":
                document.TryUpdateCsvCell(text, random.Next(5), 1, new string('q', random.Next(12)));
                break;
            case "csvClear":
                Apply(scope, document, document.PrepareCsvClearAsync(text, new CsvCellRange(random.Next(8), 0, 3, 2), default));
                break;
            case "csvPaste":
                Apply(scope, document, document.PrepareCsvPasteAsync(text, random.Next(8), 1, "pasted\tvalue\nmore\trows", default));
                break;
            case "csvRows":
                Apply(scope, document, document.PrepareCsvStructureEditAsync(
                    text, random.Next(2) == 0 ? CsvTableOperation.InsertRows : CsvTableOperation.DeleteRows, random.Next(8), 2, default));
                break;
            case "csvColumn":
                Run(scope, EditorCommandId.AppendCsvColumn);
                break;
            case "csvSort":
                Apply(scope, document, document.PrepareCsvSortAsync(text, 0, random.Next(2) == 0, false, default));
                break;
            case "lineCommand":
                EditorCommandId[] commands =
                [
                    EditorCommandId.DeleteLine, EditorCommandId.DuplicateLine, EditorCommandId.DeleteToLineEnd,
                    EditorCommandId.MergeLines, EditorCommandId.IndentSpace, EditorCommandId.UnindentSpace,
                    EditorCommandId.SortLinesDescending, EditorCommandId.ToUpper, EditorCommandId.ToLower,
                ];
                Run(scope, commands[random.Next(commands.Length)]);
                break;
            case "wholeDocument":
                document.ReplaceWholeDocument(random.Next(2) == 0 ? "  " + text : "inserted\n" + text);
                break;
            case "reload":
            case "external":
                document.MarkSaved(document.FilePath!);
                File.WriteAllText(document.FilePath!, random.Next(2) == 0 ? "new row,abcdef,0\n" + text : Rows(random.Next(5, 80)));
                Pump(change == "external"
                    ? scope.Model.ProcessExternalFileChangeAsync(document.FilePath!)
                    : scope.Model.ReloadCommand.ExecuteAsync(null));
                break;
            case "macro":
                Pump(scope.Model.RunMacroCommand.ExecuteAsync(null));
                break;
            case "typing":
                if (document.IsEditorVisible)
                {
                    Editor(scope).TextArea.PerformTextInput(random.Next(2) == 0 ? "z" : "zz\n");
                }

                break;
            case "textDrag":
                var source = document.EditorDocument;
                var length = Math.Min(5, source.TextLength);
                var moved = source.GetText(0, length);
                using (source.RunUpdate())
                {
                    source.Insert(source.TextLength, moved);
                    source.Remove(0, length);
                }

                break;
        }

        Settle(scope);
    }

    [Fact]
    public void TheDocumentMatchesTheEditorAfterEveryChange() => fixture.Run(() =>
    {
        using var scope = new Scope();
        var document = Open(scope, "a.csv", Rows(60));
        scope.Model.ToggleMacroRecordingCommand.Execute(null);
        Editor(scope).TextArea.PerformTextInput("m");
        scope.Model.ToggleMacroRecordingCommand.Execute(null);
        Settle(scope);
        var random = new Random(1);
        foreach (var shape in (string[])["none", "range", "rectangle"])
        {
            foreach (var preview in (bool[])[false, true])
            {
                foreach (var change in Changes.OrderBy(_ => random.Next()).ToArray())
                {
                    if (document.EditorDocument.LineCount < 20)
                    {
                        document.ReplaceWholeDocument(Rows(60));
                    }

                    Select(scope, random, shape);
                    if (preview != !document.IsEditorVisible)
                    {
                        document.TogglePreview();
                        Settle(scope);
                    }

                    var step = $"{change} preview={preview} {shape}";
                    AssertSynchronized(scope, document, "before " + step);
                    Change(scope, document, random, change);
                    AssertSynchronized(scope, document, step);
                }
            }
        }
    });

    [Theory]
    [InlineData("delete")]
    [InlineData("tabs")]
    public void ReplaceAllKeepsTheCaretWhereTheEditorShowsIt(string next) => fixture.Run(() =>
    {
        using var scope = new Scope();
        var document = Open(scope, "a.txt", Rows(400));
        var panel = Search(scope, "abcdef", "abcdefghij");
        Editor(scope).TextArea.ClearSelection();
        Editor(scope).TextArea.Caret.Position = new TextViewPosition(240, 3);
        Settle(scope);
        panel.ReplaceAll();
        Settle(scope);
        Assert.Contains("abcdefghij", document.Text);

        if (next == "delete")
        {
            Run(scope, EditorCommandId.DeleteLine);
        }
        else
        {
            Open(scope, "other.txt", "other");
            scope.Model.SelectedTab = document;
        }

        Settle(scope);

        var line = Editor(scope).Document.GetLineByOffset(Editor(scope).CaretOffset);
        Assert.Equal((240, next == "delete" ? "line 241," : "line 240,"),
            (line.LineNumber, Editor(scope).Document.GetText(line.Offset, 9)));
    });

    [Theory]
    [InlineData("clear")]
    [InlineData("paste")]
    public void ChangingAPreviewedCsvKeepsTheCaretAcrossTabs(string change) => fixture.Run(() =>
    {
        using var scope = new Scope();
        var document = Open(scope, "a.csv", Rows(400));
        Editor(scope).TextArea.Caret.Position = new TextViewPosition(240, 3);
        Settle(scope);
        document.TogglePreview();
        Settle(scope);

        Apply(scope, document, change == "clear"
            ? document.PrepareCsvClearAsync(document.Text, new CsvCellRange(0, 0, 10, 3), default)
            : document.PrepareCsvPasteAsync(document.Text, 0, 0, new string('p', 300), default));
        Settle(scope);
        Open(scope, "other.txt", "other");
        scope.Model.SelectedTab = document;
        document.TogglePreview();
        Settle(scope);

        var position = Editor(scope).TextArea.Caret.Position;
        Assert.Equal((240, 3), (position.Line, position.Column));
    });
}
