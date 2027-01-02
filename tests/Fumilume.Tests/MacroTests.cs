using System.Reflection;
using Avalonia.Controls;
using Avalonia.Threading;
using AvaloniaEdit;
using Fumilume.Models;
using Fumilume.Services;
using Fumilume.ViewModels;
using Fumilume.Views;
using static Fumilume.Tests.MainWindowE2ETestHelper;

namespace Fumilume.Tests;

[Collection(HeadlessAppCollection.Name)]
public sealed class MacroTests(HeadlessAppFixture fixture) : IDisposable
{
    private readonly TemporaryStorage _storage = new();
    private readonly List<MainWindow> _windows = [];

    public void Dispose()
    {
        fixture.Run(() =>
        {
            foreach (var window in _windows)
            {
                var model = (MainWindowViewModel)window.DataContext!;
                foreach (var document in model.Documents) document.MarkSaved(Path.Combine(_storage.Path, "closed.txt"));
                model.Options.RestoreSession = false;
                window.Close();
                Dispatcher.UIThread.RunJobs();
            }
        });
        _storage.Dispose();
    }

    private MainWindowViewModel OpenViewModel(StubDialogService? dialogs = null)
    {
        var window = new MainWindow(new AppSettings { RestoreSession = false, CheckUpdatesOnStartup = false });
        var model = (MainWindowViewModel)window.DataContext!;
        typeof(MainWindowViewModel).GetField("_dialogs", BindingFlags.NonPublic | BindingFlags.Instance)!
            .SetValue(model, dialogs ?? new StubDialogService());
        window.Show();
        Dispatcher.UIThread.RunJobs();
        _windows.Add(window);
        return model;
    }

    private static void Replay(MainWindowViewModel viewModel, params MacroStep[] steps)
        => Pump(viewModel.RunSavedMacroCommand.ExecuteAsync(new KeyboardMacro { Name = "replay", Steps = [.. steps] }));

    [Fact]
    public void TypingIsRecordedAsOneStep()
    {
        var viewModel = CreateViewModel();
        viewModel.ToggleMacroRecordingCommand.Execute(null);

        Type(viewModel, "a");
        Type(viewModel, "b");
        Type(viewModel, "c");

        Assert.Equal(1, viewModel.RecordedStepCount);
        Assert.True(viewModel.IsRecordingMacro);
    }

    [Fact]
    public void MovingBreaksTheRunOfTypedText()
    {
        var viewModel = CreateViewModel();
        viewModel.ToggleMacroRecordingCommand.Execute(null);

        Type(viewModel, "ab");
        viewModel.RecordMacroStep(Motion(MacroMotion.LineStart));
        Type(viewModel, "c");

        Assert.Equal(3, viewModel.RecordedStepCount);
    }

    [Fact]
    public void ReplayAppliesEveryStepInOrder() => fixture.Run(() =>
    {
        var viewModel = OpenViewModel();
        var document = viewModel.Documents.Single();
        document.Text = "one";
        document.CaretIndex = document.Text.Length;

        viewModel.ToggleMacroRecordingCommand.Execute(null);
        viewModel.RecordMacroStep(Motion(MacroMotion.LineStart));
        Type(viewModel, "> ");
        viewModel.ToggleMacroRecordingCommand.Execute(null);

        document.Text = "two";
        document.CaretIndex = document.Text.Length;
        Pump(viewModel.RunMacroCommand.ExecuteAsync(null));

        Assert.Equal("> two", document.Text);
    });

    [Theory]
    [InlineData("sample.cs", "class C\n{", "class C\n{\n    ")]
    [InlineData("sample.json", "{\n  \"items\": [", "{\n  \"items\": [\n    ")]
    public void ReplayedNewLineUsesTheDocumentIndentation(
        string path,
        string before,
        string expected) => fixture.Run(() =>
    {
        var viewModel = OpenViewModel();
        viewModel.Options.ConvertTabsToSpaces = true;
        var document = viewModel.Documents.Single();
        document.Load(path, new TextDocumentContent(before, DocumentEncoding.Utf8, "\n"));
        document.CaretIndex = document.Text.Length;

        viewModel.ToggleMacroRecordingCommand.Execute(null);
        viewModel.RecordMacroStep(new MacroStep { Kind = MacroStepKind.InsertNewLine });
        viewModel.ToggleMacroRecordingCommand.Execute(null);
        Pump(viewModel.RunMacroCommand.ExecuteAsync(null));

        Assert.Equal(expected, document.Text);
        Assert.Equal(expected.Length, document.CaretIndex);
    });

