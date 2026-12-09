using Fumilume.Services;
using Fumilume.ViewModels;

namespace Fumilume.Tests;

/// <summary>タブのメニュー操作（閉じた履歴・一括閉じ・ピン・並べ替え・再読込・コピー）を、実ファイルと fake ダイアログで確認する。</summary>
[Collection(HeadlessAppCollection.Name)]
public sealed class TabActionsTests(HeadlessAppFixture fixture)
{
    // ---- 閉じた履歴 ----

    private static async Task CloseAllAsync(MainWindowViewModel vm, string[] paths)
    {
        await vm.OpenPathsAsync(paths);
        foreach (var path in paths)
        {
            await TabOf(vm, path).CloseTabCommand.ExecuteAsync(null);
        }
    }

    [Fact]
    public void ClosedHistoryShowsTheNewestTenOfThirtyClosedTabs() => RunWithFiles(30, async (vm, dialogs, paths) =>
    {
        await CloseAllAsync(vm, paths);

        Assert.Equal(10, vm.RecentClosedTabPaths.Count);
    });

    [Fact]
    public void ClosedHistoryStartsWithTheNewestClosedTab() => RunWithFiles(30, async (vm, dialogs, paths) =>
    {
        await CloseAllAsync(vm, paths);

        Assert.Equal(paths[29], vm.RecentClosedTabPaths[0]);
    });

    [Fact]
    public void ClosedHistoryEndsWithTheTenthNewestClosedTab() => RunWithFiles(30, async (vm, dialogs, paths) =>
    {
        await CloseAllAsync(vm, paths);

        Assert.Equal(paths[20], vm.RecentClosedTabPaths[9]);
    });

    [Fact]
    public void ReopeningAndClosingATabAgainRecordsItOnce() => RunWithFiles(30, async (vm, dialogs, paths) =>
    {
        await CloseAllAsync(vm, paths);

        await vm.ReopenClosedTabAsync(paths[25]);
        await TabOf(vm, paths[25]).CloseTabCommand.ExecuteAsync(null);

        Assert.Single(vm.RecentClosedTabPaths, item => item == paths[25]);
    });

    [Fact]
    public void ReopeningAndClosingATabAgainMovesItToTheFront() => RunWithFiles(30, async (vm, dialogs, paths) =>
    {
        await CloseAllAsync(vm, paths);

        await vm.ReopenClosedTabAsync(paths[25]);
        await TabOf(vm, paths[25]).CloseTabCommand.ExecuteAsync(null);

        Assert.Equal(paths[25], vm.RecentClosedTabPaths[0]);
    });

    [Fact]
    public void TheHistoryKeepsAtMostTwentyFiveTabs() => RunWithFiles(30, async (vm, dialogs, paths) =>
    {
        await CloseAllAsync(vm, paths);

        // 30 件閉じても残るのは 25 件。26 回目の開き直しは何もしない。
        for (var i = 0; i < 26; i++)
        {
            await vm.ReopenClosedTabAsync();
        }

        Assert.Equal(25, vm.Documents.Count(document => document.FilePath is not null));
    });

    [Fact]
    public void ReopeningEveryClosedTabEmptiesTheHistory() => RunWithFiles(30, async (vm, dialogs, paths) =>
    {
        await CloseAllAsync(vm, paths);

        for (var i = 0; i < 25; i++)
        {
            await vm.ReopenClosedTabAsync();
        }

        Assert.Empty(vm.RecentClosedTabPaths);
    });

    [Fact]
    public void OpeningAFileOverTheEmptyDocumentRecordsNothing() => RunWithFiles(1, async (vm, dialogs, paths) =>
    {
        await vm.OpenPathsAsync([paths[0]]);

        Assert.Empty(vm.RecentClosedTabPaths);
    });

