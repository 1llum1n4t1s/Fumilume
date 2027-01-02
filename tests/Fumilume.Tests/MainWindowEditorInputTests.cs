using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.TextInput;
using Avalonia.Input.Platform;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using AvaloniaEdit.Indentation.CSharp;
using AvaloniaEdit.Search;
using Fumilume.Models;
using Fumilume.Services;
using Fumilume.ViewModels;
using Fumilume.Views;
using static Fumilume.Tests.MainWindowTestKit;

namespace Fumilume.Tests;

[Collection(HeadlessAppCollection.Name)]
public sealed class MainWindowEditorInputTests(HeadlessAppFixture fixture)
{
    [Fact]
    public void KeysAreTranslatedIntoStepsOnceEach() => fixture.Run(() =>
    {
        using var scope = new WindowScope();
        var editor = scope.Window.FindControl<TextEditor>("Editor");
        Assert.NotNull(editor);
        editor.Focus();
        Dispatcher.UIThread.RunJobs();

        scope.ViewModel.ToggleMacroRecordingCommand.Execute(null);
        TypeInto(editor, "ab");
        PressKey(editor, Key.Enter);
        TypeInto(editor, "c");
        PressKey(editor, Key.Left, KeyModifiers.Shift);
        PressKey(editor, Key.Back);
        PressKey(editor, Key.Home, KeyModifiers.Control);
        scope.ViewModel.ToggleMacroRecordingCommand.Execute(null);

        var steps = scope.ViewModel.RecordedSteps;

        Assert.Equal(
            [
                MacroStepKind.InsertText,
                MacroStepKind.InsertNewLine,
                MacroStepKind.InsertText,
                MacroStepKind.MoveCaret,
                MacroStepKind.DeleteBack,
                MacroStepKind.MoveCaret,
            ],
            steps.Select(step => step.Kind));
        Assert.Equal("ab", steps[0].Text);
        Assert.Equal("c", steps[2].Text);
        Assert.Equal(MacroMotion.CharacterLeft, steps[3].Motion);
        Assert.True(steps[3].ExtendSelection);
        Assert.Equal(MacroMotion.DocumentStart, steps[5].Motion);
    });

    [Fact]
    public void AKeyIsRecordedExactlyWhenItActsInTheBody() => fixture.Run(() =>
    {
        using var scope = new WindowScope();
        scope.Window.Show();
        var editor = scope.Window.FindControl<TextEditor>("Editor")!;
        var document = scope.ViewModel.Documents.Single();
        var mismatches = new List<string>();
        var acted = 0;
        Key[] keys = [Key.Left, Key.Right, Key.Up, Key.Down, Key.Home, Key.End, Key.Back, Key.Delete, Key.Enter];
        foreach (var key in keys)
        {
            for (var bits = 0; bits < 16; bits++)
            {
                var modifiers = (KeyModifiers)bits;
                var selectsRectangle = modifiers.HasFlag(KeyModifiers.Alt | KeyModifiers.Shift)
                    && key is Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End;
                if (selectsRectangle) continue;

                document.Text = "abc def ghi\njkl mno pqr\nstu vwx yz0";
                editor.TextArea.ClearSelection();
                editor.CaretOffset = 18;
                editor.TextArea.Focus();
                Dispatcher.UIThread.RunJobs();
                var before = (editor.Text, editor.CaretOffset, editor.SelectionStart, editor.SelectionLength);

                scope.ViewModel.ToggleMacroRecordingCommand.Execute(null);
                PressKey(editor, key, modifiers);
                var recorded = scope.ViewModel.RecordedStepCount;
                scope.ViewModel.ToggleMacroRecordingCommand.Execute(null);

                var changed = before != (editor.Text, editor.CaretOffset, editor.SelectionStart, editor.SelectionLength);
                if (changed) acted++;
                if (changed != (recorded > 0)) mismatches.Add($"{modifiers}+{key}: acted={changed} steps={recorded}");
            }
        }

        Assert.True(acted > 10, $"acted {acted}");
        Assert.True(mismatches.Count == 0, string.Join(Environment.NewLine, mismatches));
    });

    [Fact]
    public void ReplayingTheRecordedStepsRebuildsTheText() => fixture.Run(() =>
    {
        using var scope = new WindowScope();
        var editor = scope.Window.FindControl<TextEditor>("Editor");
        Assert.NotNull(editor);
        var document = scope.ViewModel.Documents.Single();
        editor.Focus();
        Dispatcher.UIThread.RunJobs();

        scope.ViewModel.ToggleMacroRecordingCommand.Execute(null);
        TypeInto(editor, "ab");
        PressKey(editor, Key.Enter);
        TypeInto(editor, "c");
        scope.ViewModel.ToggleMacroRecordingCommand.Execute(null);

        document.Text = string.Empty;
        document.CaretIndex = 0;
        Dispatcher.UIThread.RunJobs();

        scope.ViewModel.RunMacroCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal($"ab{Environment.NewLine}c", document.Text);
    });