    [Fact]
    public void ReplayedTabFollowsTheSettingsAtReplayTimeNotRecordingTime() => fixture.Run(() =>
    {
        var viewModel = OpenViewModel();
        viewModel.Options.ConvertTabsToSpaces = false;
        var document = viewModel.Documents.Single();
        document.Text = "a";
        document.CaretIndex = 0;

        viewModel.ToggleMacroRecordingCommand.Execute(null);
        viewModel.RecordMacroStep(new MacroStep { Kind = MacroStepKind.InsertTab });
        viewModel.ToggleMacroRecordingCommand.Execute(null);
        Assert.Equal(MacroStepKind.InsertTab, viewModel.RecordedSteps.Single().Kind);

        viewModel.Options.ConvertTabsToSpaces = true;
        viewModel.Options.IndentationSize = 2;
        document.Text = "a";
        document.CaretIndex = 0;
        Pump(viewModel.RunMacroCommand.ExecuteAsync(null));

        Assert.Equal("  a", document.Text);
    });

    [Fact]
    public void ReplayedIndentAndUnindentApplyToSelectedLinesWithCurrentSettings() => fixture.Run(() =>
    {
        var viewModel = OpenViewModel();
        viewModel.Options.ConvertTabsToSpaces = true;
        viewModel.Options.IndentationSize = 4;
        var document = viewModel.Documents.Single();
        document.Text = "a\nb";
        document.SelectionStart = 0;
        document.SelectionLength = document.Text.Length;

        viewModel.ToggleMacroRecordingCommand.Execute(null);
        viewModel.RecordMacroStep(new MacroStep { Kind = MacroStepKind.Indent });
        viewModel.RecordMacroStep(new MacroStep { Kind = MacroStepKind.Indent });
        viewModel.RecordMacroStep(new MacroStep { Kind = MacroStepKind.Unindent });
        viewModel.ToggleMacroRecordingCommand.Execute(null);

        document.Text = "a\nb";
        document.SelectionStart = 0;
        document.SelectionLength = document.Text.Length;
        Pump(viewModel.RunMacroCommand.ExecuteAsync(null));

        Assert.Equal("    a\n    b", document.Text);
    });

    [Theory]
    [InlineData("a\n😀z", 1, MacroMotion.LineDown, false, "a\n😀Xz")]
    [InlineData("😀z\na", 5, MacroMotion.LineUp, false, "😀Xz\na")]
    [InlineData("a\n😀z", 1, MacroMotion.LineDown, true, "aXz")]
    [InlineData("😀z\nab", 5, MacroMotion.LineUp, true, "😀Xb")]
    [InlineData("ab\ncd", 1, MacroMotion.LineDown, false, "ab\ncXd")]
    [InlineData("abc\nx", 3, MacroMotion.LineDown, false, "abc\nxX")]
    [InlineData("a\r\n😀z", 1, MacroMotion.LineDown, false, "a\r\n😀Xz")]
    [InlineData("a\néz", 1, MacroMotion.LineDown, false, "a\ne\u0301Xz")]
    public void MacroVerticalEditingKeepsCharacterBoundaries(
        string text,
        int caret,
        MacroMotion motion,
        bool select,
        string expected) => fixture.Run(() =>
    {
        var viewModel = OpenViewModel();
        var document = viewModel.Documents.Single();
        document.Load(
            @"C:\tmp\macro.txt",
            new TextDocumentContent(text, DocumentEncoding.Utf8, text.Contains("\r\n") ? "\r\n" : "\n"));
        document.CaretIndex = caret;
        document.SelectionStart = caret;
        document.SelectionLength = 0;
        var steps = new List<MacroStep>
        {
            new() { Kind = MacroStepKind.MoveCaret, Motion = motion, ExtendSelection = select },
        };
        if (select)
        {
            steps.Add(new MacroStep { Kind = MacroStepKind.DeleteForward });
        }

        steps.Add(new MacroStep { Kind = MacroStepKind.InsertText, Text = "X" });

        Pump(viewModel.RunSavedMacroCommand.ExecuteAsync(new KeyboardMacro { Name = "vertical", Steps = steps }));

        Assert.Equal(expected, document.EditorDocument.Text);
        document.EditorDocument.UndoStack.Undo();
        Assert.Equal(text, document.EditorDocument.Text);
        document.EditorDocument.UndoStack.Redo();
        Assert.Equal(expected, document.EditorDocument.Text);
    });

