using System.Diagnostics;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using AvaloniaEdit.Editing;
using AvaloniaEdit.Search;
using Fumilume.Models;
using Fumilume.Services;
using Fumilume.ViewModels;
using Fumilume.Views;
using static Fumilume.Tests.MainWindowE2ETestHelper;

namespace Fumilume.Tests;

[Collection(HeadlessAppCollection.Name)]
public sealed class MacroReplayTests(HeadlessAppFixture fixture)
{
    private sealed record State(string Text, int Caret, int Column, string Selection, bool Overstrike);

    private sealed class Harness : IDisposable
    {
        private readonly TemporaryStorage _storage = new();

        public Harness(bool show = true)
        {
            Window = new MainWindow(new AppSettings { RestoreSession = false, CheckUpdatesOnStartup = false });
            Model = (MainWindowViewModel)Window.DataContext!;
            typeof(MainWindowViewModel).GetField("_dialogs", BindingFlags.NonPublic | BindingFlags.Instance)!
                .SetValue(Model, Dialogs);
            if (show)
            {
                Window.Show();
            }

            Dispatcher.UIThread.RunJobs();
        }

        public MainWindow Window { get; }

        public MainWindowViewModel Model { get; }

        public Dialogs Dialogs { get; } = new();

        public TextEditor Editor => Window.FindControl<TextEditor>("Editor")!;

        public TextArea Area => Editor.TextArea;

        public DocumentViewModel Document => Model.SelectedDocument!;

        public SearchPanel Panel => (SearchPanel)typeof(MainWindow)
            .GetField("_searchPanel", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(Window)!;

        public void Load(string name, string text, string newLine = "\n")
        {
            var path = Path.Combine(_storage.Path, name);
            File.WriteAllText(path, text);
            Document.Load(path, new TextDocumentContent(text, Document.Encoding, newLine));
            Dispatcher.UIThread.RunJobs();
            Window.UpdateLayout();
        }

        public void Reset(string text, int caret, bool overstrike = false)
        {
            Area.ClearSelection();
            Area.Document.Text = text;
            Area.Document.UndoStack.ClearAll();
            Area.OverstrikeMode = overstrike;
            Area.Caret.Offset = text.Length;
            Area.Caret.Offset = 0;
            Area.Caret.Offset = caret;
            Area.ClearSelection();
            Area.Focus();
            Dispatcher.UIThread.RunJobs();
            Window.UpdateLayout();
        }

        public State State() => new(
            Area.Document.Text,
            Area.Caret.Offset,
            Area.Caret.VisualColumn,
            string.Join(';', Area.Selection.IsEmpty ? [] : Area.Selection.Segments.Select(s => $"{s.StartOffset}-{s.EndOffset}")),
            Area.OverstrikeMode);

        public void Press(Key key, KeyModifiers modifiers = KeyModifiers.None, InputElement? target = null)
        {
            target ??= Area;
            target.RaiseEvent(new KeyEventArgs
            {
                RoutedEvent = InputElement.KeyDownEvent,
                Source = target,
                Key = key,
                KeyModifiers = modifiers,
            });
            Dispatcher.UIThread.RunJobs();
        }

        public void Record(Action action)
        {
            Model.ToggleMacroRecordingCommand.Execute(null);
            action();
            Model.ToggleMacroRecordingCommand.Execute(null);
        }

        public void Play()
        {
            if (Model.HasRecordedMacro)
            {
                Pump(Model.RunMacroCommand.ExecuteAsync(null));
            }
        }

        public void Play(params MacroStep[] steps)
            => Pump(Model.RunSavedMacroCommand.ExecuteAsync(new KeyboardMacro { Name = "test", Steps = [.. steps] }));

        public void Dispose()
        {
            foreach (var document in Model.Documents)
            {
                document.MarkSaved(Path.Combine(_storage.Path, "closed.txt"));
            }

            Model.Options.RestoreSession = false;
            Window.Close();
            Dispatcher.UIThread.RunJobs();
            _storage.Dispose();
        }
    }

    private const int RandomRuns = 2;
    private const KeyModifiers Shift = KeyModifiers.Shift;
    private const KeyModifiers Control = KeyModifiers.Control;

    private static readonly (Key Key, KeyModifiers Modifiers)[] Keys =
    [
        .. new[] { Key.Left, Key.Right, Key.Up, Key.Down, Key.Home, Key.End }
            .SelectMany(key => new[] { (key, KeyModifiers.None), (key, Shift) }),
        (Key.Left, Control), (Key.Right, Control), (Key.Left, Control | Shift), (Key.Right, Control | Shift),
        (Key.Home, Control), (Key.End, Control), (Key.Home, Control | Shift), (Key.End, Control | Shift),
        (Key.Back, KeyModifiers.None), (Key.Back, Shift), (Key.Back, Control),
        (Key.Delete, KeyModifiers.None), (Key.Delete, Control),
        (Key.Enter, KeyModifiers.None), (Key.Enter, Shift), (Key.Tab, KeyModifiers.None), (Key.Tab, Shift),
        (Key.A, Control), (Key.D, Control), (Key.Insert, KeyModifiers.None),
    ];

    private static readonly string[] Typed = ["a", "b", " ", "(", "{", "}", "あ", "😀", "x", "漢字変換", "済"];

    private const string Source = "class C\n{\n    int  alpha = 1; // 全角の行\n\tif (a)\n\n{ \"k\": [1, 2] }\n"
        + "😀z é\n        return;\n}\nlast";

    private static string LongSource => Source + "\n" + string.Concat(Enumerable.Repeat("word ", 60)) + "\nshort\n"
        + string.Concat(Enumerable.Repeat("語句 ", 60));

