using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AvaloniaEdit.Document;
using Fumilume.Services;

namespace Fumilume.ViewModels;

public sealed partial class MainWindowViewModel
{
    internal const int MaximumMacroRepeat = 1000;


    private readonly List<MacroStep> _currentMacro = [];

    private Work? _macroWait;
    private bool _replayingMacro;
    private bool _macroRecordingTruncated;
    private bool _macroPlaybackAborted;
    private object? _macroUndoGroupDescriptor;

    private ObservableCollection<KeyboardMacro>? _savedMacros;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MacroRecordingText))]
    [NotifyPropertyChangedFor(nameof(MacroRecordingTitle))]
    private bool _isRecordingMacro;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MacroRecordingText))]
    [NotifyPropertyChangedFor(nameof(HasRecordedMacro))]
    [NotifyCanExecuteChangedFor(nameof(RunMacroCommand))]
    [NotifyCanExecuteChangedFor(nameof(RunMacroRepeatedlyCommand))]
    [NotifyCanExecuteChangedFor(nameof(SaveMacroAsCommand))]
    private int _recordedStepCount;

    public ObservableCollection<KeyboardMacro> SavedMacros
        => _savedMacros ??= [.. MacroStore.Load().Macros];

    public bool HasRecordedMacro => RecordedStepCount > 0;

    public string MacroRecordingText => $"マクロを記録中（{RecordedStepCount:N0} 手）";

    public string MacroRecordingTitle => IsRecordingMacro ? "マクロの記録を終了" : "マクロの記録を開始";

    internal bool IsCapturingMacro => IsRecordingMacro && !_replayingMacro;

    internal bool IsWaitingToPlayMacro => _macroWait is not null;

    internal Func<bool> CanStartPlayback { get; set; } = () => true;

    internal IReadOnlyList<MacroStep> RecordedSteps => _currentMacro;

    internal Action PreparePlayback { get; set; } = () => { };

    internal Action FinishPlayback { get; set; } = () => { };

    internal Action AlignCaretColumn { get; set; } = () => { };

    internal Action<MacroStep> PlayEditorStep { get; set; }
        = _ => throw new InvalidOperationException("編集画面が接続されていません");

    internal void ReportNotRecorded(string reason)
    {
        if (IsCapturingMacro)
        {
            StatusMessage = $"この操作はマクロに記録できません（{reason}）";
        }
    }

    internal void RecordMacroStep(MacroStep step)
    {
        if (!IsCapturingMacro || _macroRecordingTruncated)
        {
            return;
        }

        if (step.Kind is MacroStepKind.InsertText
            && _currentMacro is [.., { Kind: MacroStepKind.InsertText, Commits: { } commits } last])
        {
            last.Text += step.Text;
            commits.Add(step.Text.Length);
        }
        else if (_currentMacro.Count >= MacroStore.MaximumSteps)
        {
            _macroRecordingTruncated = true;
            StatusMessage = $"これ以上記録できません（上限 {MacroStore.MaximumSteps:N0} 手）";
        }
        else
        {
            if (step.Kind is MacroStepKind.InsertText)
            {
                step.Commits = [step.Text.Length];
            }

            _currentMacro.Add(step);
        }

        RecordedStepCount = _currentMacro.Count;
    }

    [RelayCommand]
    private void ToggleMacroRecording()
    {
        if (IsRecordingMacro)
        {
            IsRecordingMacro = false;
            StatusMessage = _macroRecordingTruncated
                ? $"マクロを記録しました（{RecordedStepCount:N0} 手。上限に達したため、その後の操作は記録していません）"
                : RecordedStepCount > 0
                    ? $"マクロを記録しました（{RecordedStepCount:N0} 手）"
                    : "記録した操作がありません";
            return;
        }

        _currentMacro.Clear();
        _macroRecordingTruncated = false;
        RecordedStepCount = 0;
        IsRecordingMacro = true;
        StatusMessage = "マクロの記録を始めました。終えるにはもう一度 Shift+F1 を押します";
    }

    [RelayCommand(CanExecute = nameof(HasRecordedMacro))]
    private Task RunMacroAsync() => PlayAsync(_currentMacro, repeat: 1);

    [RelayCommand(CanExecute = nameof(HasRecordedMacro))]
    private async Task RunMacroRepeatedlyAsync()
    {
        var answer = await _dialogs.PromptTextAsync(
            "マクロの実行",
            $"実行する回数（1〜{MaximumMacroRepeat:N0}）",
            "1");
        if (answer is null)
        {
            return;
        }

        if (!int.TryParse(answer.Trim(), out var repeat) || repeat < 1)
        {
            StatusMessage = "回数には 1 以上の数を入れてください";
            return;
        }

        await PlayAsync(_currentMacro, Math.Min(repeat, MaximumMacroRepeat));
    }

    [RelayCommand(CanExecute = nameof(HasRecordedMacro))]
    private async Task SaveMacroAsAsync()
    {
        var name = await _dialogs.PromptTextAsync("マクロの保存", "名前", $"マクロ {SavedMacros.Count + 1}");
        if (name is null)
        {
            return;
        }

        name = name.Trim();
        if (name.Length == 0)
        {
            StatusMessage = "名前を入れてください";
            return;
        }

        var saved = new KeyboardMacro { Name = name, Steps = [.. _currentMacro.Select(Copy)] };
        if (SavedMacros.FirstOrDefault(macro => macro.Name == name) is { } existing)
        {
            SavedMacros[SavedMacros.IndexOf(existing)] = saved;
        }
        else if (SavedMacros.Count >= MacroStore.MaximumMacros)
        {
            await _dialogs.ShowErrorAsync(
                "マクロを保存できません",
                $"保存できるマクロは {MacroStore.MaximumMacros} 本までです。コマンドパレットから不要なものを削除できます。保存済みと同じ名前を指定すると置き換えられます。");
            return;
        }
        else
        {
            SavedMacros.Add(saved);
        }

        StatusMessage = PersistMacros()
            ? $"「{name}」を保存しました"
            : "マクロを保存できませんでした";
    }

    [RelayCommand]
    private Task RunSavedMacroAsync(KeyboardMacro? macro)
        => macro is null ? Task.CompletedTask : PlayAsync(macro.Steps, repeat: 1);

    [RelayCommand]
    private void DeleteSavedMacro(KeyboardMacro? macro)
    {
        if (macro is null || !SavedMacros.Remove(macro))
        {
            return;
        }

        StatusMessage = PersistMacros()
            ? $"「{macro.Name}」を消しました"
            : "マクロを保存できませんでした";
    }

    private bool PersistMacros() => MacroStore.Save(new MacroLibrary { Macros = [.. SavedMacros] });

    private async Task PlayAsync(IReadOnlyList<MacroStep> steps, int repeat)
    {
        if (_macroWait is not null || _replayingMacro || !CanStartPlayback()
            || SelectedDocument is not { } document || steps.Count == 0)
        {
            return;
        }
        steps = steps.Select(Copy).ToArray();

        using var work = await WaitForFileOperationsAsync(document);
        if (work is null)
        {
            return;
        }

        var restorePreview = ShowEditorForPlayback(document, steps);
        PreparePlayback();
        var before = LookOf(document);
        _replayingMacro = true;
        _macroPlaybackAborted = false;
        var undoStack = document.EditorDocument.UndoStack;
        _macroUndoGroupDescriptor = new object();
        undoStack.StartUndoGroup(_macroUndoGroupDescriptor);
        try
        {
            for (var round = 0; round < repeat; round++)
            {
                foreach (var step in steps)
                {
                    if (!ReferenceEquals(SelectedDocument, document))
                    {
                        StatusMessage = "文書が切り替わったためマクロを中止しました";
                        return;
                    }

                    await ApplyAsync(step);
                    if (_macroPlaybackAborted)
                    {
                        return;
                    }
                }
            }
        }
        finally
        {
            try
            {
                undoStack.EndUndoGroup();
            }
            finally
            {
                _macroUndoGroupDescriptor = null;
                _replayingMacro = false;
                if (restorePreview)
                {
                    document.IsMarkdownPreview = true;
                }
                else if (ReferenceEquals(SelectedDocument, document) && document.IsEditorVisible
                    && before != LookOf(document))
                {
                    document.RequestReveal();
                }

                FinishPlayback();
            }
        }

        StatusMessage = repeat == 1
            ? $"マクロを実行しました（{steps.Count:N0} 手）"
            : $"マクロを {repeat:N0} 回実行しました（{steps.Count:N0} 手）";
    }

    private async Task<Work?> WaitForFileOperationsAsync(DocumentViewModel document)
    {
        var work = Order.Accept(WorkKind.Macro, "マクロの実行", document, () => PathOf(document));
        var turn = work.StartAsync();
        if (turn.IsCompleted)
        {
            return work;
        }

        _macroWait = work;
        StatusMessage = "ファイルの保存・読み込みの完了を待っています（Esc で中止）";
        await turn;
        if (ReferenceEquals(_macroWait, work))
        {
            _macroWait = null;
        }

        if (!work.Withdrawn && CanStartPlayback())
        {
            if (ReferenceEquals(SelectedDocument, document))
            {
                return work;
            }

            StatusMessage = "文書が切り替わったためマクロを中止しました";
        }

        work.Dispose();
        return null;
    }

    private static bool ShowEditorForPlayback(DocumentViewModel document, IReadOnlyList<MacroStep> steps)
    {
        if (document.IsCsvPreview && steps.Any(step => step.Kind != MacroStepKind.Command
            || step.Command is not (EditorCommandId.AppendCsvRow or EditorCommandId.AppendCsvColumn)))
        {
            document.IsCsvPreview = false;
        }

        if (!document.IsMarkdownPreview || steps.All(step => step.Kind == MacroStepKind.Command))
        {
            return false;
        }

        document.IsMarkdownPreview = false;
        return true;
    }

    internal void StopMacro()
    {
        if (_macroWait is not { } wait)
        {
            return;
        }

        _macroWait = null;
        Order.Withdraw(wait);
        StatusMessage = "マクロを中止しました";
    }

    private void StopMacroWaitingForAnotherDocument(WorkspaceTabViewModel? selected)
    {
        if (selected is null || _macroWait is not { } wait || ReferenceEquals(wait.Document, selected))
        {
            return;
        }

        StopMacro();
        StatusMessage = "文書が切り替わったためマクロを中止しました";
    }

    private Task ApplyAsync(MacroStep step)
    {
        if (step.Kind == MacroStepKind.Command)
        {
            return RunEditorCommandCoreAsync(step.Command, _macroUndoGroupDescriptor);
        }

        PlayEditorStep(step);
        return Task.CompletedTask;
    }

    private static (ITextSourceVersion?, int, int, int) LookOf(DocumentViewModel document)
        => (document.EditorDocument.Version, document.CaretIndex, document.SelectionStart, document.SelectionLength);

    private static MacroStep Copy(MacroStep step) => new()
    {
        Kind = step.Kind,
        Command = step.Command,
        Text = step.Text,
        Motion = step.Motion,
        ExtendSelection = step.ExtendSelection,
        MatchCase = step.MatchCase,
        UseRegex = step.UseRegex,
        WholeWords = step.WholeWords,
        Commits = step.Commits is null ? null : [.. step.Commits],
    };
}