    [Fact]
    public void CsvAppendCommandsReplayWithoutDependingOnThePreview() => fixture.Run(() =>
    {
        var viewModel = OpenViewModel();
        var document = viewModel.Documents.Single();
        document.MarkSaved(@"C:\tmp\macro.csv");
        document.Text = "a,b";
        viewModel.ToggleMacroRecordingCommand.Execute(null);
        Pump(viewModel.RunEditorCommandCommand.ExecuteAsync(EditorCommandId.AppendCsvRow));
        Pump(viewModel.RunEditorCommandCommand.ExecuteAsync(EditorCommandId.AppendCsvColumn));
        viewModel.ToggleMacroRecordingCommand.Execute(null);
        var changed = document.Text;
        Assert.Equal(2, viewModel.RecordedStepCount);
        Assert.Equal(2, CsvDocumentParser.Parse(changed, TestContext.Current.CancellationToken).TotalRowCount);
        Assert.Equal(3, CsvDocumentParser.Parse(changed, TestContext.Current.CancellationToken).TotalColumnCount);
        document.Text = "a,b";
        document.IsCsvPreview = true;
        Pump(viewModel.RunMacroCommand.ExecuteAsync(null));
        Assert.Equal(changed, document.Text);
        Assert.True(document.IsCsvPreview);
    });

    [Fact]
    public void RejectedCsvCommandStopsFollowingMacroSteps() => fixture.Run(() =>
    {
        var viewModel = OpenViewModel();
        var document = viewModel.Documents.Single();
        document.MarkSaved(@"C:\tmp\broken.csv");
        document.Text = "a,\"broken";
        var macro = new KeyboardMacro
        {
            Name = "不正CSV",
            Steps =
            [
                new MacroStep { Kind = MacroStepKind.Command, Command = EditorCommandId.AppendCsvRow },
                new MacroStep { Kind = MacroStepKind.InsertText, Text = "unexpected" },
            ],
        };
        Pump(viewModel.RunSavedMacroCommand.ExecuteAsync(macro));
        Assert.Equal("a,\"broken", document.Text);
        Assert.Contains("引用符", viewModel.StatusMessage);
    });

    [Theory]
    [InlineData(EditorCommandId.SortCsvAscending)]
    [InlineData(EditorCommandId.SortCsvDescending)]
    [InlineData(EditorCommandId.SortCsvAscendingWithHeader)]
    [InlineData(EditorCommandId.SortCsvDescendingWithHeader)]
    public async Task CsvSortWithColumnPromptIsNotRecorded(EditorCommandId command)
    {
        var viewModel = CreateViewModel(new StubDialogService { Answer = "1" });
        viewModel.SelectedDocument!.Load(@"C:\tmp\sort.csv",
            new TextDocumentContent("key\nb\na", DocumentEncoding.Utf8, "\n"));
        viewModel.ToggleMacroRecordingCommand.Execute(null);
        await viewModel.RunEditorCommandCommand.ExecuteAsync(command);
        Assert.Equal(0, viewModel.RecordedStepCount);
    }