    [Fact]
    public void ReplacingAPreviewTabClosesTheOldPreview() => RunWithFiles(2, async (vm, dialogs, paths) =>
    {
        await vm.OpenFolderFileAsync(paths[0], permanent: false);
        await vm.OpenFolderFileAsync(paths[1], permanent: false);

        Assert.Null(vm.Documents.FirstOrDefault(document => document.FilePath == paths[0]));
    });

    [Fact]
    public void ReplacingAPreviewTabRecordsNothing() => RunWithFiles(2, async (vm, dialogs, paths) =>
    {
        await vm.OpenFolderFileAsync(paths[0], permanent: false);
        await vm.OpenFolderFileAsync(paths[1], permanent: false);

        Assert.Empty(vm.RecentClosedTabPaths);
    });

    [Fact]
    public void RemoveTabCoreRemovesAModifiedTab() => RunWithFiles(1, async (vm, dialogs, paths) =>
    {
        await vm.OpenPathsAsync([paths[0]]);
        var modified = TabOf(vm, paths[0]);
        modified.Text = "edited";

        vm.RemoveTabCore(modified);

        Assert.DoesNotContain(modified, vm.Tabs);
    });

    [Fact]
    public void RemoveTabCoreDoesNotAskAboutUnsavedChanges() => RunWithFiles(1, async (vm, dialogs, paths) =>
    {
        await vm.OpenPathsAsync([paths[0]]);
        TabOf(vm, paths[0]).Text = "edited";

        vm.RemoveTabCore(TabOf(vm, paths[0]));

        Assert.Equal(0, dialogs.UnsavedPrompts);
    });

    [Fact]
    public void RemoveTabCoreRecordsNothing() => RunWithFiles(1, async (vm, dialogs, paths) =>
    {
        await vm.OpenPathsAsync([paths[0]]);

        vm.RemoveTabCore(TabOf(vm, paths[0]));

        Assert.Empty(vm.RecentClosedTabPaths);
    });

    [Fact]
    public void ATabTheUserClosedIsRecorded() => RunWithFiles(1, async (vm, dialogs, paths) =>
    {
        await vm.OpenPathsAsync([paths[0]]);

        await TabOf(vm, paths[0]).CloseTabCommand.ExecuteAsync(null);

        Assert.Equal([paths[0]], vm.RecentClosedTabPaths);
    });

    // ---- RemapClosedTabPaths ----

    [Fact]
    public void RemapRewritesTheClosedPathsUnderARenamedFolder() => RunWithFiles(2, async (vm, dialogs, paths) =>
    {
        await vm.OpenPathsAsync(paths);
        await TabOf(vm, paths[0]).CloseTabCommand.ExecuteAsync(null);
        await TabOf(vm, paths[1]).CloseTabCommand.ExecuteAsync(null);
        var folder = Path.GetDirectoryName(paths[0])!;
        var renamed = folder + "-renamed";

        vm.RemapClosedTabPaths(folder, renamed);

        Assert.Equal(
            [Path.Combine(renamed, Path.GetFileName(paths[1])), Path.Combine(renamed, Path.GetFileName(paths[0]))],
            vm.RecentClosedTabPaths);
    });

    [Fact]
    public void ReopeningAMissingClosedPathDropsItFromTheHistory() => RunWithFiles(2, async (vm, dialogs, paths) =>
    {
        await vm.OpenPathsAsync(paths);
        await TabOf(vm, paths[0]).CloseTabCommand.ExecuteAsync(null);
        await TabOf(vm, paths[1]).CloseTabCommand.ExecuteAsync(null);
        var folder = Path.GetDirectoryName(paths[0])!;
        vm.RemapClosedTabPaths(folder, folder + "-renamed");

        await vm.ReopenClosedTabAsync();

        Assert.Single(vm.RecentClosedTabPaths);
    });