    [Fact]
    public void NothingIsRecordedWhileRecordingIsOff() => fixture.Run(() =>
    {
        using var scope = new WindowScope();
        var editor = scope.Window.FindControl<TextEditor>("Editor");
        Assert.NotNull(editor);
        editor.Focus();
        Dispatcher.UIThread.RunJobs();

        TypeInto(editor, "abc");
        PressKey(editor, Key.Left);

        Assert.Equal(0, scope.ViewModel.RecordedStepCount);
        Assert.False(scope.ViewModel.IsRecordingMacro);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ImePreeditIsDrawnWithoutEditingTheDocument(bool dark) => fixture.Run(() =>
    {
        using var scope = new WindowScope();
        scope.Window.RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light;
        var editor = scope.Window.FindControl<TextEditor>("Editor")!;
        editor.Focus();
        Dispatcher.UIThread.RunJobs();
        var client = RequestImeClient(editor);
        Assert.True(client.SupportsPreedit);
        var initialCaret = client.CursorRectangle;
        var version = editor.Document.Version;
        scope.ViewModel.ToggleMacroRecordingCommand.Execute(null);

        client.SetPreeditText("にほんご", 2);
        Assert.NotEmpty(DrawPreedit(editor).Children);
        var preeditBackground = Assert.IsType<GeometryDrawing>(DrawPreedit(editor).Children[0]);
        Assert.Equal(Color.Parse(dark ? "#242528" : "#FBFBFC"),
            Assert.IsAssignableFrom<ISolidColorBrush>(preeditBackground.Brush).Color);
        var foreground = Assert.IsAssignableFrom<ISolidColorBrush>(editor.Foreground).Color;
        Assert.True(ContrastRatio(foreground, Assert.IsAssignableFrom<ISolidColorBrush>(preeditBackground.Brush).Color) >= 4.5);

        scope.Window.RequestedThemeVariant = dark ? ThemeVariant.Light : ThemeVariant.Dark;
        Dispatcher.UIThread.RunJobs();
        var switchedBackground = Assert.IsType<GeometryDrawing>(DrawPreedit(editor).Children[0]);
        Assert.Equal(Color.Parse(dark ? "#FBFBFC" : "#242528"),
            Assert.IsAssignableFrom<ISolidColorBrush>(switchedBackground.Brush).Color);
        Assert.True(client.CursorRectangle.X > initialCaret.X);
        Assert.Equal("", editor.Text);
        Assert.Same(version, editor.Document.Version);
        Assert.False(editor.Document.UndoStack.CanUndo);
        Assert.Equal(0, scope.ViewModel.RecordedStepCount);

        client.SetPreeditText("日本語", 1);
        Assert.NotEmpty(DrawPreedit(editor).Children);
        client.SetPreeditText(null, null);
        Assert.Empty(DrawPreedit(editor).Children);
        Assert.Equal(initialCaret, client.CursorRectangle);
        Assert.Equal("", editor.Text);

        client.SetPreeditText("日本語", 3);
        TypeInto(editor, "日本語");
        Assert.Empty(DrawPreedit(editor).Children);
        Assert.Equal("日本語", editor.Text);
        Assert.Equal(1, scope.ViewModel.RecordedStepCount);
        editor.Undo();
        Assert.Equal("", editor.Text);
    });

    [Fact]
    public void ImePreeditClearsOnDocumentAndFocusChanges() => fixture.Run(() =>
    {
        using var scope = new WindowScope();
        var editor = scope.Window.FindControl<TextEditor>("Editor")!;
        editor.Focus();
        Dispatcher.UIThread.RunJobs();
        var client = RequestImeClient(editor);
        client.SetPreeditText("未確定", int.MaxValue);
        Assert.NotEmpty(DrawPreedit(editor).Children);
        scope.ViewModel.NewDocumentCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        Assert.Empty(DrawPreedit(editor).Children);
        Assert.All(scope.ViewModel.Documents, document => Assert.Equal("", document.Text));

        Assert.True(editor.TextArea.Focus());
        Dispatcher.UIThread.RunJobs();
        Assert.True(editor.TextArea.IsFocused);
        client = RequestImeClient(editor);
        client.SetPreeditText("入力中", -1);
        Assert.NotEmpty(DrawPreedit(editor).Children);
        scope.ViewModel.OpenCommandPaletteCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        Assert.Empty(DrawPreedit(editor).Children);
    });

    private static TextInputMethodClient RequestImeClient(TextEditor editor)
    {
        var args = new TextInputMethodClientRequestedEventArgs
        {
            RoutedEvent = InputElement.TextInputMethodClientRequestedEvent,
        };
        editor.TextArea.RaiseEvent(args);
        return Assert.IsAssignableFrom<TextInputMethodClient>(args.Client);
    }

    private static DrawingGroup DrawPreedit(TextEditor editor)
    {
        var layer = editor.GetVisualDescendants().OfType<Control>().Single(control => control.Name == "EditorPreeditLayer");
        var drawing = new DrawingGroup();
        using (var context = drawing.Open())
            layer.Render(context);
        return drawing;
    }

    private static void TypeInto(TextEditor editor, string text)
    {
        editor.TextArea.RaiseEvent(new TextInputEventArgs
        {
            RoutedEvent = InputElement.TextInputEvent,
            Source = editor.TextArea,
            Text = text,
        });
        Dispatcher.UIThread.RunJobs();
    }
}