    [Fact]
    public void TextMacroLeavesCsvPreviewBeforeReplayingEveryStep() => fixture.Run(() =>
    {
        var viewModel = OpenViewModel();
        var document = viewModel.Documents.Single();
        document.MarkSaved(@"C:\tmp\macro.csv");
        document.Text = "a,b";
        document.CaretIndex = 0;
        document.IsCsvPreview = true;
        var macro = new KeyboardMacro
        {
            Name = "CSVのテキスト操作",
            Steps =
            [
                new MacroStep { Kind = MacroStepKind.InsertText, Text = "x" },
                new MacroStep { Kind = MacroStepKind.Command, Command = EditorCommandId.DuplicateLine },
            ],
        };
        Pump(viewModel.RunSavedMacroCommand.ExecuteAsync(macro));
        Assert.False(document.IsCsvPreview);
        Assert.Equal("xa,b\r\nxa,b", document.Text);
        document.EditorDocument.UndoStack.Undo();
        Assert.Equal("a,b", document.Text);
    });

    [Fact]
    public void CommandsAreRecordedAndReplayed() => fixture.Run(() =>
    {
        var viewModel = OpenViewModel();
        var document = viewModel.Documents.Single();
        document.Text = "abc";

        viewModel.ToggleMacroRecordingCommand.Execute(null);
        document.SelectionStart = 0;
        document.SelectionLength = 3;
        Pump(viewModel.RunEditorCommandCommand.ExecuteAsync(EditorCommandId.ToUpper));
        viewModel.ToggleMacroRecordingCommand.Execute(null);

        Assert.Equal("ABC", document.Text);
        Assert.Equal(1, viewModel.RecordedStepCount);

        document.Text = "xyz";
        document.SelectionStart = 0;
        document.SelectionLength = 3;
        Pump(viewModel.RunMacroCommand.ExecuteAsync(null));

        Assert.Equal("XYZ", document.Text);
    });

    [Fact]
    public async Task CommandsThatAskForInputAreNotRecorded()
    {
        var viewModel = CreateViewModel();
        viewModel.ToggleMacroRecordingCommand.Execute(null);

        await viewModel.RunEditorCommandCommand.ExecuteAsync(EditorCommandId.GoToLine);

        Assert.Equal(0, viewModel.RecordedStepCount);
        Assert.Contains("記録できません", viewModel.StatusMessage);
    }

    [Fact]
    public void OneUndoTakesBackTheWholeRun() => fixture.Run(() =>
    {
        var viewModel = OpenViewModel(new StubDialogService { Answer = "3" });
        var document = viewModel.Documents.Single();
        document.Text = "one\ntwo\nthree";

        viewModel.ToggleMacroRecordingCommand.Execute(null);
        viewModel.RecordMacroStep(Motion(MacroMotion.LineStart));
        Type(viewModel, "# ");
        viewModel.RecordMacroStep(Motion(MacroMotion.LineDown));
        viewModel.ToggleMacroRecordingCommand.Execute(null);

        document.CaretIndex = 0;
        var before = document.Text;
        Pump(viewModel.RunMacroRepeatedlyCommand.ExecuteAsync(null));
        Assert.NotEqual(before, document.Text);

        document.EditorDocument.UndoStack.Undo();

        Assert.Equal(before, document.Text);
    });

    [Fact]
    public void ReplayingWhileRecordingDoesNotGrowTheMacro() => fixture.Run(() =>
    {
        var viewModel = OpenViewModel();
        var document = viewModel.Documents.Single();
        document.Text = "seed";

        viewModel.ToggleMacroRecordingCommand.Execute(null);
        Type(viewModel, "x");
        var recorded = viewModel.RecordedStepCount;

        Pump(viewModel.RunMacroCommand.ExecuteAsync(null));

        Assert.Equal(recorded, viewModel.RecordedStepCount);
        Assert.True(viewModel.IsRecordingMacro);
    });

    [Fact]
    public void RepeatRunsTheMacroThatManyTimes() => fixture.Run(() =>
    {
        var viewModel = OpenViewModel(new StubDialogService { Answer = "4" });
        var document = viewModel.Documents.Single();
        document.Text = string.Empty;

        viewModel.ToggleMacroRecordingCommand.Execute(null);
        Type(viewModel, "ab");
        viewModel.ToggleMacroRecordingCommand.Execute(null);

        document.Text = string.Empty;
        document.CaretIndex = 0;
        Pump(viewModel.RunMacroRepeatedlyCommand.ExecuteAsync(null));

        Assert.Equal("abababab", document.Text);
    });