    [Theory]
    [InlineData("plain", 0)]
    [InlineData("wrap", 1)]
    [InlineData("virtual", 2)]
    [InlineData("overstrike", 3)]
    [InlineData("spaces", 4)]
    [InlineData("csharp", 5)]
    [InlineData("json", 6)]
    [InlineData("widening", 7)]
    public void RandomKeysReplayLikeTheScreenAndUndoAtOnce(string setting, int salt) => fixture.Run(() =>
    {
        using var harness = new Harness();
        harness.Model.Options.WordWrap = setting is "wrap" or "widening";
        harness.Model.Options.ConvertTabsToSpaces = setting is "spaces" or "csharp" or "json";
        var name = setting switch { "csharp" => "a.cs", "json" => "a.json", _ => "a.txt" };
        var newLine = salt % 2 == 0 ? "\n" : "\r\n";
        var source = setting == "widening"
            ? LongSource + string.Concat(Enumerable.Repeat("\n" + string.Concat(Enumerable.Repeat("長い行 word ", 6)), 99 - LongSource.Count(c => c == '\n') - 1))
            : LongSource;
        var text = source.Replace("\n", newLine, StringComparison.Ordinal);
        harness.Load(name, text, newLine);
        harness.Editor.Options.EnableVirtualSpace = setting == "virtual";
        var overstrike = setting == "overstrike";

        for (var seed = 0; seed < RandomRuns; seed++)
        {
            var random = new Random(seed * 31 + salt);
            var start = harness.Area.Document.GetLineByNumber(1).Offset;
            harness.Reset(text, start, overstrike);
            var caret = harness.Area.Document.GetLineByNumber(random.Next(harness.Area.Document.LineCount) + 1);
            var offset = caret.Offset + (random.Next(3) == 0 ? caret.Length : 0);
            harness.Reset(text, offset, overstrike);
            var actions = Enumerable.Range(0, 14)
                .Select(_ => random.Next(5) == 0
                    ? "Text:" + Typed[random.Next(Typed.Length)]
                    : Keys[random.Next(Keys.Length)] is var (key, modifiers) ? $"{(int)modifiers}+{key}" : "")
                .ToList();

            var (screen, replayed) = Compare(harness, text, offset, overstrike, actions);

            if (screen != replayed)
            {
                for (var index = actions.Count - 1; index >= 0; index--)
                {
                    var shorter = actions.Where((_, at) => at != index).ToList();
                    var (left, right) = Compare(harness, text, offset, overstrike, shorter);
                    if (left != right)
                    {
                        actions = shorter;
                    }
                }

                (screen, replayed) = Compare(harness, text, offset, overstrike, actions);
                Assert.Fail($"seed {seed} {setting} @{offset} {string.Join(' ', actions)} steps {string.Join(' ', harness.Model.RecordedSteps.Select(s => $"{s.Kind}/{s.Motion}/{s.ExtendSelection}/{s.Text}"))}\n"
                    + $"screen {screen.Caret}/{screen.Column}/{screen.Selection}/{screen.Overstrike} replay {replayed.Caret}/{replayed.Column}/{replayed.Selection}/{replayed.Overstrike} sameText {screen.Text == replayed.Text}\n"
                    + $"[{screen.Text[..Math.Min(150, screen.Text.Length)]}]\n[{replayed.Text[..Math.Min(150, replayed.Text.Length)]}]");
            }

            harness.Reset(text, offset, overstrike);
            harness.Play();
            if (harness.Area.Document.UndoStack.CanUndo)
            {
                harness.Area.Document.UndoStack.Undo();
                Assert.True(text == harness.Area.Document.Text, $"seed {seed} undo {string.Join(' ', actions)}");
                Assert.False(harness.Area.Document.UndoStack.CanUndo);
            }
        }
    });

    private static void Perform(Harness harness, string token)
    {
        if (token.StartsWith("Command:", StringComparison.Ordinal))
        {
            Pump(harness.Model.RunEditorCommandCommand.ExecuteAsync(Enum.Parse<EditorCommandId>(token[8..])));
            Dispatcher.UIThread.RunJobs();
            return;
        }

        if (token.StartsWith("Text:", StringComparison.Ordinal))
        {
            harness.Area.PerformTextInput(token[5..]);
            Dispatcher.UIThread.RunJobs();
            return;
        }

        var parts = token.Split('+');
        harness.Press(Enum.Parse<Key>(parts[^1]),
            parts.Length == 2 ? Enum.Parse<KeyModifiers>(parts[0]) : KeyModifiers.None);
    }

    private static (State Screen, State Replayed) Compare(
        Harness harness, string text, int offset, bool overstrike, List<string> actions)
    {
        harness.Reset(text, offset, overstrike);
        harness.Record(() => actions.ForEach(token => Perform(harness, token)));
        var screen = harness.State();
        harness.Reset(text, offset, overstrike);
        harness.Play();
        return (screen, harness.State());
    }

