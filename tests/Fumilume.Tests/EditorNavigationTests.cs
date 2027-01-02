using System.Diagnostics;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using AvaloniaEdit.Rendering;
using AvaloniaEdit.Search;
using Fumilume.Services;
using Fumilume.ViewModels;
using Fumilume.Views;
using static Fumilume.Tests.MainWindowE2ETestHelper;

namespace Fumilume.Tests;

[Collection(HeadlessAppCollection.Name)]
public sealed class EditorNavigationTests(HeadlessAppFixture fixture)
{
    private const int Target = 200;

    private static string LongText(string marker = "needle")
        => string.Join('\n', Enumerable.Range(1, 400)
            .Select(line => line == Target ? $"# {marker}" : $"line {line} " + new string('x', 300)));

    private static void Settle(Scope scope)
    {
        Dispatcher.UIThread.RunJobs();
        scope.Window.UpdateLayout();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick(3);
        Dispatcher.UIThread.RunJobs();
    }

    private static TextEditor Editor(Scope scope) => scope.Window.FindControl<TextEditor>("Editor")!;

    private static ScrollViewer Viewer(Scope scope)
        => Editor(scope).GetVisualDescendants().OfType<ScrollViewer>().First();

    private static void ScrollTo(Scope scope, double x, double y)
    {
        Settle(scope);
        Viewer(scope).Offset = new Vector(x, y);
        Settle(scope);
        Assert.Equal(new Vector(x, y), Viewer(scope).Offset);
    }

    private static string Write(Scope scope, string name, string text)
    {
        var path = Path.Combine(scope.Path, name);
        File.WriteAllText(path, text);
        return path;
    }

    private static DocumentViewModel Open(Scope scope, string name, string text)
    {
        Pump(scope.Model.OpenPathsAsync([Write(scope, name, text)]));
        Settle(scope);
        return scope.Model.SelectedDocument!;
    }

    private static void AssertTargetIsShown(Scope scope)
        => Assert.True(Viewer(scope).Offset.Y > 1000, Viewer(scope).Offset.ToString());

    private static string WideText(bool singleLine)
    {
        var wide = "(" + new string('x', singleLine ? 100_000 : 600) + "needle)";
        return singleLine
            ? wide
            : string.Join('\n', Enumerable.Range(1, 300)
                .Select(line => line == 150 ? wide : $"line {line} " + new string('y', 600)));
    }

    private static bool IsCaretInView(Scope scope)
    {
        var area = Editor(scope).TextArea;
        var caret = area.Caret.CalculateCaretRectangle();
        var offset = area.TextView.ScrollOffset;
        var size = area.TextView.Bounds.Size;
        return caret.Left >= offset.X - 0.5 && caret.Right <= offset.X + size.Width + 0.5
            && caret.Top >= offset.Y - 0.5 && caret.Bottom <= offset.Y + size.Height + 0.5;
    }

    private static string CaretReport(Scope scope)
        => $"caret {Editor(scope).TextArea.Caret.CalculateCaretRectangle()} offset {Editor(scope).TextArea.TextView.ScrollOffset} "
            + $"view {Editor(scope).TextArea.TextView.Bounds.Size}";

    [Theory]
    [InlineData(false, false, "lineEnd")]
    [InlineData(false, false, "documentEnd")]
    [InlineData(false, false, "search")]
    [InlineData(false, false, "bracket")]
    [InlineData(false, false, "whileAway")]
    [InlineData(false, true, "lineEnd")]
    [InlineData(false, true, "search")]
    [InlineData(false, true, "bracket")]
    [InlineData(false, true, "whileAway")]
    [InlineData(true, false, "lineEnd")]
    [InlineData(true, false, "documentEnd")]
    [InlineData(true, false, "search")]
    [InlineData(true, false, "bracket")]
    [InlineData(true, false, "whileAway")]
    [InlineData(true, true, "lineEnd")]
    [InlineData(true, true, "search")]
    [InlineData(true, true, "bracket")]
    [InlineData(true, true, "whileAway")]
    public void MovingFarShowsTheCaretOnBothAxes(bool wrap, bool singleLine, string route) => fixture.Run(() =>
    {
        using var scope = new Scope();
        scope.Model.Options.WordWrap = wrap;
        var document = Open(scope, "a.txt", WideText(singleLine));
        var line = document.EditorDocument.GetLineByNumber(singleLine ? 1 : 150);
        if (route == "whileAway") Open(scope, "b.txt", "b");
        else
        {
            document.CaretIndex = route == "bracket" ? line.Offset : 0;
            Settle(scope);
            ScrollTo(scope, 0, 0);
        }

        switch (route)
        {
            case "documentEnd": document.CaretIndex = document.EditorDocument.TextLength; break;
            case "search": Replay(scope, new MacroStep { Kind = MacroStepKind.FindNext, Text = "needle" }); break;
            case "bracket": Pump(scope.Model.RunEditorCommandCommand.ExecuteAsync(EditorCommandId.GoToMatchingBracket)); break;
            default: document.CaretIndex = line.EndOffset; break;
        }

        if (route is "documentEnd" or "lineEnd" or "whileAway") document.RequestReveal();

        if (route == "whileAway") scope.Model.SelectedTab = document;
        Settle(scope);

        Assert.True(IsCaretInView(scope), CaretReport(scope));
        var shown = Viewer(scope).Offset;
        document.CaretIndex -= 1;
        Settle(scope);
        Assert.Equal(shown, Viewer(scope).Offset);
    });

    private static void Replay(Scope scope, MacroStep step)
        => Pump(scope.Model.RunSavedMacroCommand.ExecuteAsync(new KeyboardMacro { Name = "step", Steps = [step] }));