    [Fact]
    public void ReopeningAMissingClosedPathOpensNoTab() => RunWithFiles(2, async (vm, dialogs, paths) =>
    {
        await vm.OpenPathsAsync(paths);
        await TabOf(vm, paths[0]).CloseTabCommand.ExecuteAsync(null);
        await TabOf(vm, paths[1]).CloseTabCommand.ExecuteAsync(null);
        var folder = Path.GetDirectoryName(paths[0])!;
        vm.RemapClosedTabPaths(folder, folder + "-renamed");

        await vm.ReopenClosedTabAsync();

        Assert.DoesNotContain(vm.Documents, document => document.FilePath is not null);
    });

    // ---- 一括閉じ ----

    [Fact]
    public void BulkCloseStopsWhenTheUnsavedPromptIsCancelled() => RunWithFiles(4, async (vm, dialogs, paths) =>
    {
        await vm.OpenPathsAsync(paths);
        TabOf(vm, paths[2]).Text = "edited";
        dialogs.Decision = UnsavedDocumentDecision.Cancel;

        await vm.CloseTabsBelowAsync(TabOf(vm, paths[0]));

        Assert.Equal([paths[0], paths[2], paths[3]], vm.Documents.Select(document => document.FilePath));
    });

    [Fact]
    public void BulkCloseAsksOnlyOnceBeforeItIsCancelled() => RunWithFiles(4, async (vm, dialogs, paths) =>
    {
        await vm.OpenPathsAsync(paths);
        TabOf(vm, paths[2]).Text = "edited";
        dialogs.Decision = UnsavedDocumentDecision.Cancel;

        await vm.CloseTabsBelowAsync(TabOf(vm, paths[0]));

        Assert.Equal(1, dialogs.UnsavedPrompts);
    });

    [Fact]
    public void BulkCloseKeepsPinnedTabs() => RunWithFiles(4, async (vm, dialogs, paths) =>
    {
        await vm.OpenPathsAsync(paths);
        TabOf(vm, paths[3]).IsPinned = true;

        await vm.CloseOtherTabsAsync(TabOf(vm, paths[0]));

        Assert.Equal([paths[3], paths[0]], vm.Documents.Select(document => document.FilePath));
    });

    [Fact]
    public void BulkCloseRecordsTheClosedTabsNewestFirst() => RunWithFiles(4, async (vm, dialogs, paths) =>
    {
        await vm.OpenPathsAsync(paths);
        TabOf(vm, paths[3]).IsPinned = true;

        await vm.CloseOtherTabsAsync(TabOf(vm, paths[0]));

        Assert.Equal([paths[2], paths[1]], vm.RecentClosedTabPaths);
    });

    // ---- ピン・並べ替え ----

    [Fact]
    public void PinnedTabsMoveToTheFrontOfTheirGroup() => RunWithFiles(4, async (vm, dialogs, paths) =>
    {
        await vm.OpenPathsAsync(paths);

        TabOf(vm, paths[2]).IsPinned = true;
        TabOf(vm, paths[0]).IsPinned = true;

        Assert.Equal([paths[2], paths[0], paths[1], paths[3]], vm.Documents.Select(document => document.FilePath));
    });

    [Fact]
    public void UnpinAllUnpinsEveryTab() => RunWithFiles(4, async (vm, dialogs, paths) =>
    {
        await vm.OpenPathsAsync(paths);
        TabOf(vm, paths[2]).IsPinned = true;
        TabOf(vm, paths[0]).IsPinned = true;

        vm.UnpinAllTabs();

        Assert.All(vm.Tabs, tab => Assert.False(tab.IsPinned));
    });

    [Fact]
    public void UnpinAllKeepsTheOriginalOrder() => RunWithFiles(4, async (vm, dialogs, paths) =>
    {
        await vm.OpenPathsAsync(paths);
        TabOf(vm, paths[2]).IsPinned = true;
        TabOf(vm, paths[0]).IsPinned = true;

        vm.UnpinAllTabs();

        Assert.Equal([paths[2], paths[0], paths[1], paths[3]], vm.Documents.Select(document => document.FilePath));
    });

    private static readonly string[] SortNames = ["z.txt", "a.txt", "m.txt", "b.txt"];

