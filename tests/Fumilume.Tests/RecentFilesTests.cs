using Fumilume.Services;
using Fumilume.ViewModels;

namespace Fumilume.Tests;

/// <summary>開いたファイルの履歴（文書ツールバーの履歴ボタンのメニューとコマンドパレット）を、実ファイルで確認する。</summary>
[Collection(HeadlessAppCollection.Name)]
public sealed class RecentFilesTests(HeadlessAppFixture fixture)
{
    [Fact]
    public void OpenedFilesAreListedNewestFirst() => RunWithFiles(3, async (vm, paths) =>
    {
        await vm.OpenPathsAsync([paths[0]]);
        await vm.OpenPathsAsync([paths[1]]);
        await vm.OpenPathsAsync([paths[2]]);

        Assert.Equal([paths[2], paths[1], paths[0]], vm.RecentFilePaths);
    });

    [Fact]
    public void OpeningAnAlreadyOpenFileMovesItToTheFront() => RunWithFiles(2, async (vm, paths) =>
    {
        await vm.OpenPathsAsync(paths);

        await vm.OpenPathsAsync([paths[0]]);

        Assert.Equal([paths[0], paths[1]], vm.RecentFilePaths);
    });

    [Fact]
    public void ClosingATabKeepsItInTheHistory() => RunWithFiles(1, async (vm, paths) =>
    {
        await vm.OpenPathsAsync(paths);

        await vm.Documents.First(document => document.FilePath == paths[0]).CloseTabCommand.ExecuteAsync(null);

        Assert.Equal([paths[0]], vm.RecentFilePaths);
    });

    [Fact]
    public void TheHistoryKeepsTheNewestThirty() => RunWithFiles(35, async (vm, paths) =>
    {
        foreach (var path in paths)
        {
            await vm.OpenPathsAsync([path]);
        }

        Assert.Equal(paths.Reverse().Take(AppSettingsDefaults.MaximumRecentFiles), vm.RecentFilePaths);
    });

    [Fact]
    public void OpeningAHistoryEntryOpensTheFile() => RunWithFiles(2, async (vm, paths) =>
    {
        await vm.OpenPathsAsync(paths);
        await vm.Documents.First(document => document.FilePath == paths[0]).CloseTabCommand.ExecuteAsync(null);

        await vm.OpenRecentFileAsync(paths[0]);

        Assert.Equal(paths[0], vm.SelectedDocument?.FilePath);
    });

    [Fact]
    public void OpeningAMissingHistoryEntryDropsItAndOpensNothing() => RunWithFiles(2, async (vm, paths) =>
    {
        await vm.OpenPathsAsync(paths);
        await vm.Documents.First(document => document.FilePath == paths[0]).CloseTabCommand.ExecuteAsync(null);
        File.Delete(paths[0]);

        await vm.OpenRecentFileAsync(paths[0]);

        Assert.Equal([paths[1]], vm.RecentFilePaths);
        Assert.DoesNotContain(vm.Documents, document => document.FilePath == paths[0]);
    });

    [Fact]
    public void TheMenuListsEachFileWithItsPathAsTheTooltipAndEndsWithClear() => RunWithFiles(["a_b.txt"], async (vm, paths) =>
    {
        await vm.OpenPathsAsync(paths);

        var menu = vm.BuildRecentFilesMenu();

        Assert.Equal(["a__b.txt  —  docs", string.Empty, "履歴を消去"], menu.Select(entry => entry.Header));
        Assert.Equal(paths[0], menu[0].ToolTip);
    });

    [Fact]
    public void ClearingTheHistoryLeavesOnlyTheDisabledNoneEntry() => RunWithFiles(2, async (vm, paths) =>
    {
        await vm.OpenPathsAsync(paths);

        vm.ClearRecentFiles();

        var entry = Assert.Single(vm.BuildRecentFilesMenu());
        Assert.False(entry.IsEnabled);
    });

    [Fact]
    public void TheHistoryIsSavedToTheSettingsFile() => RunWithFiles(1, async (vm, paths) =>
    {
        await vm.OpenPathsAsync(paths);

        Assert.Equal([paths[0]], SettingsService.Load().RecentFiles);
    });

    [Fact]
    public void LoadingDropsBlankAndDuplicateEntriesAndKeepsTheNewestThirty() => fixture.Run(() =>
    {
        using var storage = new TemporaryStorage();
        var names = Enumerable.Range(0, 40).Select(index => $"C:/docs/f{index}.txt").ToList();
        var json = "{\"RecentFiles\":[\"\",null,\"C:/DOCS/F0.TXT\"," + string.Join(",", names.Select(name => $"\"{name}\"")) + "]}";
        File.WriteAllText(Path.Combine(storage.Path, "settings.json"), json);

        Assert.Equal(["C:/DOCS/F0.TXT", .. names.Skip(1).Take(29)], SettingsService.Load().RecentFiles);
    });

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"RecentFiles\":null}")]
    public void AnOlderSettingsFileLoadsWithAnEmptyHistory(string json) => fixture.Run(() =>
    {
        using var storage = new TemporaryStorage();
        File.WriteAllText(Path.Combine(storage.Path, "settings.json"), json);

        Assert.Empty(SettingsService.Load().RecentFiles);
    });

    [Fact]
    public void TheCommandPaletteListsTheHistory() => RunWithFiles(1, async (vm, paths) =>
    {
        await vm.OpenPathsAsync(paths);

        vm.CommandPaletteQuery = "最近開いたファイル";

        Assert.Contains(vm.CommandPaletteResults, entry => entry.Title == "最近開いたファイル: file00.txt");
    });

    private void RunWithFiles(int count, Func<MainWindowViewModel, string[], Task> body)
        => RunWithFiles(Enumerable.Range(0, count).Select(index => $"file{index:D2}.txt").ToArray(), body);

    private void RunWithFiles(string[] names, Func<MainWindowViewModel, string[], Task> body) => fixture.Run(() =>
    {
        using var storage = new TemporaryStorage();
        var folder = Path.Combine(storage.Path, "docs");
        Directory.CreateDirectory(folder);
        var paths = names.Select(name => Path.Combine(folder, name)).ToArray();
        foreach (var path in paths)
        {
            File.WriteAllText(path, "x");
        }

        var vm = new MainWindowViewModel(new DocumentFileService(), new MainWindowE2ETestHelper.Dialogs(), new AppSettings());
        SingleThreadedAsync.Run(() => body(vm, paths));
    });
}