    [Fact]
    public void EachReportedCaseReplaysLikeTheScreen() => fixture.Run(() =>
    {
        (string Text, int Caret, string Script)[] cases =
        [
            ("a\r\nb", 1, "Text:x"),
            ("    a\n    b", 9, "Shift+Tab Text:x"),
            ("a\nb\nc", 0, "Shift+Down Shift+Down Tab"),
            ("    indented", 12, "Home Text:x Home Text:y"),
            ("abcdefgh\nab\nabcdefgh", 6, "Down Down Text:x Up Up Text:y"),
            ("foo.bar(baz) qux", 0, "Control+Right Control+Right Text:x Control+Left Text:y"),
            ("\tab\n全角全角\nabcdefgh", 3, "Down Text:x Down Text:y"),
            ("😀z\nab", 5, "Shift+Up Delete Text:X"),
            ("😀z\na", 5, "Up Text:X"),
            ("a\n😀z", 1, "Down Text:X"),
            ("a\r\n😀z", 1, "Down Text:X"),
            ("a\n😀z", 1, "Shift+Down Delete Text:X"),
            ("a\néz", 1, "Down Text:X"),
        ];
        using var harness = new Harness();
        foreach (var (text, caret, script) in cases)
        {
            var newLine = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
            harness.Load("a.txt", text, newLine);
            harness.Reset(text, caret);
            harness.Record(() =>
            {
                foreach (var token in script.Split(' '))
                {
                    Perform(harness, token);
                }
            });
            var screen = harness.State();

            harness.Reset(text, caret);
            harness.Play();

            Assert.Equal(screen, harness.State());
            Assert.NotEqual(text, screen.Text);
            if (newLine == "\r\n")
            {
                Assert.DoesNotContain('\n', screen.Text.Replace("\r\n", string.Empty, StringComparison.Ordinal));
            }
        }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RandomEditCommandsReplayLikeTheScreen(bool virtualSpace) => fixture.Run(() =>
    {
        EditorCommandId[] commands =
        [
            .. Enum.GetValues<EditorCommandId>().Where(id => id < EditorCommandId.InsertDate
                && id is not EditorCommandId.FormatDocument),
        ];
        using var harness = new Harness();
        harness.Load("a.txt", LongSource);
        harness.Editor.Options.EnableVirtualSpace = virtualSpace;

        for (var seed = 0; seed < (virtualSpace ? RandomRuns * 5 : RandomRuns * 2); seed++)
        {
            var random = new Random(seed);
            harness.Reset(LongSource, 0);
            var line = harness.Area.Document.GetLineByNumber(random.Next(harness.Area.Document.LineCount) + 1);
            var offset = line.Offset + random.Next(line.Length + 1);
            var actions = Enumerable.Range(0, 8)
                .Select(_ => random.Next(6) switch
                {
                    0 => "Text:" + Typed[random.Next(Typed.Length)],
                    1 => "Command:" + commands[random.Next(commands.Length)],
                    _ => Keys[random.Next(Keys.Length)] is var (key, modifiers) ? $"{(int)modifiers}+{key}" : "",
                })
                .ToList();

            var (screen, replayed) = Compare(harness, LongSource, offset, false, actions);

            Assert.True(screen == replayed, $"seed {seed} @{offset} {string.Join(' ', actions)}\n{screen}\n{replayed}");
        }
    });

    [Fact]
    public void TypingAfterAnEmptyBackwardSelectionReplaysLikeTheScreen() => fixture.Run(() =>
    {
        using var harness = new Harness();
        harness.Load("a.txt", "abc\ndef");

        var (screen, replayed) = Compare(harness, "abc\ndef", 0, false, ["2+A", "6+Home", "Text: ", "Text: "]);

        Assert.Equal(screen, replayed);
    });

    [Fact]
    public void TypingAfterAnEditCommandInVirtualSpaceAddsNoPadding() => fixture.Run(() =>
    {
        using var harness = new Harness();
        harness.Load("a.txt", "a\nlonger line");
        harness.Editor.Options.EnableVirtualSpace = true;
        harness.Reset("a\nlonger line", 0);
        harness.Press(Key.A, Control);

        Perform(harness, "Command:DeleteLine");
        harness.Area.PerformTextInput("x");

        Assert.Equal("x", harness.Area.Document.Text);
    });

    [Fact]
    public void TheEditorMenuActionsAreRecordedOrReported() => fixture.Run(() =>
    {
        using var harness = new Harness();
        harness.Load("a.txt", "abc");
        harness.Reset("abc", 0);

        harness.Record(() =>
        {
            harness.Editor.SelectAll();
            harness.Editor.Cut();
            Dispatcher.UIThread.RunJobs();
        });

        Assert.Equal(MacroStepKind.SelectAll, Assert.Single(harness.Model.RecordedSteps).Kind);
    });

    [Fact]
    public void RandomSearchActionsReplayLikeTheScreen() => fixture.Run(() =>
    {
        const string text = "one two One\nonetwo two\nTWO one\n(one) o.e";
        string[] patterns = ["", "o", "one", "two", "One", "o.e", "(", "^two", "e$", "zzz"];
        using var harness = new Harness();
        harness.Load("a.txt", text);
        harness.Reset(text, 0);
        harness.Press(Key.F, Control);
        var panel = harness.Panel;
        var box = panel.GetVisualDescendants().OfType<TextBox>().First(candidate => candidate.Name == "PART_searchTextBox");

        for (var seed = 0; seed < RandomRuns * 3; seed++)
        {
            var random = new Random(seed);
            panel.Close();
            panel.SearchPattern = patterns[random.Next(patterns.Length)];
            panel.MatchCase = false;
            panel.UseRegex = false;
            panel.WholeWords = false;
            var caret = random.Next(text.Length + 1);
            harness.Reset(text, caret);
            panel.Open();
            Dispatcher.UIThread.RunJobs();
            harness.Window.UpdateLayout();
            box = panel.GetVisualDescendants().OfType<TextBox>().First(candidate => candidate.Name == "PART_searchTextBox");
            harness.Reset(text, caret);
            var trail = new List<string>();

            harness.Record(() =>
            {
                for (var step = 0; step < 6; step++)
                {
                    var action = random.Next(11);
                    trail.Add($"{action}:{panel.SearchPattern}");
                    if (action >= 8)
                    {
                        harness.Area.Focus();
                    }
                    else
                    {
                        box.Focus();
                    }

                    switch (action)
                    {
                        case 0: box.Text = patterns[random.Next(patterns.Length)]; break;
                        case 1: panel.MatchCase = !panel.MatchCase; break;
                        case 2: panel.UseRegex = !panel.UseRegex; break;
                        case 3: panel.WholeWords = !panel.WholeWords; break;
                        case 4: harness.Press(Key.Enter, target: box); break;
                        case 5: harness.Press(Key.Enter, Shift, box); break;
                        case 6: harness.Press(Key.F3); break;
                        case 7: harness.Press(Key.F3, Shift); break;
                        case 8: harness.Press(Key.F, Control); break;
                        case 9: harness.Press(Key.H, Control); break;
                        default: harness.Press(Key.Right, Shift); break;
                    }

                    Dispatcher.UIThread.RunJobs();
                }
            });
            var screen = harness.State();

            panel.Close();
            harness.Reset(text, caret);
            harness.Play();

            var replayed = harness.State();
            Assert.True((screen.Caret, screen.Selection) == (replayed.Caret, replayed.Selection),
                $"seed {seed} @{caret} {string.Join(' ', trail)}\n{screen}\n{replayed}");
        }
    });

    [Fact]
    public void KeysInTheSearchBoxAreNotRecorded() => fixture.Run(() =>
    {
        using var harness = new Harness();
        harness.Load("a.txt", "abc\ndef");
        harness.Press(Key.F, Control);
        var box = harness.Panel.GetVisualDescendants().OfType<TextBox>().First();
        box.Text = "abcdef";
        Dispatcher.UIThread.RunJobs();
        box.Focus();
        box.CaretIndex = 3;
        var before = harness.State();

        harness.Record(() =>
        {
            foreach (var key in new[] { Key.Left, Key.Right, Key.Home, Key.End, Key.Tab })
            {
                harness.Press(key, target: box);
                box.Focus();
            }

            harness.Press(Key.A, Control, box);
        });

        Assert.Equal(before, harness.State());
        Assert.Empty(harness.Model.RecordedSteps);

        box.Focus();
        box.CaretIndex = 3;
        harness.Record(() =>
        {
            harness.Press(Key.Back, target: box);
            harness.Press(Key.Delete, target: box);
        });

        Assert.Equal(before.Text, harness.Area.Document.Text);
        Assert.All(harness.Model.RecordedSteps, step => Assert.Equal(MacroStepKind.FindAsTyped, step.Kind));

        harness.Reset("abc\ndef", 0);
        box.Focus();
        harness.Record(() => harness.Press(Key.Down, target: box));
        var screen = harness.Area.Caret.Offset;
        harness.Reset("abc\ndef", 0);
        harness.Play();

        Assert.Equal(screen, harness.Area.Caret.Offset);
    });

    [Fact]
    public void EveryRegisteredCommandIsRecordedOrReported() => fixture.Run(() =>
    {
        const string text = "    alpha beta\n\tgamma delta\nepsilon zeta\neta theta\n";
        using var harness = new Harness();
        harness.Load("a.txt", text);
        var handlers = new List<TextAreaInputHandler>();
        void Collect(ITextAreaInputHandler handler)
        {
            if (handler is TextAreaInputHandler input)
            {
                handlers.Add(input);
                foreach (var nested in input.NestedInputHandlers)
                {
                    Collect(nested);
                }
            }
        }

        Collect(harness.Area.DefaultInputHandler);
        var unsupported = new[] { AvaloniaEditCommands.ConvertToTitleCase };
        var commands = handlers
            .SelectMany(handler => handler.CommandBindings.Select(binding => binding.Command)
                .Concat(handler.KeyBindings.Select(binding => binding.Command).OfType<AvaloniaEdit.RoutedCommand>()))
            .Concat(harness.Panel.CommandBindings.Select(binding => binding.Command))
            .Distinct()
            .Except(unsupported)
            .Except([ApplicationCommands.Delete])
            .ToList();
        Assert.Contains(AvaloniaEditCommands.DeleteLine, commands);
        var missed = new List<string>();

        void Check(string name, Action action)
        {
            harness.Reset(text, 0);
            harness.Area.Selection = Selection.Create(harness.Area, 20, 24);
            harness.Area.Caret.Offset = 24;
            harness.Area.Document.Insert(0, "!");
            harness.Area.Document.Remove(0, 1);
            harness.Area.Focus();
            var before = harness.State();
            harness.Model.ToggleMacroRecordingCommand.Execute(null);
            harness.Model.StatusMessage = string.Empty;
            action();
            Dispatcher.UIThread.RunJobs();
            if (harness.State() != before && harness.Model.RecordedStepCount == 0
                && !harness.Model.StatusMessage.Contains("記録できません", StringComparison.Ordinal))
            {
                missed.Add(name);
            }

            harness.Model.ToggleMacroRecordingCommand.Execute(null);
        }

        foreach (var command in commands)
        {
            Check(command.Name, () => command.Execute(null, harness.Area));
        }

        foreach (var binding in handlers.SelectMany(handler => handler.KeyBindings).ToList())
        {
            Check($"{binding.Gesture}", () => harness.Press(binding.Gesture.Key, binding.Gesture.KeyModifiers));
        }

        foreach (var (key, modifiers) in Keys)
        {
            Check($"{modifiers}+{key}", () => harness.Press(key, modifiers));
        }

        Check("Control+Z", () => harness.Press(Key.Z, Control));
        Check("Control+Y", () => harness.Press(Key.Y, Control));
        Check("UndoCommand", () => harness.Model.UndoCommand.Execute(null));

        Assert.Empty(missed);
    });

    [Fact]
    public void UndoRedoAndGoToLineAreReportedAndNotRecorded() => fixture.Run(() =>
    {
        using var harness = new Harness();
        harness.Load("a.txt", "a\nb\nc");
        harness.Area.Document.Insert(0, "x");
        harness.Dialogs.LineNumber = 3;
        harness.Model.ToggleMacroRecordingCommand.Execute(null);

        foreach (var (command, reason) in new (Action, string)[]
        {
            (() => harness.Model.UndoCommand.Execute(null), "元に戻す"),
            (() => harness.Model.RedoCommand.Execute(null), "元に戻す"),
            (() => Pump(harness.Model.GoToLineCommand.ExecuteAsync(null)), "行番号"),
        })
        {
            harness.Model.StatusMessage = string.Empty;
            command();
            Assert.Contains("記録できません", harness.Model.StatusMessage);
            Assert.Contains(reason, harness.Model.StatusMessage);
        }

        Assert.Empty(harness.Model.RecordedSteps);
    });

    [Fact]
    public void StepsSavedBeforeThisVersionStillRun() => fixture.Run(() =>
    {
        using var harness = new Harness();
        harness.Load("a.txt", "x\r\ny", "\r\n");
        harness.Reset("x\r\ny", 1);

        harness.Play(new MacroStep { Kind = MacroStepKind.InsertText, Text = "a\nb" });
        Assert.Equal("xa\r\nb\r\ny", harness.Area.Document.Text);

        harness.Reset("x\r\ny", 0);
        harness.Area.Selection = Selection.Create(harness.Area, 0, 4);
        harness.Area.Caret.Offset = 4;
        harness.Play(new MacroStep { Kind = MacroStepKind.Indent });
        Assert.Equal("\tx\r\n\ty", harness.Area.Document.Text);
    });

    [Fact]
    public void AWindowThatWasNeverShownReplaysTheSame() => fixture.Run(() =>
    {
        MacroStep[] steps =
        [
            new() { Kind = MacroStepKind.MoveCaret, Motion = MacroMotion.LineEnd },
            new() { Kind = MacroStepKind.InsertText, Text = "!" },
            new() { Kind = MacroStepKind.MoveCaret, Motion = MacroMotion.LineDown },
            new() { Kind = MacroStepKind.MoveCaret, Motion = MacroMotion.LineStart },
            new() { Kind = MacroStepKind.DeleteForward },
            new() { Kind = MacroStepKind.FindNext, Text = "c" },
            new() { Kind = MacroStepKind.InsertTab },
        ];
        var results = new List<(string, int)>();
        foreach (var show in new[] { true, false })
        {
            using var harness = new Harness(show);
            harness.Document.Load(Path.Combine(Path.GetTempPath(), "a.txt"),
                new TextDocumentContent("aa\n  bb\ncc", harness.Document.Encoding, "\n"));
            harness.Area.Caret.Offset = 0;
            harness.Play(steps);
            results.Add((harness.Area.Document.Text, harness.Area.Caret.Offset));
        }

        Assert.Equal(results[0], results[1]);
        Assert.NotEqual("aa\n  bb\ncc", results[0].Item1);
    });

    [Fact]
    public void AMarkdownPreviewStaysAPreviewAtTheSamePlace() => fixture.Run(() =>
    {
        using var harness = new Harness();
        harness.Load("a.md", string.Join("\n\n", Enumerable.Range(1, 300).Select(line => $"paragraph {line}")));
        harness.Document.IsMarkdownPreview = true;
        Dispatcher.UIThread.RunJobs();
        harness.Window.UpdateLayout();
        var viewer = harness.Window.GetVisualDescendants().OfType<ScrollViewer>()
            .Where(candidate => candidate.IsEffectivelyVisible)
            .MaxBy(candidate => candidate.Extent.Height - candidate.Viewport.Height)!;
        viewer.Offset = new Avalonia.Vector(0, 500);
        harness.Window.UpdateLayout();
        var offset = viewer.Offset;

        harness.Play(
            new MacroStep { Kind = MacroStepKind.InsertText, Text = "x" },
            new MacroStep { Kind = MacroStepKind.MoveCaret, Motion = MacroMotion.LineDown });
        Dispatcher.UIThread.RunJobs();
        harness.Window.UpdateLayout();

        Assert.True(harness.Document.IsMarkdownPreview);
        Assert.StartsWith("xparagraph 1", harness.Document.Text, StringComparison.Ordinal);
        Assert.Equal(500, offset.Y);
        Assert.Equal(offset, viewer.Offset);
    });

    private static Task Start(Harness harness, params MacroStep[] steps)
        => harness.Model.RunSavedMacroCommand.ExecuteAsync(new KeyboardMacro { Name = "t", Steps = [.. steps] });

    [Fact]
    public void PlaybackFinishesBeforeAnythingElseCanRun() => fixture.Run(() =>
    {
        using var harness = new Harness();
        harness.Load("a.txt", "abc");
        harness.Reset("abc", 0);
        SettleOutsideChanges(harness.Window);

        var playback = Start(harness, new MacroStep { Kind = MacroStepKind.InsertText, Text = "x😀z", Commits = [1, 2, 1] },
            TextStep("y"));

        Assert.True(playback.IsCompletedSuccessfully);
        Assert.Equal("x😀zyabc", harness.Area.Document.Text);
        Assert.Contains("2 手", harness.Model.StatusMessage, StringComparison.Ordinal);
        harness.Area.Document.UndoStack.Undo();
        Assert.Equal("abc", harness.Area.Document.Text);
    });

    [Fact]
    public void ALargeCsvRowIsAppendedWithoutLeavingThePlayback() => fixture.Run(() =>
    {
        using var harness = new Harness();
        var text = string.Concat(Enumerable.Repeat("a,b,c\n", 30_000));
        harness.Load("a.csv", text);
        SettleOutsideChanges(harness.Window);
        var append = new MacroStep { Kind = MacroStepKind.Command, Command = EditorCommandId.AppendCsvRow };

        var playback = Start(harness, append, append);

        Assert.True(playback.IsCompletedSuccessfully);
        Assert.Equal(30_001, harness.Document.EditorDocument.Text.Count(c => c == '\n'));
        harness.Document.EditorDocument.UndoStack.Undo();
        Assert.Equal(text, harness.Document.Text);
    });

    [Fact]
    public void TheEditorTakesTheFocusWhenPlaybackLeavesTheTable() => fixture.Run(() =>
    {
        using var harness = new Harness();
        harness.Load("a.csv", "a,b\n");
        harness.Document.IsCsvPreview = true;
        Dispatcher.UIThread.RunJobs();
        harness.Window.UpdateLayout();
        var table = harness.Window.GetVisualDescendants().OfType<CsvPreview>().Single();
        table.Focus();
        Assert.True(table.IsKeyboardFocusWithin);

        Pump(Start(harness, TextStep("x")));
        Dispatcher.UIThread.RunJobs();

        Assert.True(harness.Area.IsFocused);
    });

    [Fact]
    public void NoMacroRunsWhileTheRestartHoldsTheInput() => fixture.Run(() =>
    {
        using var harness = new Harness();
        var window = harness.Window;
        harness.Load("a.json", "{\"a\":1}");
        harness.Reset("{\"a\":1}", 0);
        harness.Model.Options.EnableTextDragDrop = true;
        var document = harness.Document;
        document.MarkSaved(document.FilePath!);
        var bindings = window.KeyBindings.Count;
        window.ForwardingReceiver = null;

        var restart = window.PrepareForUpdateRestartAsync();
        Pump(restart);

        Assert.True(restart.Result);
        Assert.False(window.IsEnabled);
        Assert.Empty(window.KeyBindings);
        Assert.False(DragDrop.GetAllowDrop(window));
        Pump(Start(harness, TextStep("x")));
        Assert.Equal("{\"a\":1}", document.Text);

        var tabs = harness.Model.Tabs.Count;
        var other = Path.Combine(Path.GetDirectoryName(document.FilePath)!, "other.txt");
        File.WriteAllText(other, "other");
        harness.Dialogs.OpenPaths = [other];
        harness.Press(Key.K, Control, window);
        harness.Press(Key.D, Control, window);
        var formatted = document.Text;
        harness.Press(Key.O, Control, window);
        var opened = harness.Model.Tabs.Count;
        using var data = new DataTransfer();
        data.Add(DataTransferItem.CreateText("dropped"));
        var over = new DragEventArgs(DragDrop.DragOverEvent, data, harness.Area, default, KeyModifiers.None)
        {
            DragEffects = DragDropEffects.Copy,
        };
        harness.Area.RaiseEvent(over);
        harness.Area.RaiseEvent(new DragEventArgs(DragDrop.DropEvent, data, harness.Area, default, KeyModifiers.None)
        {
            DragEffects = DragDropEffects.Copy,
        });
        Dispatcher.UIThread.RunJobs();
        Assert.Multiple(
            () => Assert.Equal("{\"a\":1}", formatted),
            () => Assert.Equal(tabs, opened),
            () => Assert.Equal(DragDropEffects.None, over.DragEffects),
            () => Assert.Equal(formatted, document.Text));

        window.AbandonUpdateRestart();
        Assert.True(window.IsEnabled);
        Assert.True(DragDrop.GetAllowDrop(window));
        Assert.Equal(bindings, window.KeyBindings.Count);
    });

    [Theory]
    [InlineData("a\r  b\nc", "Command:DeleteToLineStart")]
    [InlineData("a\r    \nc", "2+A Shift+Tab")]
    [InlineData("a\r  \n  \r  \nc", "2+A Shift+Tab")]
    public void MixedLineEndingsDoNotThrow(string text, string script) => fixture.Run(() =>
    {
        using var harness = new Harness();
        harness.Load("a.txt", text);
        var caret = text.IndexOf('b', StringComparison.Ordinal) + 1;

        var (screen, replayed) = Compare(harness, text, caret, false,
            [.. script.Split(' ').Select(token => token == "Shift+Tab" ? $"{(int)Shift}+Tab" : token)]);

        Assert.Equal(screen, replayed);
        Assert.NotEqual(text, screen.Text);
    });

    [Fact]
    public void EveryEditCommandRunsOnMixedLineEndings() => fixture.Run(() =>
    {
        const string text = "a\r  b\nc\r  \n\r\t\nd \r \ne";
        var carets = Enumerable.Range(0, text.Length + 1)
            .Where(at => at == 0 || at == text.Length || text[at] is '\r' or '\n')
            .ToList();
        using var harness = new Harness();
        harness.Load("a.txt", text);
        harness.Area.Focus();
        void Place(int caret)
        {
            harness.Area.ClearSelection();
            harness.Area.Document.Text = text;
            harness.Area.Document.UndoStack.ClearAll();
            harness.Area.Caret.Offset = caret;
        }

        foreach (var command in Enum.GetValues<EditorCommandId>().Where(id => id < EditorCommandId.InsertDate))
        {
            foreach (var caret in carets)
            {
                Place(caret);
                Perform(harness, "Command:" + command);
            }

            Place(0);
            harness.Press(Key.A, Control);
            Perform(harness, "Command:" + command);
        }

        foreach (var (key, modifiers) in Keys.Where(entry => entry.Key is Key.Back or Key.Delete or Key.Enter or Key.Tab or Key.D))
        {
            foreach (var caret in carets)
            {
                Place(caret);
                harness.Press(key, modifiers);
            }

            Place(0);
            harness.Press(Key.A, Control);
            harness.Press(key, modifiers);
        }
    });

    [Theory]
    [InlineData(99, "0+Enter 0+Down 0+End Text:y")]
    [InlineData(100, "2+End 0+Back 0+Back 2+Home 0+Down 0+End Text:y")]
    public void AWidthChangeOfTheLineNumbersIsSeenBeforeMoving(int lines, string script) => fixture.Run(() =>
    {
        var text = string.Join('\n', Enumerable.Repeat(new string('x', 400), 3).Concat(Enumerable.Repeat("a", lines - 3)));
        using var harness = new Harness();
        harness.Model.Options.WordWrap = true;
        harness.Load("a.txt", text);
        var caret = 0;
        var actions = script.Split(' ').ToList();

        var (screen, replayed) = Compare(harness, text, caret, false, actions);

        Assert.Equal(screen, replayed);
    });

    [Fact]
    public void ACommittedWordIsReplayedAsOneInput() => fixture.Run(() =>
    {
        const string text = "abc def";
        using var harness = new Harness();
        harness.Load("a.txt", text);
        harness.Reset(text, 0);
        harness.Press(Key.F, Control);
        harness.Panel.SearchPattern = "def";
        Dispatcher.UIThread.RunJobs();

        var (screen, replayed) = Compare(harness, text, 0, false,
            ["F3", "6+Left", "Text:漢字変換", "Text:済"]);

        Assert.Equal(screen, replayed);
        Assert.Equal([4, 1], harness.Model.RecordedSteps[^1].Commits!);
    });

    [Fact]
    public void StepsStopAtTheLimitAndSayOnce() => fixture.Run(() =>
    {
        using var harness = new Harness();
        var step = new MacroStep { Kind = MacroStepKind.SelectAll };
        harness.Model.ToggleMacroRecordingCommand.Execute(null);
        for (var index = 0; index <= MacroStore.MaximumSteps; index++)
        {
            harness.Model.RecordMacroStep(step);
        }

        Assert.Contains("これ以上記録できません", harness.Model.StatusMessage, StringComparison.Ordinal);
        harness.Model.StatusMessage = string.Empty;
        harness.Model.RecordMacroStep(new MacroStep { Kind = MacroStepKind.InsertText, Text = "x" });
        Assert.Empty(harness.Model.StatusMessage);
        harness.Model.ToggleMacroRecordingCommand.Execute(null);
        Assert.Contains("上限に達した", harness.Model.StatusMessage, StringComparison.Ordinal);
        Assert.Equal(MacroStore.MaximumSteps, harness.Model.RecordedSteps.Count);
    });

    [Fact]
    public void ReplaceAndIneffectiveOrUnrecordableActionsAddNoStep() => fixture.Run(() =>
    {
        const string text = "one two one";
        using var harness = new Harness();
        harness.Load("a.txt", text);
        harness.Reset(text, 0);
        harness.Press(Key.H, Control);
        harness.Panel.SearchPattern = "one";
        harness.Panel.ReplacePattern = "1";
        Dispatcher.UIThread.RunJobs();

        harness.Record(() =>
        {
            AvaloniaEdit.Search.SearchCommands.ReplaceNext.Execute(null, harness.Panel);
            Assert.Contains("置換は再生できません", harness.Model.StatusMessage, StringComparison.Ordinal);
            harness.Panel.UseRegex = true;
            harness.Model.StatusMessage = string.Empty;
        });
        Assert.Single(harness.Model.RecordedSteps);

        harness.Record(() => harness.Panel.SearchPattern = "(");
        Assert.Empty(harness.Model.RecordedSteps);

        harness.Panel.Close();
        harness.Editor.Options.AllowToggleOverstrikeMode = false;
        harness.Record(() => harness.Press(Key.Insert));
        Assert.Empty(harness.Model.RecordedSteps);
    });

    [Theory]
    [InlineData(Key.F)]
    [InlineData(Key.H)]
    public void ReopeningTheOpenSearchPanelFromTheTextKeepsTheSelection(Key key) => fixture.Run(() =>
    {
        const string text = "one two one two";
        using var harness = new Harness();
        harness.Load("a.txt", text);
        harness.Reset(text, 0);
        harness.Press(Key.F, Control);
        harness.Panel.SearchPattern = "one";
        Dispatcher.UIThread.RunJobs();

        harness.Reset(text, 4);
        harness.Area.Focus();
        var selected = harness.State();
        harness.Record(() =>
        {
            for (var index = 0; index < 3; index++)
            {
                harness.Press(Key.Right, Shift);
            }

            selected = harness.State();
            harness.Press(key, Control);
        });
        var screen = harness.State();
        Assert.Equal(selected, screen);
        Assert.Equal("two", harness.Panel.SearchPattern);
        Assert.DoesNotContain(harness.Model.RecordedSteps, step => step.Kind == MacroStepKind.FindAsTyped);

        harness.Reset(text, 4);
        harness.Play();

        Assert.Equal(screen, harness.State());
    });

    [Fact]
    public void PlaybackWaitsForTheSaveInProgressAndCanBeCancelled() => fixture.Run(() =>
    {
        using var harness = new Harness();
        harness.Load("a.txt", "abc");
        harness.Reset("abc", 0);
        var macro = new KeyboardMacro { Name = "t", Steps = [TextStep("x")] };

        var files = HoldFiles(harness.Model, harness.Document.FilePath!);
        var cancelled = harness.Model.RunSavedMacroCommand.ExecuteAsync(macro);
        Assert.True(harness.Model.IsWaitingToPlayMacro);
        harness.Window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Pump(cancelled);
        Assert.Equal("abc", harness.Area.Document.Text);
        Assert.False(harness.Model.IsWaitingToPlayMacro);

        var waiting = harness.Model.RunSavedMacroCommand.ExecuteAsync(macro);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("abc", harness.Area.Document.Text);
        files.Dispose();
        Pump(waiting);

        Assert.Equal("xabc", harness.Area.Document.Text);
        Assert.True(harness.Model.Order.IsIdle);

        var document = harness.Document;
        harness.Model.NewDocumentCommand.Execute(null);
        var other = harness.Document;
        harness.Model.SelectedTab = document;
        files = HoldFiles(harness.Model, document.FilePath!);
        var switched = harness.Model.RunSavedMacroCommand.ExecuteAsync(macro);
        harness.Model.SelectedTab = other;
        files.Dispose();
        Pump(switched);
        Assert.Equal("xabc", document.Text);
        Assert.Equal(string.Empty, other.Text);

        harness.Model.SelectedTab = document;
        document.MarkSaved(document.FilePath!);
        harness.Window.ForwardingReceiver = null;
        files = HoldFiles(harness.Model, document.FilePath!);
        var interrupted = harness.Model.RunSavedMacroCommand.ExecuteAsync(macro);
        var restart = harness.Window.PrepareForUpdateRestartAsync();
        Assert.False(harness.Model.IsWaitingToPlayMacro);
        files.Dispose();
        Pump(restart);
        Pump(interrupted);
        Assert.Equal("xabc", document.Text);
        harness.Window.AbandonUpdateRestart();
    });

    [Fact]
    public void LeavingTheDocumentAndComingBackCancelsTheWaitingPlayback() => fixture.Run(() =>
    {
        using var harness = new Harness();
        harness.Load("a.txt", "abc");
        harness.Reset("abc", 0);
        var macro = new KeyboardMacro { Name = "t", Steps = [TextStep("x")] };
        var document = harness.Document;
        harness.Model.NewDocumentCommand.Execute(null);
        var other = harness.Document;
        harness.Model.SelectedTab = document;
        var files = HoldFiles(harness.Model, document.FilePath!);
        var waiting = harness.Model.RunSavedMacroCommand.ExecuteAsync(macro);

        harness.Model.SelectedTab = other;
        Assert.False(harness.Model.IsWaitingToPlayMacro);
        harness.Model.SelectedTab = document;
        files.Dispose();
        Pump(waiting);

        Assert.Equal("abc", document.Text);
        Assert.Equal("文書が切り替わったためマクロを中止しました", harness.Model.StatusMessage);
        Assert.True(harness.Model.Order.IsIdle);
    });

    [Fact]
    public void EveryWayOfClosingATabCancelsTheWaitingPlayback() => fixture.Run(() =>
    {
        using var harness = new Harness();
        var model = harness.Model;
        SettleOutsideChanges(harness.Window);
        harness.Document.IsPinned = true;
        var macro = new KeyboardMacro { Name = "t", Steps = [TextStep("x")] };
        DocumentViewModel New()
        {
            model.NewDocumentCommand.Execute(null);
            return harness.Document;
        }

        Task FromMenu(WorkspaceTabViewModel tab) => model.RunMenuEntryAsync(
            model.BuildTabContextMenu(tab, canPaste: false).Single(entry => entry.Header == "タブを閉じる"));
        Task FromPalette()
        {
            model.OpenCommandPaletteCommand.Execute(null);
            model.SelectedPaletteCommand = model.CommandPaletteResults.Single(entry => entry.Title == "このタブを閉じる");
            return model.RunSelectedPaletteCommandCommand.ExecuteAsync(null);
        }

        var run = 0;
        foreach (var route in new[] { "command", "menu", "palette", "others", "below", "above", "unpinned", "another" })
        {
            foreach (var decision in Enum.GetValues<UnsavedDocumentDecision>())
            {
                var before = New();
                var target = New();
                var name = $"{run++}.txt";
                harness.Load(name, "abc");
                target.EditorDocument.Insert(3, "!");
                var path = target.FilePath!;
                var after = New();
                model.SelectedTab = target;
                Dispatcher.UIThread.RunJobs();
                harness.Dialogs.UnsavedDecision = decision;

                var files = HoldFiles(model, path);
                var playback = model.RunSavedMacroCommand.ExecuteAsync(macro);
                Assert.True(model.IsWaitingToPlayMacro);
                var closing = route switch
                {
                    "command" => model.CloseTabCommand.ExecuteAsync(target),
                    "menu" => FromMenu(target),
                    "palette" => FromPalette(),
                    "others" => model.CloseOtherTabsAsync(before),
                    "below" => model.CloseTabsBelowAsync(before),
                    "above" => model.CloseTabsAboveAsync(after),
                    "unpinned" => model.CloseUnpinnedTabsAsync(),
                    _ => FromMenu(before),
                };
                files.Dispose();
                Pump(closing);
                Pump(playback);

                var kept = route == "another" || decision == UnsavedDocumentDecision.Cancel;
                var saved = route != "another" && decision == UnsavedDocumentDecision.Save;
                Assert.Equal(
                    (route, decision, "abc!", kept, saved ? "abc!" : "abc"),
                    (route, decision, target.Text, model.Tabs.Contains(target), File.ReadAllText(path)));

                harness.Dialogs.UnsavedDecision = UnsavedDocumentDecision.Discard;
                Pump(model.CloseUnpinnedTabsAsync());
            }
        }
    });

    [Fact]
    public void PlaybackWaitsForTheFileOperationInProgressAndCanBeCancelled() => fixture.Run(() =>
    {
        using var harness = new Harness();
        harness.Load("a.txt", "abc");
        harness.Reset("abc", 0);
        var release = new TaskCompletionSource();
        var started = false;
        var operation = harness.Model.RunShellOperationAsync(
            [Path.GetDirectoryName(harness.Document.FilePath!)!],
            async () =>
            {
                started = true;
                await release.Task;
                return ShellOperationResult.Success();
            },
            detachPdfs: false);
        for (var turn = 0; turn < 500 && !started; turn++)
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(5);
        }

        Assert.True(started);
        var macro = new KeyboardMacro { Name = "t", Steps = [TextStep("x")] };
        var cancelled = harness.Model.RunSavedMacroCommand.ExecuteAsync(macro);
        harness.Window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Pump(cancelled);
        Assert.Equal("abc", harness.Area.Document.Text);
        Assert.True(harness.Model.Order.IsSeatFree);

        var waiting = harness.Model.RunSavedMacroCommand.ExecuteAsync(macro);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("abc", harness.Area.Document.Text);
        release.SetResult();
        Pump(operation);
        Pump(waiting);

        Assert.Equal("xabc", harness.Area.Document.Text);
        Assert.True(harness.Model.Order.IsSeatFree);
    });

    [Fact]
    public void AFailingPlaybackClosesItsUndoGroup() => fixture.Run(() =>
    {
        using var harness = new Harness();
        harness.Load("a.md", "abc");
        harness.Reset("abc", 0);
        var play = harness.Model.PlayEditorStep;
        var played = 0;
        harness.Model.PlayEditorStep = step =>
        {
            if (++played == 2)
            {
                throw new InvalidOperationException("failed");
            }

            play(step);
        };

        Assert.Throws<InvalidOperationException>(() => Pump(Start(harness, TextStep("x"), TextStep("y"))));

        harness.Area.Document.UndoStack.Undo();
        Assert.Equal("abc", harness.Area.Document.Text);

        var document = harness.Document;
        harness.Dialogs.LineNumber = 1;
        harness.Dialogs.Answer = "a";
        harness.Model.PlayEditorStep = play;
        foreach (var command in new[] { EditorCommandId.GoToLine, EditorCommandId.BookmarkPattern })
        {
            Pump(Start(harness, new MacroStep { Kind = MacroStepKind.Command, Command = command }, TextStep("x")));
            Assert.Equal((command, "abc", 0), (command, document.Text, document.Bookmarks.Lines.Count));
            Assert.Contains("再生できません", harness.Model.StatusMessage, StringComparison.Ordinal);
        }

        document.IsMarkdownPreview = true;
        harness.Model.PlayEditorStep = _ => document.EditorDocument.UndoStack.EndUndoGroup();
        Assert.Throws<InvalidOperationException>(() => Pump(Start(harness, TextStep("x"))));
        Assert.True(document.IsMarkdownPreview);

        harness.Model.PlayEditorStep = play;
        Pump(Start(harness, TextStep("z")));
        Assert.Equal("zabc", document.Text);
        Assert.True(document.IsMarkdownPreview);
        document.IsMarkdownPreview = false;
        Dispatcher.UIThread.RunJobs();
        harness.Reset("abc", 0);
        harness.Record(() => harness.Area.PerformTextInput("r"));
        harness.Reset("abc", 0);
        harness.Play();
        Assert.Equal("rabc", document.Text);
    });

    private static MacroStep TextStep(string text) => new() { Kind = MacroStepKind.InsertText, Text = text };

    [Fact]
    public void BookmarkingByPatternIsReportedAfterItsOwnMessage() => fixture.Run(() =>
    {
        using var harness = new Harness();
        harness.Load("a.txt", "abc");
        harness.Dialogs.Answer = "a";

        harness.Record(() =>
        {
            Perform(harness, "Command:BookmarkPattern");
            Assert.Contains("記録できません", harness.Model.StatusMessage, StringComparison.Ordinal);
        });
    });

    [Fact]
    public void ManyStepsOnALargeDocumentStayFast() => fixture.Run(() =>
    {
        using var harness = new Harness();
        var text = string.Join('\n', Enumerable.Repeat("line", 3_000));
        harness.Load("a.txt", text);
        harness.Reset(text, 0);
        var down = new MacroStep { Kind = MacroStepKind.MoveCaret, Motion = MacroMotion.LineDown };

        var watch = Stopwatch.StartNew();
        harness.Play([.. Enumerable.Repeat(down, 500)]);

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(15), watch.Elapsed.ToString());
        Assert.Equal(501, harness.Area.Caret.Line);
    });
}