    /// <summary>m.txt をピン留めし、設定タブを加え、z.txt を選択した状態。</summary>
    private static async Task PrepareSortAsync(MainWindowViewModel vm, string[] paths)
    {
        await vm.OpenPathsAsync(paths);
        TabOf(vm, paths[2]).IsPinned = true;
        vm.OpenSettingsCommand.Execute(null);
        vm.SelectedTab = TabOf(vm, paths[0]);
    }

    [Fact]
    public void SortByNameOrdersEachGroupSeparately() => RunWithFiles(SortNames, async (vm, dialogs, paths) =>
    {
        await PrepareSortAsync(vm, paths);

        vm.SortTabsByName();

        Assert.Equal(["m.txt", "a.txt", "b.txt", "z.txt"], vm.Documents.Select(document => document.DisplayName));
    });

    [Fact]
    public void SortByNameKeepsTheSettingsTabLast() => RunWithFiles(SortNames, async (vm, dialogs, paths) =>
    {
        await PrepareSortAsync(vm, paths);

        vm.SortTabsByName();

        Assert.True(vm.Tabs[^1].IsSettingsTab);
    });

    [Fact]
    public void SortByNameKeepsTheSelectedTab() => RunWithFiles(SortNames, async (vm, dialogs, paths) =>
    {
        await PrepareSortAsync(vm, paths);

        vm.SortTabsByName();

        Assert.Same(TabOf(vm, paths[0]), vm.SelectedTab);
    });

    [Fact]
    public void ReverseOrdersEachGroupSeparately() => RunWithFiles(SortNames, async (vm, dialogs, paths) =>
    {
        await PrepareSortAsync(vm, paths);
        vm.SortTabsByName();

        vm.ReverseTabOrder();

        Assert.Equal(["m.txt", "z.txt", "b.txt", "a.txt"], vm.Documents.Select(document => document.DisplayName));
    });

    [Fact]
    public void ReverseKeepsTheSettingsTabLast() => RunWithFiles(SortNames, async (vm, dialogs, paths) =>
    {
        await PrepareSortAsync(vm, paths);

        vm.ReverseTabOrder();

        Assert.True(vm.Tabs[^1].IsSettingsTab);
    });

    [Fact]
    public void ReverseKeepsTheSelectedTab() => RunWithFiles(SortNames, async (vm, dialogs, paths) =>
    {
        await PrepareSortAsync(vm, paths);

        vm.ReverseTabOrder();

        Assert.Same(TabOf(vm, paths[0]), vm.SelectedTab);
    });

    [Fact]
    public void MoveToStartPlacesTheTabFirstAmongTheUnpinned() => RunWithFiles(SortNames, async (vm, dialogs, paths) =>
    {
        await PrepareSortAsync(vm, paths);

        vm.MoveTabToStart(TabOf(vm, paths[1]));

        Assert.Equal("a.txt", vm.Tabs[1].TabTitle);
    });

    [Fact]
    public void ThePinnedTabAtTheStartCannotMoveToTheStart() => RunWithFiles(SortNames, async (vm, dialogs, paths) =>
    {
        await PrepareSortAsync(vm, paths);

        Assert.False(vm.CanMoveTabToStart(TabOf(vm, paths[2])));
    });

    [Fact]
    public void MoveToStartKeepsTheSelectedTab() => RunWithFiles(SortNames, async (vm, dialogs, paths) =>
    {
        await PrepareSortAsync(vm, paths);

        vm.MoveTabToStart(TabOf(vm, paths[1]));

        Assert.Same(TabOf(vm, paths[0]), vm.SelectedTab);
    });

    // ---- 新しいタブを下に ----

    private static async Task PrepareNewTabBelowAsync(MainWindowViewModel vm, string[] paths)
    {
        await vm.OpenPathsAsync(paths);
        TabOf(vm, paths[2]).IsPinned = true;
        vm.OpenSettingsCommand.Execute(null);
    }