    [Theory]
    [InlineData(false, false, "rapid")]
    [InlineData(true, true, "rapid")]
    [InlineData(false, true, "settings")]
    [InlineData(true, false, "settings")]
    [InlineData(false, false, "pdf")]
    [InlineData(true, true, "pdf")]
    [InlineData(false, true, "macro")]
    [InlineData(true, false, "macro")]
    public void ACaretFarAlongStaysShownThroughRoundTrips(bool wrap, bool singleLine, string route)
        => fixture.Run(() =>
    {
        using var scope = new Scope();
        scope.Model.Options.WordWrap = wrap;
        var other = Open(scope, "b.txt", "b");
        var document = Open(scope, "a.txt", WideText(singleLine));
        var line = document.EditorDocument.GetLineByNumber(singleLine ? 1 : 150);
        var expectedCaret = line.EndOffset;
        if (route == "macro")
        {
            document.CaretIndex = line.Offset;
            Settle(scope);
            var editor = scope.Window.FindControl<TextEditor>("Editor")!;
            MainWindowTestKit.PressKey(editor, Key.End);
            var screenEnd = editor.CaretOffset;
            Assert.Equal(wrap, screenEnd < line.EndOffset);
            document.CaretIndex = line.Offset;
            Settle(scope);
            scope.Model.ToggleMacroRecordingCommand.Execute(null);
            scope.Model.RecordMacroStep(new MacroStep { Kind = MacroStepKind.MoveCaret, Motion = MacroMotion.LineEnd });
            scope.Model.ToggleMacroRecordingCommand.Execute(null);
            Pump(scope.Model.RunMacroCommand.ExecuteAsync(null));
            Settle(scope);
            expectedCaret = screenEnd;
            Assert.Equal(expectedCaret, document.CaretIndex);
        }
        else
        {
            document.CaretIndex = line.EndOffset;
            document.RequestReveal();
            Settle(scope);
        }

        Assert.True(IsCaretInView(scope), CaretReport(scope));
        (double, int, double) Shown()
        {
            var view = Editor(scope).TextArea.TextView;
            var offset = Viewer(scope).Offset;
            var top = view.GetDocumentLineByVisualTop(offset.Y).LineNumber;
            return (offset.X, top, Math.Round(offset.Y - view.GetVisualTopByDocumentLine(top), 1));
        }

        var shown = Shown();
        if (route == "settings")
        {
            scope.Model.OpenSettingsCommand.Execute(null);
            Settle(scope);
        }
        else if (route == "pdf")
        {
            Open(scope, "c.pdf", OnePagePdf());
            Assert.IsType<PdfDocumentViewModel>(scope.Model.SelectedTab);
        }
        else if (route == "rapid")
        {
            for (var turn = 0; turn < 5; turn++)
            {
                scope.Model.SelectedTab = other;
                if (turn % 2 == 0) Dispatcher.UIThread.RunJobs(DispatcherPriority.Normal);
                scope.Model.SelectedTab = document;
                if (turn % 2 == 1) Dispatcher.UIThread.RunJobs(DispatcherPriority.Normal);
            }

            scope.Model.SelectedTab = other;
        }

        scope.Model.SelectedTab = document;
        Settle(scope);

        Assert.Equal((expectedCaret, true), (document.CaretIndex, IsCaretInView(scope)));
        Assert.Equal(shown, Shown());
    });

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void ARestoredSessionShowsACaretFarAlong(bool wrap, bool singleLine) => fixture.Run(() =>
    {
        using var storage = new TemporaryStorage();
        var path = Path.Combine(storage.Path, "a.txt");
        File.WriteAllText(path, WideText(singleLine));
        MainWindow Create()
        {
            var window = new MainWindow(new AppSettings { RestoreSession = true, WordWrap = wrap, CheckUpdatesOnStartup = false });
            window.Show();
            Dispatcher.UIThread.RunJobs();
            return window;
        }

        var first = Create();
        var model = (MainWindowViewModel)first.DataContext!;
        model.Options.WordWrap = wrap;
        Pump(model.OpenPathsAsync([path]));
        var caret = model.SelectedDocument!.EditorDocument.GetLineByNumber(singleLine ? 1 : 150).EndOffset;
        model.SelectedDocument.CaretIndex = caret;
        Dispatcher.UIThread.RunJobs();
        Pump(model.PersistSessionStateAsync());
        first.Close();
        WaitFor(() => !first.IsVisible);

        var second = Create();
        var restored = (MainWindowViewModel)second.DataContext!;
        restored.Options.WordWrap = wrap;
        WaitFor(() => restored.SelectedDocument?.FilePath == path);
        Pump(Task.Delay(200));
        second.UpdateLayout();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick(3);
        Dispatcher.UIThread.RunJobs();

        var area = second.FindControl<TextEditor>("Editor")!.TextArea;
        var shown = new Rect((Point)area.TextView.ScrollOffset, area.TextView.Bounds.Size).Inflate(0.5);
        var rectangle = area.Caret.CalculateCaretRectangle();
        Assert.Equal(caret, restored.SelectedDocument!.CaretIndex);
        Assert.True(shown.Contains(rectangle.TopLeft) && shown.Contains(rectangle.BottomRight), $"caret {rectangle} shown {shown}");
        restored.Options.RestoreSession = false;
        second.Close();
        WaitFor(() => !second.IsVisible);
    });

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

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void TheSearchPanelShowsAMatchFarAlong(bool wrap, bool singleLine) => fixture.Run(() =>
    {
        using var scope = new Scope();
        scope.Model.Options.WordWrap = wrap;
        Open(scope, "a.txt", WideText(singleLine));
        var panel = (SearchPanel)typeof(MainWindow)
            .GetField("_searchPanel", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(scope.Window)!;

        panel.Open();
        Settle(scope);
        panel.SearchPattern = "needle";
        Settle(scope);

        Assert.Equal("needle", Editor(scope).SelectedText);
        Assert.True(IsCaretInView(scope), CaretReport(scope));
    });

    private static SearchPanel Panel(Scope scope)
        => (SearchPanel)typeof(MainWindow)
            .GetField("_searchPanel", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(scope.Window)!;

    private static void OpenPanel(Scope scope, bool replace = false)
    {
        var panel = Panel(scope);
        panel.IsReplaceMode = replace;
        panel.Open();
        Settle(scope);
    }

    private static void Press(Scope scope, Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        scope.Window.KeyPress(key, modifiers, physical, null);
        scope.Window.KeyRelease(key, modifiers, physical, null);
        Settle(scope);
    }

    private static void ClickText(Scope scope, Point point, KeyModifiers modifiers)
    {
        var area = Editor(scope).TextArea;
        var pointer = new Avalonia.Input.Pointer(Avalonia.Input.Pointer.GetNextFreeId(), PointerType.Mouse, true);
        var held = new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed);
        area.TextView.RaiseEvent(new PointerPressedEventArgs(area.TextView, pointer, scope.Window, point, 0, held, modifiers));
        Settle(scope);
        var released = new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased);
        area.RaiseEvent(new PointerReleasedEventArgs(
            area, pointer, scope.Window, point, 0, released, modifiers, MouseButton.Left));
        Settle(scope);
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, false, true)]
    [InlineData(false, true, false)]
    [InlineData(false, true, true)]
    [InlineData(true, false, false)]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    [InlineData(true, true, true)]
    public void ClickingACutOffLineWithTheSearchPanelOpenSelectsNothing(bool wrap, bool bottom, bool alt)
        => fixture.Run(() =>
    {
        using var scope = new Scope();
        scope.Model.Options.WordWrap = wrap;
        var document = Open(scope, "a.txt", LongText());
        var view = Editor(scope).TextArea.TextView;
        ScrollTo(scope, 0, 1500);
        var line = view.GetDocumentLineByVisualTop(1500);
        var into = (1500 - view.GetVisualTopByDocumentLine(line.LineNumber)) % view.DefaultLineHeight;
        ScrollTo(scope, 0, 1500 - into + view.DefaultLineHeight / 2);
        var shown = Viewer(scope).Offset;
        var point = view.TranslatePoint(new Point(200, bottom ? view.Bounds.Height - 2 : 2), scope.Window)!.Value;
        var clicked = view.GetDocumentLineByVisualTop(shown.Y + (bottom ? view.Bounds.Height - 2 : 2)).LineNumber;
        var length = document.EditorDocument.TextLength;

        var modifiers = alt ? KeyModifiers.Alt : KeyModifiers.None;

        ClickText(scope, point, modifiers);
        var withoutPanel = Viewer(scope).Offset;
        Editor(scope).Select(0, 0);
        OpenPanel(scope);
        ScrollTo(scope, shown.X, shown.Y);
        clicked = view.GetDocumentLineByVisualTop(shown.Y + (bottom ? view.Bounds.Height - 2 : 2)).LineNumber;
        ClickText(scope, point, modifiers);

        Assert.Equal(clicked, Editor(scope).TextArea.Caret.Line);
        Assert.Equal((0, withoutPanel), (Editor(scope).SelectionLength, Viewer(scope).Offset));
        scope.Window.KeyTextInput("a");
        Settle(scope);
        Assert.Equal(length + 1, document.EditorDocument.TextLength);
    });

    [Theory]
    [InlineData("selectAll")]
    [InlineData("replaceAll")]
    public void CommandsThatAreNotMovesLeaveTheScreenWithTheSearchPanelOpen(string command) => fixture.Run(() =>
    {
        using var scope = new Scope();
        var document = Open(scope, "a.txt", LongText());
        OpenPanel(scope, replace: true);
        Panel(scope).SearchPattern = "needle";
        Panel(scope).ReplacePattern = "thread";
        Settle(scope);
        Editor(scope).TextArea.Focus();
        ScrollTo(scope, 0, 1500);

        if (command == "selectAll") Press(scope, Key.A, PhysicalKey.A, RawInputModifiers.Control);
        else Press(scope, Key.A, PhysicalKey.A, RawInputModifiers.Alt);

        if (command == "selectAll") Assert.Equal(document.EditorDocument.TextLength, Editor(scope).SelectionLength);
        else Assert.Contains("# thread", document.Text, StringComparison.Ordinal);
        Assert.Equal(new Vector(0, 1500), Viewer(scope).Offset);
    });

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void EverySearchActionShowsItsMatch(bool wrap, bool singleLine) => fixture.Run(() =>
    {
        using var scope = new Scope();
        scope.Model.Options.WordWrap = wrap;
        var far = new string('x', singleLine ? 5_000 : 600) + "needle";
        var text = singleLine
            ? far + far + far + far
            : string.Join('\n', Enumerable.Range(1, 120)
                .Select(number => number % 40 == 20 ? far : $"line {number} " + new string('y', 600)));
        Open(scope, "a.txt", text);
        OpenPanel(scope, replace: true);
        var panel = Panel(scope);
        var box = panel.GetVisualDescendants().OfType<TextBox>().First(item => item.Name == "PART_searchTextBox");

        void Shows(string action, Action run)
        {
            ScrollTo(scope, 0, 0);
            var caret = Editor(scope).CaretOffset;
            run();
            Settle(scope);
            Assert.True(IsCaretInView(scope), $"{action} {caret} {CaretReport(scope)}");
        }

        void Button(RoutedCommand command)
        {
            var button = panel.GetVisualDescendants().OfType<Button>()
                .First(item => ReferenceEquals(item.Command, command));
            Assert.True(button.Focus());
            Press(scope, Key.Space, PhysicalKey.Space);
        }

        Shows("pattern", () => panel.SearchPattern = "NEEDLE");
        Shows("option", () => { panel.MatchCase = true; panel.SearchPattern = "needle"; });
        Editor(scope).TextArea.Focus();
        Shows("f3", () => Press(scope, Key.F3, PhysicalKey.F3));
        Shows("shiftF3", () => Press(scope, Key.F3, PhysicalKey.F3, RawInputModifiers.Shift));
        box.Focus();
        Shows("enter", () => Press(scope, Key.Enter, PhysicalKey.Enter));
        Shows("shiftEnter", () => Press(scope, Key.Enter, PhysicalKey.Enter, RawInputModifiers.Shift));
        box.Focus();
        Shows("next", () => Button(SearchCommands.FindNext));
        box.Focus();
        Shows("previous", () => Button(SearchCommands.FindPrevious));
        Editor(scope).TextArea.Focus();
        panel.ReplacePattern = "thread";
        Shows("replaceNext", () => Press(scope, Key.R, PhysicalKey.R, RawInputModifiers.Alt));
    });

    [Theory]
    [InlineData("wrap", false)]
    [InlineData("width", false)]
    [InlineData("font", false)]
    [InlineData("reload", false)]
    [InlineData("wrap", true)]
    [InlineData("width", true)]
    [InlineData("font", true)]
    [InlineData("reload", true)]
    public void AScreenInsideALongLineStaysOnThatLine(string change, bool lastLine) => fixture.Run(() =>
    {
        using var scope = new Scope();
        scope.Window.Width = 900;
        scope.Model.Options.WordWrap = true;
        var target = lastLine ? 200 : 100;
        string Body(int length) => string.Join('\n', Enumerable.Range(1, 200)
            .Select(number => number == target ? new string('x', length) : $"line {number}"));
        var other = Open(scope, "b.txt", "b");
        var document = Open(scope, "a.txt", Body(8000));
        var view = Editor(scope).TextArea.TextView;
        Editor(scope).ScrollToLine(target);
        Settle(scope);
        var height = view.GetOrConstructVisualLine(document.EditorDocument.GetLineByNumber(target)).Height;
        ScrollTo(scope, 0, view.GetVisualTopByDocumentLine(target) + height - view.DefaultLineHeight * 5);
        Assert.Equal(target, view.GetDocumentLineByVisualTop(Viewer(scope).Offset.Y).LineNumber);
        scope.Model.SelectedTab = other;
        Settle(scope);

        if (change == "wrap") scope.Model.Options.WordWrap = false;
        if (change == "width") scope.Window.Width = 1800;
        if (change == "font") scope.Model.Options.EditorFontSize = 9;
        if (change == "reload")
        {
            File.WriteAllText(document.FilePath!, Body(200));
            Pump(scope.Model.ProcessExternalFileChangeAsync(document.FilePath!));
        }

        Settle(scope);
        scope.Model.SelectedTab = document;
        Settle(scope);

        Assert.Equal(target, view.GetDocumentLineByVisualTop(Viewer(scope).Offset.Y).LineNumber);
        var bottom = view.GetVisualTopByDocumentLine(target)
            + view.GetOrConstructVisualLine(document.EditorDocument.GetLineByNumber(target)).Height;
        Assert.True(Viewer(scope).Offset.Y < bottom, $"{Viewer(scope).Offset.Y} {bottom}");
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LeavingATabDoesNotBuildALongLineThatIsOffScreen(bool wrap) => fixture.Run(() =>
    {
        using var scope = new Scope();
        scope.Model.Options.WordWrap = wrap;
        var other = Open(scope, "b.txt", "b");
        var document = Open(scope, "a.txt", string.Join('\n', Enumerable.Range(1, 300)
            .Select(number => number == 200 ? new string('x', 100_000) : $"line {number}")));
        document.CaretIndex = document.GetLineStartOffset(200) + 50_000;
        Settle(scope);
        ScrollTo(scope, 0, 0);
        var counter = new LineCounter();
        Editor(scope).TextArea.TextView.ElementGenerators.Add(counter);
        Settle(scope);
        counter.Lines.Clear();
        Editor(scope).TextArea.TextView.Redraw();
        Settle(scope);
        Assert.Contains(1, counter.Lines);
        counter.Lines.Clear();

        scope.Model.SelectedTab = other;

        Assert.DoesNotContain(200, counter.Lines);
    });

    private sealed class LineCounter : VisualLineElementGenerator
    {
        public List<int> Lines { get; } = [];

        public override void StartGeneration(ITextRunConstructionContext context)
        {
            base.StartGeneration(context);
            Lines.Add(context.VisualLine.FirstDocumentLine.LineNumber);
        }

        public override int GetFirstInterestedOffset(int startOffset) => -1;

        public override VisualLineElement ConstructElement(int offset) => null!;
    }

    private static string OnePagePdf()
    {
        string[] objects =
        [
            "<</Type/Catalog/Pages 2 0 R>>",
            "<</Type/Pages/Kids[3 0 R]/Count 1>>",
            "<</Type/Page/Parent 2 0 R/MediaBox[0 0 200 200]>>",
        ];
        var pdf = "%PDF-1.4\n";
        var offsets = new List<int>();
        foreach (var body in objects)
        {
            offsets.Add(pdf.Length);
            pdf += $"{offsets.Count} 0 obj\n{body}\nendobj\n";
        }

        var table = string.Concat(offsets.Select(offset => $"{offset:D10} 00000 n \n"));
        return pdf + $"xref\n0 {objects.Length + 1}\n0000000000 65535 f \n{table}"
            + $"trailer\n<</Size {objects.Length + 1}/Root 1 0 R>>\nstartxref\n{pdf.Length}\n%%EOF";
    }

    [Theory]
    [InlineData(false, false, "manual", "edit")]
    [InlineData(true, true, "external", "edit")]
    [InlineData(false, true, "manual", "preview")]
    [InlineData(true, false, "external", "preview")]
    [InlineData(false, true, "external", "tab")]
    [InlineData(true, false, "manual", "tab")]
    public void ReloadingKeepsTheScreenTheCaretAndTheSelection(bool wrap, bool changed, string via, string where)
        => fixture.Run(() =>
    {
        using var scope = new Scope();
        scope.Model.Options.WordWrap = wrap;
        var text = string.Join('\n', Enumerable.Range(1, 150).Select(number => $"line {number} " + new string('x', 200)));
        var document = Open(scope, "a.md", text);
        var editor = Editor(scope);
        var x = wrap ? 0 : 150;
        ScrollTo(scope, x, 1500);
        var target = editor.TextArea.TextView.GetDocumentLineByVisualTop(1500).NextLine!;
        editor.Select(target.Offset + 35, 5);
        Settle(scope);
        ScrollTo(scope, x, 1500);
        (double, int, double, int, int, int, int) Shown()
        {
            var view = editor.TextArea.TextView;
            var offset = Viewer(scope).Offset;
            var top = view.GetDocumentLineByVisualTop(offset.Y).LineNumber;
            return (offset.X, top, Math.Round(offset.Y - view.GetVisualTopByDocumentLine(top), 1),
                document.CaretIndex, editor.CaretOffset, editor.SelectionStart, editor.SelectionLength);
        }

        var expected = Shown();
        if (where == "preview") scope.Model.TogglePreviewCommand.Execute(null);
        Settle(scope);

        void Reload()
        {
            if (changed) File.AppendAllText(document.FilePath!, "\nadded");
            Pump(via == "manual"
                ? scope.Model.ReloadCommand.ExecuteAsync(null)
                : scope.Model.ProcessExternalFileChangeAsync(document.FilePath!));
            Settle(scope);
        }

        if (where == "tab")
        {
            Open(scope, "b.txt", "b");
            if (via == "external") Reload();
            scope.Model.SelectedTab = document;
            Settle(scope);
            if (via == "manual") Reload();
        }
        else Reload();

        if (where == "preview") scope.Model.TogglePreviewCommand.Execute(null);
        Settle(scope);

        Assert.Equal(changed, document.Text.EndsWith("added", StringComparison.Ordinal));
        Assert.Equal(expected, Shown());
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void UndoAndRedoCommandsShowWhereTheTextChanged(bool wrap) => fixture.Run(() =>
    {
        using var scope = new Scope();
        scope.Model.Options.WordWrap = wrap;
        var document = Open(scope, "a.txt", LongText());
        var line = document.EditorDocument.GetLineByNumber(Target);
        document.CaretIndex = line.Offset + 4;
        Settle(scope);
        document.EditorDocument.Replace(line.Offset, 4, "EDIT");
        Settle(scope);
        foreach (var command in new[] { scope.Model.UndoCommand, scope.Model.RedoCommand })
        {
            ScrollTo(scope, 0, 0);
            command.Execute(null);
            Settle(scope);
            Assert.True(IsCaretInView(scope), CaretReport(scope));
        }
    });

    [Fact]
    public void TypingWhereTheCaretIsShownDoesNotMoveTheScreen() => fixture.Run(() =>
    {
        using var scope = new Scope();
        var document = Open(scope, "a.txt", LongText());
        var editor = Editor(scope);
        ScrollTo(scope, 0, 1000);
        editor.CaretOffset = editor.TextArea.TextView.GetDocumentLineByVisualTop(1000).NextLine!.NextLine!.Offset;
        editor.TextArea.Focus();
        Settle(scope);
        var moves = 0;
        Viewer(scope).ScrollChanged += (_, args) => { if (args.OffsetDelta != default) moves++; };

        for (var step = 0; step < 20; step++)
        {
            editor.TextArea.PerformTextInput("a");
            Settle(scope);
        }

        document.RequestReveal();
        Settle(scope);

        Assert.Equal(0, moves);
    });

    [Fact]
    public void AClosedDocumentIsReleased() => fixture.Run(() =>
    {
        using var scope = new Scope();
        Open(scope, "kept.txt", "kept");
        var closed = OpenScrollAndClose(scope);
        Settle(scope);

        for (var round = 0; round < 3 && closed.IsAlive; round++)
        {
            Dispatcher.UIThread.RunJobs();
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
        }

        Assert.False(closed.IsAlive);
    });

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static WeakReference OpenScrollAndClose(Scope scope)
    {
        var kept = scope.Model.SelectedDocument!;
        var document = Open(scope, "closed.txt", LongText());
        ScrollTo(scope, 100, 1000);
        scope.Model.SelectedTab = kept;
        Settle(scope);
        scope.Model.SelectedTab = document;
        Pump(scope.Model.CloseTabCommand.ExecuteAsync(document));
        Settle(scope);
        return new WeakReference(document);
    }

    [Fact]
    public void OnlyTheShownDocumentIsWatchedForLoading() => fixture.Run(() =>
    {
        using var scope = new Scope();
        var first = Open(scope, "a.txt", "a");
        var second = Open(scope, "b.txt", "b");
        for (var round = 0; round < 3; round++)
        {
            scope.Model.SelectedTab = first;
            scope.Model.SelectedTab = second;
        }

        static int Watchers(DocumentViewModel document)
            => (typeof(DocumentViewModel)
                    .GetField("Leaving", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                    ?.GetValue(document) as Delegate)?.GetInvocationList().Length ?? 0;

        Assert.Equal((0, 1), (Watchers(first), Watchers(second)));
    });

    [Fact]
    public void GoingToTheSameLineNumberAgainShowsItAgain() => fixture.Run(() =>
    {
        using var scope = new Scope();
        Open(scope, "a.txt", LongText());
        scope.Dialogs.LineNumber = Target;
        Pump(scope.Model.RunEditorCommandCommand.ExecuteAsync(EditorCommandId.GoToLine));
        Settle(scope);
        ScrollTo(scope, 0, 0);

        Pump(scope.Model.RunEditorCommandCommand.ExecuteAsync(EditorCommandId.GoToLine));
        Settle(scope);

        AssertTargetIsShown(scope);
    });

    [Fact]
    public void OpeningTheSameSearchResultAgainShowsItAgain() => fixture.Run(() =>
    {
        using var scope = new Scope();
        var folder = Directory.CreateDirectory(Path.Combine(scope.Path, "root")).FullName;
        File.WriteAllText(Path.Combine(folder, "a.txt"), LongText());
        scope.Dialogs.Query = new GrepQuery("needle", folder, "*.txt", true, false, false);
        Pump(scope.Model.GrepCommand.ExecuteAsync(null));
        var grep = scope.Model.SelectedGrep!;
        Pump(Task.Run(() => SpinWait.SpinUntil(() => !grep.IsSearching, TimeSpan.FromSeconds(20))));

        for (var round = 0; round < 2; round++)
        {
            scope.Model.SelectedTab = grep;
            Settle(scope);
            var results = scope.Window.FindControl<ListBox>("GrepResultList")!;
            var item = (Control)results.ContainerFromIndex(0)!;
            item.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Source = item, Key = Key.Enter });
            Pump(Task.Delay(300));
            Settle(scope);

            Assert.True(scope.Model.IsDocumentSelected);
            AssertTargetIsShown(scope);
            ScrollTo(scope, 0, 0);
        }
    });

    private static GrepResultTabViewModel Search(Scope scope, string folder)
    {
        scope.Dialogs.Query = new GrepQuery("needle", folder, "*.txt", true, false, false);
        Pump(scope.Model.GrepCommand.ExecuteAsync(null));
        var grep = scope.Model.SelectedGrep!;
        Pump(Task.Run(() => SpinWait.SpinUntil(() => !grep.IsSearching, TimeSpan.FromSeconds(20))));
        Settle(scope);
        return grep;
    }

    private static string ManyMatches(Scope scope, string name)
    {
        var folder = Directory.CreateDirectory(Path.Combine(scope.Path, name)).FullName;
        File.WriteAllText(
            Path.Combine(folder, "many.txt"),
            string.Join('\n', Enumerable.Range(1, 300).Select(line => $"needle {line}")));
        return folder;
    }

    [Fact]
    public void SearchResultTabsKeepTheirSelectionAndScrollAcrossTabSwitches() => fixture.Run(() =>
    {
        using var scope = new Scope();
        var document = Open(scope, "a.txt", LongText());
        var first = Search(scope, ManyMatches(scope, "one"));
        var second = Search(scope, ManyMatches(scope, "two"));
        var results = scope.Window.FindControl<ListBox>("GrepResultList")!;
        ScrollViewer Scroller() => results.GetVisualDescendants().OfType<ScrollViewer>().First();
        var chosen = new Dictionary<GrepResultTabViewModel, (GrepMatchItem Item, Vector Offset)>();
        foreach (var (grep, index) in new[] { (first, 150), (second, 250) })
        {
            scope.Model.SelectedTab = grep;
            Settle(scope);
            results.SelectedIndex = index;
            results.ScrollIntoView(index);
            Settle(scope);
            chosen[grep] = (grep.Matches[index], Scroller().Offset);
        }

        foreach (var tab in new object[] { first, second, document, first, document, second, first })
        {
            scope.Model.SelectedTab = (WorkspaceTabViewModel)tab;
            Settle(scope);
            if (tab is GrepResultTabViewModel grep)
            {
                Assert.Same(chosen[grep].Item, grep.SelectedMatch);
                Assert.Same(chosen[grep].Item, results.SelectedItem);
                Assert.Equal(chosen[grep].Offset, Scroller().Offset);
            }
        }

        Assert.All(chosen, pair => Assert.Same(pair.Value.Item, pair.Key.SelectedMatch));
        Assert.True(first.OpenSelectedCommand.CanExecute(null));
    });

    [Fact]
    public void ASearchThatFinishesInAnotherTabStillSelectsItsFirstResult() => fixture.Run(() =>
    {
        using var scope = new Scope();
        var document = Open(scope, "a.txt", LongText());
        scope.Dialogs.Query = new GrepQuery("needle", ManyMatches(scope, "one"), "*.txt", true, false, false);
        var search = scope.Model.GrepCommand.ExecuteAsync(null);
        var started = Stopwatch.StartNew();
        while (scope.Model.SelectedGrep is null && started.Elapsed < TimeSpan.FromSeconds(10))
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Yield();
        }

        var grep = scope.Model.SelectedGrep!;
        scope.Model.SelectedTab = document;
        Pump(search);
        Pump(Task.Run(() => SpinWait.SpinUntil(() => !grep.IsSearching, TimeSpan.FromSeconds(20))));
        Settle(scope);

        scope.Model.SelectedTab = grep;
        Settle(scope);

        Assert.Same(grep.Matches[0], grep.SelectedMatch);
        Assert.Same(grep.Matches[0], scope.Window.FindControl<ListBox>("GrepResultList")!.SelectedItem);
    });

    [Fact]
    public void AMacroMoveThatCannotGoFurtherStillShowsTheCaret() => fixture.Run(() =>
    {
        using var scope = new Scope();
        var document = Open(scope, "a.txt", LongText());
        ScrollTo(scope, 0, 2000);

        Replay(scope, new MacroStep { Kind = MacroStepKind.MoveCaret, Motion = MacroMotion.LineUp });
        Settle(scope);

        Assert.Equal(0, Viewer(scope).Offset.Y);
    });

    [Theory]
    [InlineData("OutlineList")]
    [InlineData("BookmarkList")]
    public void ClickingTheSelectedListItemAgainShowsItsLine(string list) => fixture.Run(() =>
    {
        using var scope = new Scope();
        var document = Open(scope, "a.md", LongText());
        document.Bookmarks.Toggle(Target);
        var panel = scope.Model.SidePanel;
        (list == "OutlineList" ? panel.ShowOutlineCommand : panel.ShowBookmarksCommand).Execute(null);
        Pump(Task.Delay(600));
        Settle(scope);
        var items = scope.Window.FindControl<ListBox>(list)!;

        for (var round = 0; round < 2; round++)
        {
            var item = (Control)items.ContainerFromIndex(0)!;
            var point = item.TranslatePoint(new Point(item.Bounds.Width / 2, item.Bounds.Height / 2), scope.Window)!.Value;
            scope.Window.MouseDown(point, MouseButton.Left);
            scope.Window.MouseUp(point, MouseButton.Left);
            Settle(scope);

            AssertTargetIsShown(scope);
            ScrollTo(scope, 0, 0);
        }
    });

    [Fact]
    public void AHorizontalScrollPositionAloneIsRestored() => fixture.Run(() =>
    {
        using var scope = new Scope();
        var document = Open(scope, "a.txt", LongText());
        ScrollTo(scope, 150, 0);
        Open(scope, "b.txt", "other");

        scope.Model.SelectedTab = document;
        Settle(scope);

        Assert.Equal(new Vector(150, 0), Viewer(scope).Offset);
    });

    [Theory]
    [InlineData("ファイルを開く", "pdf")]
    [InlineData("フォルダから探す", "grep")]
    [InlineData("Markdown / CSV プレビューを切り替え", "md")]
    [InlineData("Markdown / CSV プレビューを切り替え", "csv")]
    [InlineData("アウトラインを表示", "md")]
    [InlineData("ブックマーク一覧を表示", "md")]
    public void AScreenFirstCreatedFromThePaletteLeavesTheFocusOnSomethingVisible(string command, string kind)
        => fixture.Run(() =>
    {
        using var scope = new Scope();
        if (kind is "md" or "csv") Open(scope, "a." + kind, "# a,b\n1,2");
        var pdf = Path.Combine(scope.Path, "a.pdf");
        File.WriteAllBytes(pdf, PdfTextSelectionE2ETests.CreateFixturePdf());
        scope.Dialogs.OpenPaths = [pdf];
        scope.Dialogs.Query = new GrepQuery("needle", scope.Path, "*.txt", true, false, false);
        Assert.True(Editor(scope).TextArea.Focus());
        scope.Model.OpenCommandPaletteCommand.Execute(null);
        Settle(scope);
        scope.Model.CommandPaletteQuery = command;
        Assert.Equal(command, scope.Model.SelectedPaletteCommand!.Title);
        var input = scope.Window.FindControl<TextBox>("CommandPaletteInput")!;

        input.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Source = input, Key = Key.Enter });
        for (var round = 0; round < 10; round++)
        {
            Pump(Task.Delay(20));
            Settle(scope);
        }

        var focused = Assert.IsAssignableFrom<Control>(scope.Window.FocusManager!.GetFocusedElement());
        Assert.True(focused.IsEffectivelyVisible, focused.ToString());
        Assert.NotSame(input, focused);
        foreach (var tab in scope.Model.Tabs.OfType<PdfDocumentViewModel>().ToArray()) tab.Dispose();
    });

    [Theory]
    [InlineData("one")]
    [InlineData("all")]
    [InlineData("typing")]
    [InlineData("cut")]
    [InlineData("paste")]
    [InlineData("drop")]
    [InlineData("indent")]
    public void UndoRestoresBookmarksAfterEditsMadeOnScreen(string route) => fixture.Run(() =>
    {
        using var scope = new Scope();
        var document = Open(scope, "a.txt", "aa\nbb\ncc");
        document.Bookmarks.Toggle(2);
        document.Bookmarks.Toggle(3);
        var editor = Editor(scope);

        if (route == "typing")
        {
            editor.Select(0, 6);
            editor.TextArea.Focus();
            editor.TextArea.PerformTextInput("z");
        }
        else if (route == "cut")
        {
            editor.Select(0, 3);
            editor.Cut();
        }
        else if (route == "paste")
        {
            Pump(scope.Window.Clipboard!.SetTextAsync("x\ny\n"));
            editor.CaretOffset = 0;
            editor.Paste();
        }
        else if (route == "drop")
        {
            scope.Model.Options.EnableTextDragDrop = true;
            Settle(scope);
            using var data = new DataTransfer();
            data.Add(DataTransferItem.CreateText("x\ny\n"));
            var point = new Point(1, 1);
            editor.TextArea.RaiseEvent(new DragEventArgs(DragDrop.DragOverEvent, data, editor.TextArea, point, KeyModifiers.None)
            {
                DragEffects = DragDropEffects.Copy,
            });
            editor.TextArea.RaiseEvent(new DragEventArgs(DragDrop.DropEvent, data, editor.TextArea, point, KeyModifiers.None)
            {
                DragEffects = DragDropEffects.Copy,
            });
        }
        else if (route == "indent")
        {
            editor.CaretOffset = 0;
            editor.TextArea.Focus();
            editor.TextArea.PerformTextInput("\n");
        }
        else
        {
            var panel = (SearchPanel)typeof(MainWindow)
                .GetField("_searchPanel", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .GetValue(scope.Window)!;
            panel.Open();
            panel.IsReplaceMode = true;
            panel.UseRegex = true;
            panel.SearchPattern = route == "one" ? "bb\\ncc" : "\\n(bb|cc)";
            panel.ReplacePattern = "z";
            Settle(scope);
            if (route == "one")
            {
                panel.FindNext(0);
                panel.ReplaceNext();
            }
            else
            {
                panel.ReplaceAll();
            }
        }
        Settle(scope);
        var after = document.Bookmarks.Lines.ToArray();
        Assert.NotEqual([2, 3], after);

        for (var round = 0; round < 2; round++)
        {
            document.EditorDocument.UndoStack.Undo();
            Assert.Equal("aa\nbb\ncc", document.Text.ReplaceLineEndings("\n"));
            Assert.Equal([2, 3], document.Bookmarks.Lines);
            document.EditorDocument.UndoStack.Redo();
            Assert.Equal(after, document.Bookmarks.Lines);
        }
    });

    [Theory]
    [InlineData("cell")]
    [InlineData("rows")]
    [InlineData("insert")]
    [InlineData("columns")]
    [InlineData("paste")]
    [InlineData("clear")]
    [InlineData("addcolumn")]
    [InlineData("fill")]
    [InlineData("sort")]
    public async Task UndoRestoresBookmarksAfterCsvEdits(string operation)
    {
        const string Source = "a,b\n\"c\nc\",d\ne,f\ng,h";
        var token = TestContext.Current.CancellationToken;
        var document = new DocumentViewModel("test.csv", _ => Task.CompletedTask);
        document.Load(Path.Combine(Path.GetTempPath(), "marks.csv"),
            new Fumilume.Models.TextDocumentContent(Source, document.Encoding, "\n"));
        document.Bookmarks.Toggle(2);
        document.Bookmarks.Toggle(4);
        document.Bookmarks.Toggle(5);

        if (operation == "cell")
        {
            Assert.True(document.TryUpdateCsvCell(Source, 1, 0, "x"));
        }
        else
        {
            var edit = await (operation switch
            {
                "rows" => document.PrepareCsvStructureEditAsync(Source, CsvTableOperation.DeleteRows, 1, 2, token),
                "insert" => document.PrepareCsvStructureEditAsync(Source, CsvTableOperation.InsertRows, 1, 2, token),
                "columns" => document.PrepareCsvStructureEditAsync(Source, CsvTableOperation.DeleteColumns, 0, 1, token),
                "paste" => document.PrepareCsvPasteAsync(Source, 1, 0, "1\t2\n3\t4", token),
                "addcolumn" => document.PrepareCsvStructureEditAsync(Source, CsvTableOperation.InsertColumns, 2, 1, token),
                "fill" => document.PrepareCsvFillAsync(Source, new CsvCellRange(1, 0, 3, 1), true, token),
                "sort" => document.PrepareCsvSortAsync(Source, 0, true, false, token),
                _ => document.PrepareCsvClearAsync(Source, new CsvCellRange(1, 0, 2, 2), token),
            });
            Assert.True(document.TryApplyPreparedCsvEdit(edit!));
        }
        var after = document.Bookmarks.Lines.ToArray();
        var edited = document.Text;

        for (var round = 0; round < 2; round++)
        {
            document.EditorDocument.UndoStack.Undo();
            Assert.Equal(Source, document.Text);
            Assert.Equal([2, 4, 5], document.Bookmarks.Lines);
            document.EditorDocument.UndoStack.Redo();
            Assert.Equal(edited, document.Text);
            Assert.Equal(after, document.Bookmarks.Lines);
        }
    }

    [Theory]
    [InlineData(EditorCommandId.AppendCsvRow)]
    [InlineData(EditorCommandId.AppendCsvColumn)]
    public void UndoRestoresBookmarksAfterCsvAppends(EditorCommandId command) => fixture.Run(() =>
    {
        const string Source = "a,b\n\"c\nc\",d\ne,f";
        using var scope = new Scope();
        var document = Open(scope, "a.csv", Source);
        document.Bookmarks.Toggle(2);
        document.Bookmarks.Toggle(4);

        Pump(scope.Model.RunEditorCommandCommand.ExecuteAsync(command));
        Settle(scope);
        var edited = document.Text;
        var after = document.Bookmarks.Lines.ToArray();
        Assert.NotEqual(Source, edited);

        for (var round = 0; round < 2; round++)
        {
            document.EditorDocument.UndoStack.Undo();
            Assert.Equal(Source, document.Text);
            Assert.Equal([2, 4], document.Bookmarks.Lines);
            document.EditorDocument.UndoStack.Redo();
            Assert.Equal(edited, document.Text);
            Assert.Equal(after, document.Bookmarks.Lines);
        }
    });

    [Fact]
    public void ReloadingTheSameFileKeepsTheBookmarksOnTheirLines()
    {
        var path = Path.Combine(Path.GetTempPath(), "reload-marks.txt");
        var document = new DocumentViewModel("test.txt", _ => Task.CompletedTask);
        document.Load(path, new Fumilume.Models.TextDocumentContent("a\nb\nc", document.Encoding, "\n"));
        document.Bookmarks.Toggle(2);

        document.Load(path, new Fumilume.Models.TextDocumentContent("x\na\nb\nc", document.Encoding, "\n"));

        Assert.Equal([3], document.Bookmarks.Lines);
    }
}