    [Fact]
    public void ARepeatCountThatIsNotANumberIsRefused() => fixture.Run(() =>
    {
        var viewModel = OpenViewModel(new StubDialogService { Answer = "たくさん" });
        var document = viewModel.Documents.Single();
        document.Text = string.Empty;
        viewModel.ToggleMacroRecordingCommand.Execute(null);
        Type(viewModel, "x");
        viewModel.ToggleMacroRecordingCommand.Execute(null);
        document.Text = string.Empty;

        Pump(viewModel.RunMacroRepeatedlyCommand.ExecuteAsync(null));

        Assert.Empty(document.Text);
        Assert.Contains("1 以上の数", viewModel.StatusMessage);
    });

    [Fact]
    public void ARepeatCountIsCapped() => fixture.Run(() =>
    {
        var viewModel = OpenViewModel(new StubDialogService { Answer = "99999" });
        var document = viewModel.Documents.Single();
        document.Text = string.Empty;
        viewModel.ToggleMacroRecordingCommand.Execute(null);
        Type(viewModel, "x");
        viewModel.ToggleMacroRecordingCommand.Execute(null);
        document.Text = string.Empty;

        Pump(viewModel.RunMacroRepeatedlyCommand.ExecuteAsync(null));

        Assert.Equal(MainWindowViewModel.MaximumMacroRepeat, document.Text.Length);
    });

    [Fact]
    public void RecordingStopsAtTheStepLimit()
    {
        var viewModel = CreateViewModel();
        viewModel.ToggleMacroRecordingCommand.Execute(null);

        for (var index = 0; index < MacroStore.MaximumSteps + 20; index++)
        {
            viewModel.RecordMacroStep(Motion(MacroMotion.CharacterRight));
        }

        Assert.Equal(MacroStore.MaximumSteps, viewModel.RecordedStepCount);
    }

    [Fact]
    public void NothingCanBeRunBeforeAnythingIsRecorded()
    {
        var viewModel = CreateViewModel();

        Assert.False(viewModel.HasRecordedMacro);
        Assert.False(viewModel.RunMacroCommand.CanExecute(null));
        Assert.False(viewModel.SaveMacroAsCommand.CanExecute(null));
    }

    [Fact]
    public void RecordingIsNotCapturedWhileItIsOff()
    {
        var viewModel = CreateViewModel();

        Type(viewModel, "見えないはず");

        Assert.Equal(0, viewModel.RecordedStepCount);
    }

    [Fact]
    public async Task SavedMacrosComeBackInANewWindow()
    {
        using var storage = new TemporaryStorage();
        var viewModel = CreateViewModel(new StubDialogService { Answer = "囲む" });
        viewModel.ToggleMacroRecordingCommand.Execute(null);
        Type(viewModel, "「");
        viewModel.ToggleMacroRecordingCommand.Execute(null);

        await viewModel.SaveMacroAsCommand.ExecuteAsync(null);

        var saved = Assert.Single(CreateViewModel().SavedMacros);
        Assert.Equal("囲む", saved.Name);
        Assert.Equal("「", Assert.Single(saved.Steps).Text);
    }

    [Fact]
    public async Task SavingTheSameNameReplacesTheOldOne()
    {
        using var storage = new TemporaryStorage();
        var dialogs = new StubDialogService { Answer = "同じ名前" };
        var viewModel = CreateViewModel(dialogs);

        viewModel.ToggleMacroRecordingCommand.Execute(null);
        Type(viewModel, "1");
        viewModel.ToggleMacroRecordingCommand.Execute(null);
        await viewModel.SaveMacroAsCommand.ExecuteAsync(null);

        viewModel.ToggleMacroRecordingCommand.Execute(null);
        Type(viewModel, "22");
        viewModel.ToggleMacroRecordingCommand.Execute(null);
        await viewModel.SaveMacroAsCommand.ExecuteAsync(null);

        var saved = Assert.Single(viewModel.SavedMacros);
        Assert.Equal("22", Assert.Single(saved.Steps).Text);
    }

