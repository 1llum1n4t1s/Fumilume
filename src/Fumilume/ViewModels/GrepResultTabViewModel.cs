using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Fumilume.Services;

namespace Fumilume.ViewModels;

public sealed partial class GrepResultTabViewModel : WorkspaceTabViewModel, IDisposable
{
    private readonly IGrepService _grep;
    private readonly Func<GrepMatch, Task> _openMatchAsync;
    private CancellationTokenSource? _cancellation;
    private bool _disposed;

    public GrepResultTabViewModel(
        GrepQuery query,
        IGrepService grep,
        Func<GrepMatch, Task> openMatchAsync,
        Func<WorkspaceTabViewModel, Task> closeAsync)
        : base(closeAsync)
    {
        Query = query;
        _grep = grep;
        _openMatchAsync = openMatchAsync;
    }

    public GrepQuery Query { get; }

    public ObservableCollection<GrepMatchItem> Matches { get; } = [];

    public override string TabTitle => $"検索: {Query.Pattern}";

    public override string TabTooltip => Query.Describe();

    public override bool IsGrepTab => true;

    [ObservableProperty]
    private GrepMatchItem? _selectedMatch;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNoMatches))]
    private bool _isSearching;

    [ObservableProperty]
    private string _status = "検索しています…";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNoMatches))]
    private bool _hasCompleted;

    public bool HasNoMatches => HasCompleted && !IsSearching && Matches.Count == 0;

    public async Task RunAsync()
    {
        if (IsSearching || _disposed)
        {
            return;
        }

        _cancellation?.Dispose();
        _cancellation = new CancellationTokenSource();
        var token = _cancellation.Token;

        Matches.Clear();
        SelectedMatch = null;
        HasCompleted = false;
        IsSearching = true;
        Status = $"{Query.Folder} を検索しています…";
        NotifyCommandStates();

        try
        {
            var result = await Task.Run(() => _grep.SearchAsync(Query, token), token);
            token.ThrowIfCancellationRequested();
            if (_disposed) return;
            foreach (var match in result.Matches)
            {
                Matches.Add(new GrepMatchItem(match));
            }

            SelectedMatch = Matches.FirstOrDefault();
            Status = Describe(result);
        }
        catch (OperationCanceledException)
        {
            if (!_disposed) Status = $"検索を中止しました（{Matches.Count:N0} 件）";
        }
        catch (Exception ex)
        {
            if (_disposed) return;
            AppLogger.For<GrepResultTabViewModel>().Error($"検索に失敗しました: {Query.Describe()}", ex);
            Status = $"検索できませんでした（{ex.Message}）";
        }
        finally
        {
            if (!_disposed)
            {
                IsSearching = false;
                HasCompleted = true;
                OnPropertyChanged(nameof(HasNoMatches));
                NotifyCommandStates();
            }
        }
    }

    private static string Describe(GrepResult result)
    {
        var status = result.Matches.Count == 0
            ? $"見つかりませんでした（{result.SearchedFiles:N0} ファイルを検索）"
            : $"{result.Matches.Count:N0} 件（{result.SearchedFiles:N0} ファイル）";
        if (result.ReachedLimit)
        {
            status += $" ※ {GrepService.MaximumMatches:N0} 件で打ち切りました";
        }

        if (result.SkippedFiles > 0)
        {
            status += $" ／ 読めない {result.SkippedFiles:N0} ファイルは除外";
        }

        if (result.Notice is { } notice)
        {
            status += $" ／ {notice}";
        }

        return status;
    }

    public GrepMatchItem? ListSelection
    {
        get => SelectedMatch;
        set
        {
            if (value is not null)
            {
                SelectedMatch = value;
            }
        }
    }

    private bool CanOpenSelected() => SelectedMatch is not null;

    [RelayCommand(CanExecute = nameof(CanOpenSelected))]
    private Task OpenSelectedAsync()
        => SelectedMatch is { } item ? _openMatchAsync(item.Match) : Task.CompletedTask;

    private bool CanCancelSearch() => IsSearching;

    [RelayCommand(CanExecute = nameof(CanCancelSearch))]
    private void CancelSearch() => _cancellation?.Cancel();

    private bool CanSearchAgain() => !IsSearching;

    [RelayCommand(CanExecute = nameof(CanSearchAgain))]
    private Task SearchAgainAsync() => RunAsync();

    partial void OnSelectedMatchChanged(GrepMatchItem? value)
    {
        OnPropertyChanged(nameof(ListSelection));
        OpenSelectedCommand.NotifyCanExecuteChanged();
    }

    private void NotifyCommandStates()
    {
        CancelSearchCommand.NotifyCanExecuteChanged();
        SearchAgainCommand.NotifyCanExecuteChanged();
        OpenSelectedCommand.NotifyCanExecuteChanged();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _cancellation?.Cancel();
        _cancellation?.Dispose();
        _cancellation = null;
    }
}

public sealed class GrepMatchItem(GrepMatch match)
{
    public GrepMatch Match { get; } = match;

    public string Location => $"{Path.GetFileName(Match.FilePath)} ({Match.LineNumber:N0})";

    public string Preview => Match.LineText.Trim();

    public string Tooltip => $"{Match.FilePath}\n{Match.LineNumber:N0} 行 {Match.Column:N0} 桁";
}