    [Fact]
    public void NewTabBelowOpensRightAfterTheTab() => RunWithFiles(3, async (vm, dialogs, paths) =>
    {
        await PrepareNewTabBelowAsync(vm, paths);

        // [pinned, 0, 1, settings]: 通常群の先頭タブの直後。
        vm.NewTabBelow(TabOf(vm, paths[0]));

        Assert.Equal(2, vm.Tabs.IndexOf(vm.SelectedTab!));
    });

    [Fact]
    public void NewTabBelowAPinnedTabOpensAtTheStartOfTheUnpinnedGroup() => RunWithFiles(3, async (vm, dialogs, paths) =>
    {
        await PrepareNewTabBelowAsync(vm, paths);

        vm.NewTabBelow(TabOf(vm, paths[2]));

        Assert.Equal(1, vm.Tabs.IndexOf(vm.SelectedTab!));
    });

    [Fact]
    public void NewTabBelowAPinnedTabIsNotPinned() => RunWithFiles(3, async (vm, dialogs, paths) =>
    {
        await PrepareNewTabBelowAsync(vm, paths);

        vm.NewTabBelow(TabOf(vm, paths[2]));

        Assert.False(vm.SelectedTab!.IsPinned);
    });

    [Fact]
    public void NewTabBelowTheSettingsTabOpensBeforeIt() => RunWithFiles(3, async (vm, dialogs, paths) =>
    {
        await PrepareNewTabBelowAsync(vm, paths);

        vm.NewTabBelow(vm.Tabs[^1]);

        Assert.Equal(vm.Tabs.Count - 2, vm.Tabs.IndexOf(vm.SelectedTab!));
    });

    [Fact]
    public void NewTabBelowTheSettingsTabKeepsTheSettingsTabLast() => RunWithFiles(3, async (vm, dialogs, paths) =>
    {
        await PrepareNewTabBelowAsync(vm, paths);

        vm.NewTabBelow(vm.Tabs[^1]);

        Assert.True(vm.Tabs[^1].IsSettingsTab);
    });

    // ---- 再読込 ----

    /// <summary>paths[0] はディスクで書き換え済み、paths[1] は未保存の編集あり。確認を断る。</summary>
    private static async Task PrepareReloadAsync(MainWindowViewModel vm, StubDialogs dialogs, string[] paths)
    {
        await vm.OpenPathsAsync(paths);
        File.WriteAllText(paths[0], "changed on disk");
        TabOf(vm, paths[1]).Text = "edited";
        dialogs.ConfirmResult = false;
    }

    [Fact]
    public void ReloadStopsWhenTheDiscardPromptIsDeclined() => RunWithFiles(3, async (vm, dialogs, paths) =>
    {
        await PrepareReloadAsync(vm, dialogs, paths);

        await vm.ReloadAllTabsAsync();

        // 先に並ぶ paths[0] は読み直され、未保存の paths[1] で止まり、後ろの paths[2] は触れない。
        Assert.Equal(
            ("changed on disk", "edited", "x"),
            (TabOf(vm, paths[0]).Text, TabOf(vm, paths[1]).Text, TabOf(vm, paths[2]).Text));
    });

    [Fact]
    public void ReloadAsksOnlyOnceWhenTheDiscardPromptIsDeclined() => RunWithFiles(3, async (vm, dialogs, paths) =>
    {
        await PrepareReloadAsync(vm, dialogs, paths);

        await vm.ReloadAllTabsAsync();

        Assert.Equal(1, dialogs.Confirmations);
    });

    // ---- コピー ----

    [Fact]
    public void CopyTabNameCopiesTheFileName() => RunWithFiles(2, async (vm, dialogs, paths) =>
    {
        await vm.OpenPathsAsync(paths);
        TabOf(vm, paths[0]).Text = "edited"; // 変更印（●）はタブ名のコピーに含めない。

        await vm.CopyTabNameAsync(TabOf(vm, paths[0]));

        Assert.Equal([Path.GetFileName(paths[0])], dialogs.Copied);
    });