    [Fact]
    public async Task AFullListStillAllowsReplacingButNotAdding()
    {
        using var storage = new TemporaryStorage();
        var dialogs = new StubDialogService();
        var viewModel = CreateViewModel(dialogs);
        viewModel.ToggleMacroRecordingCommand.Execute(null);
        Type(viewModel, "x");
        viewModel.ToggleMacroRecordingCommand.Execute(null);
        for (var index = 0; index < MacroStore.MaximumMacros; index++)
        {
            dialogs.Answer = $"m{index}";
            await viewModel.SaveMacroAsCommand.ExecuteAsync(null);
        }

        viewModel.ToggleMacroRecordingCommand.Execute(null);
        Type(viewModel, "yy");
        viewModel.ToggleMacroRecordingCommand.Execute(null);
        dialogs.Answer = "m3";
        await viewModel.SaveMacroAsCommand.ExecuteAsync(null);
        dialogs.Answer = "extra";
        await viewModel.SaveMacroAsCommand.ExecuteAsync(null);

        Assert.Equal(MacroStore.MaximumMacros, viewModel.SavedMacros.Count);
        Assert.Equal("yy", Assert.Single(viewModel.SavedMacros[3].Steps).Text);
        Assert.DoesNotContain(viewModel.SavedMacros, macro => macro.Name == "extra");
    }

    [Fact]
    public async Task DeletingASavedMacroSticks()
    {
        using var storage = new TemporaryStorage();
        var viewModel = CreateViewModel(new StubDialogService { Answer = "消す対象" });
        viewModel.ToggleMacroRecordingCommand.Execute(null);
        Type(viewModel, "x");
        viewModel.ToggleMacroRecordingCommand.Execute(null);
        await viewModel.SaveMacroAsCommand.ExecuteAsync(null);

        viewModel.DeleteSavedMacroCommand.Execute(viewModel.SavedMacros.Single());

        Assert.Empty(viewModel.SavedMacros);
        Assert.Empty(CreateViewModel().SavedMacros);
    }

    [Fact]
    public async Task SavedStepsAreNotChangedByLaterRecording()
    {
        using var storage = new TemporaryStorage();
        var viewModel = CreateViewModel(new StubDialogService { Answer = "写し" });
        viewModel.ToggleMacroRecordingCommand.Execute(null);
        Type(viewModel, "元");
        viewModel.ToggleMacroRecordingCommand.Execute(null);
        await viewModel.SaveMacroAsCommand.ExecuteAsync(null);

        var saved = viewModel.SavedMacros.Single();
        viewModel.ToggleMacroRecordingCommand.Execute(null);
        Type(viewModel, "後");

        Assert.Equal("元", Assert.Single(saved.Steps).Text);
    }

    [Fact]
    public void MotionsMoveAndExtendTheSelection() => fixture.Run(() =>
    {
        var viewModel = OpenViewModel();
        var document = viewModel.Documents.Single();
        document.Text = "alpha beta";
        document.CaretIndex = 0;

        Replay(viewModel, new MacroStep { Kind = MacroStepKind.MoveCaret, Motion = MacroMotion.LineEnd });
        Assert.Equal(10, document.CaretIndex);
        Assert.False(document.HasSelection);

        Replay(viewModel, new MacroStep { Kind = MacroStepKind.MoveCaret, Motion = MacroMotion.WordLeft, ExtendSelection = true });
        Assert.Equal("beta", document.SelectedText);

        Replay(viewModel, new MacroStep { Kind = MacroStepKind.MoveCaret, Motion = MacroMotion.DocumentStart });
        Assert.Equal(0, document.CaretIndex);
        Assert.False(document.HasSelection);
    });

    [Fact]
    public void DeleteRemovesOneCharacterOnEachSide() => fixture.Run(() =>
    {
        var viewModel = OpenViewModel();
        var document = viewModel.Documents.Single();
        document.Text = "abcd";
        document.CaretIndex = 2;

        Replay(viewModel, new MacroStep { Kind = MacroStepKind.DeleteBack });
        Assert.Equal("acd", document.Text);

        Replay(viewModel, new MacroStep { Kind = MacroStepKind.DeleteForward });
        Assert.Equal("ad", document.Text);
    });

    [Fact]
    public void DeleteTakesTheSelectionWhenThereIsOne() => fixture.Run(() =>
    {
        var viewModel = OpenViewModel();
        var document = viewModel.Documents.Single();
        document.Text = "abcd";
        document.SelectionStart = 1;
        document.SelectionLength = 2;

        Replay(viewModel, new MacroStep { Kind = MacroStepKind.DeleteBack });

        Assert.Equal("ad", document.Text);
        Assert.False(document.HasSelection);
    });

    [Fact]
    public void FindNextSelectsTheMatchAndWrapsAround() => fixture.Run(() =>
    {
        var viewModel = OpenViewModel();
        var document = viewModel.Documents.Single();
        document.Text = "one two one";
        document.CaretIndex = 0;
        var find = new MacroStep { Kind = MacroStepKind.FindNext, Text = "one" };

        foreach (var expected in new[] { 0, 8, 0 })
        {
            Replay(viewModel, find);
            Assert.Equal(expected, document.SelectionStart);
            Assert.Equal(3, document.SelectionLength);
        }

        Replay(viewModel, new MacroStep { Kind = MacroStepKind.FindNext, Text = "見つからない" });
        Assert.Equal(0, document.SelectionStart);
    });

    [Fact]
    public void ABrokenRegexDoesNotChangeTheDocument() => fixture.Run(() =>
    {
        var viewModel = OpenViewModel();
        var document = viewModel.Documents.Single();
        document.Text = "abc";

        Replay(viewModel, new MacroStep { Kind = MacroStepKind.FindNext, Text = "[", UseRegex = true });

        Assert.Equal("abc", document.Text);
        Assert.False(document.HasSelection);
    });

    [Theory]
    [InlineData(MacroMotion.LineUp, 1)]
    [InlineData(MacroMotion.LineDown, 5)]
    public void MacroVerticalMotionStaysPutAtTheEdge(MacroMotion motion, int caret) => fixture.Run(() =>
    {
        var viewModel = OpenViewModel();
        var document = viewModel.Documents.Single();
        document.Text = "abc\ndef";
        document.CaretIndex = caret;

        Replay(viewModel, new MacroStep { Kind = MacroStepKind.MoveCaret, Motion = motion });

        Assert.Equal(caret, document.CaretIndex);
    });

    [Fact]
    public void InsertedNewLinesFollowTheDocument()
    {
        var document = CreateViewModel().Documents.Single();
        document.Text = "a\r\nb";
        document.CaretIndex = document.Text.Length;

        document.InsertText("\n");

        Assert.Equal("a\r\nb\r\n", document.Text);
    }

    private static void Type(MainWindowViewModel viewModel, string text)
        => viewModel.RecordMacroStep(new MacroStep { Kind = MacroStepKind.InsertText, Text = text });

    private static MacroStep Motion(MacroMotion motion)
        => new() { Kind = MacroStepKind.MoveCaret, Motion = motion };

    private static MainWindowViewModel CreateViewModel(StubDialogService? dialogs = null)
        => new(new EmptyDocumentFileService(), dialogs ?? new StubDialogService(), new AppSettings());

    private sealed class StubDialogService : IEditorDialogService
    {
        public string? Answer { get; set; }

        public Task<IReadOnlyList<string>> PickOpenPathsAsync()
            => Task.FromResult<IReadOnlyList<string>>([]);

        public Task<string?> PickSavePathAsync(string suggestedFileName) => Task.FromResult<string?>(null);

        public Task<UnsavedDocumentDecision> ConfirmUnsavedAsync(string documentName)
            => Task.FromResult(UnsavedDocumentDecision.Discard);

        public Task ShowErrorAsync(string title, string message) => Task.CompletedTask;

        public Task<int?> PickLineNumberAsync(int currentLine, int maximumLine) => Task.FromResult<int?>(null);

        public Task<string?> PromptTextAsync(string title, string message, string initialText)
            => Task.FromResult(Answer);

        public Task<bool> ConfirmAsync(string title, string message) => Task.FromResult(false);

        public Task<GrepQuery?> PickGrepQueryAsync(GrepQuery initial) => Task.FromResult<GrepQuery?>(null);

        public Task CheckForUpdatesAsync(bool manually) => Task.CompletedTask;
    }
}