    [Fact]
    public void CopyTabFileUriCopiesTheFileUriOfAModifiedTab() => RunWithFiles(2, async (vm, dialogs, paths) =>
    {
        await vm.OpenPathsAsync(paths);
        var tab = TabOf(vm, paths[0]);
        tab.Text = "edited";

        await vm.CopyTabFileUriAsync(tab);

        Assert.Equal(FileNameRules.ToFileUri(paths[0]), Assert.Single(dialogs.Copied));
    });

    [Fact]
    public void CopyTabMarkdownLinkCopiesALinkToTheFile() => RunWithFiles(2, async (vm, dialogs, paths) =>
    {
        await vm.OpenPathsAsync(paths);

        await vm.CopyTabMarkdownLinkAsync(TabOf(vm, paths[0]));

        Assert.Equal(FileNameRules.ToMarkdownLink(Path.GetFileName(paths[0]), paths[0]), Assert.Single(dialogs.Copied));
    });

    [Fact]
    public void CopyAllTabPathsCopiesEveryPathOnItsOwnLine() => RunWithFiles(2, async (vm, dialogs, paths) =>
    {
        await vm.OpenPathsAsync(paths);

        await vm.CopyAllTabPathsAsync();

        Assert.Equal([string.Join(Environment.NewLine, paths)], dialogs.Copied);
    });

    private static DocumentViewModel TabOf(MainWindowViewModel vm, string path)
        => vm.Documents.First(document => document.FilePath == path);

    private void RunWithFiles(int count, Func<MainWindowViewModel, StubDialogs, string[], Task> body)
        => RunWithFiles(Enumerable.Range(0, count).Select(index => $"file{index:D2}.txt").ToArray(), body);

    private void RunWithFiles(string[] names, Func<MainWindowViewModel, StubDialogs, string[], Task> body) => fixture.Run(() =>
    {
        using var storage = new TemporaryStorage();
        var folder = Path.Combine(storage.Path, "docs");
        Directory.CreateDirectory(folder);
        var paths = names.Select(name => Path.Combine(folder, name)).ToArray();
        foreach (var path in paths)
        {
            File.WriteAllText(path, "x");
        }

        var dialogs = new StubDialogs();
        var vm = new MainWindowViewModel(new DocumentFileService(), dialogs, new AppSettings());
        SingleThreadedAsync.Run(() => body(vm, dialogs, paths));
    });

    private sealed class StubDialogs : IEditorDialogService
    {
        public UnsavedDocumentDecision Decision { get; set; } = UnsavedDocumentDecision.Discard;

        public bool ConfirmResult { get; set; } = true;

        public int UnsavedPrompts { get; private set; }

        public int Confirmations { get; private set; }

        public List<string> Copied { get; } = [];

        public Task<IReadOnlyList<string>> PickOpenPathsAsync() => Task.FromResult<IReadOnlyList<string>>([]);

        public Task<string?> PickSavePathAsync(string suggestedFileName) => Task.FromResult<string?>(null);

        public Task<UnsavedDocumentDecision> ConfirmUnsavedAsync(string documentName)
        {
            UnsavedPrompts++;
            return Task.FromResult(Decision);
        }

        public Task ShowErrorAsync(string title, string message) => Task.CompletedTask;

        public Task<int?> PickLineNumberAsync(int currentLine, int maximumLine) => Task.FromResult<int?>(null);

        public Task<string?> PromptTextAsync(string title, string message, string initialText)
            => Task.FromResult<string?>(null);

        public Task<bool> ConfirmAsync(string title, string message)
        {
            Confirmations++;
            return Task.FromResult(ConfirmResult);
        }

        public Task<GrepQuery?> PickGrepQueryAsync(GrepQuery initial) => Task.FromResult<GrepQuery?>(null);

        public Task CheckForUpdatesAsync(bool manually) => Task.CompletedTask;

        public Task CopyTextAsync(string text)
        {
            Copied.Add(text);
            return Task.CompletedTask;
        }
    }
}
