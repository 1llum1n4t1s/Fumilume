using System.Diagnostics;
using System.Text.Json;
using Fumilume.Services;
using Fumilume.ViewModels;

namespace Fumilume.Tests;

/// <summary>
/// フォルダー更新（MainWindowViewModel.RefreshFolderCommand、中身は MergeNodes）。
/// 列挙結果に合わせて同じノードを残したまま差分だけ反映するので、ウィンドウ無しで多数のファイルを使って確かめる。
/// TreeView が選択を保つかどうか（画面側）は ReviewExplorerSettingsE2ETests が持つ。
/// </summary>
[Collection(HeadlessAppCollection.Name)]
public sealed class FolderRefreshMergeTests(HeadlessAppFixture fixture)
{
    /// <summary>大きなフォルダーで差分が通知を出さないことを確かめるテストだけが使う件数。</summary>
    private const int LargeFolder = 512;

    /// <summary>ノードの出入りだけを見るテストの件数。ファイルの作成と列挙の費用を抑える。</summary>
    private const int SmallFolder = 32;

    private sealed class Opened(MainWindowViewModel viewModel, string folder) : IDisposable
    {
        public MainWindowViewModel ViewModel { get; } = viewModel;

        public string Folder { get; } = folder;

        public FolderTreeNode Root => ViewModel.FolderRoots.Single();

        public void Dispose() => ViewModel.CloseFolderCommand.Execute(null);
    }

    private void Run(Func<Opened, Task> body, int fileCount = SmallFolder) => fixture.Run(() =>
    {
        using var storage = new TemporaryStorage();
        var folder = Directory.CreateDirectory(Path.Combine(storage.Path, "workspace")).FullName;
        for (var index = 0; index < fileCount; index++)
        {
            File.WriteAllText(Path.Combine(folder, $"file-{index:D4}.txt"), $"本文{index}");
        }

        var viewModel = new MainWindowViewModel(
            new DocumentFileService(),
            new FolderRefreshDialogs(),
            new AppSettings { CheckUpdatesOnStartup = false, RestoreSession = false });
        SingleThreadedAsync.Run(async () =>
        {
            await viewModel.OpenFolderPathAsync(folder);
            using var opened = new Opened(viewModel, folder);
            await body(opened);
        });
    });

    [Fact]
    public void AnUnchangedFolderRefreshesWithoutTouchingTheNodeList() => Run(async opened =>
    {
        var root = opened.Root;
        var original = root.Children.ToArray();
        var notifications = 0;
        root.Children.CollectionChanged += (_, _) => notifications++;
        var elapsed = Stopwatch.StartNew();

        await opened.ViewModel.RefreshFolderCommand.ExecuteAsync(null);

        elapsed.Stop();
        Assert.Equal(0, notifications);
        Assert.Equal(original, root.Children);
        WriteArtifact(original.Length, elapsed.Elapsed.TotalMilliseconds);
    }, LargeFolder);

    [Fact]
    public void RefreshKeepsTheSelectedNodeWhenTheFolderIsUnchanged() => Run(async opened =>
    {
        var selected = opened.Root.Children[SmallFolder / 2];
        await opened.ViewModel.OpenFolderNodeAsync(selected, false);

        await opened.ViewModel.RefreshFolderCommand.ExecuteAsync(null);

        Assert.Same(selected, opened.ViewModel.SelectedFolderNode);
    });

    [Fact]
    public void AFileAddedAtTheTopAppearsFirstAndEveryOtherNodeIsKept() => Run(async opened =>
    {
        var original = opened.Root.Children.ToArray();
        var selected = original[SmallFolder / 2];
        await opened.ViewModel.OpenFolderNodeAsync(selected, false);
        File.WriteAllText(Path.Combine(opened.Folder, "aaa.txt"), "追加");

        await opened.ViewModel.RefreshFolderCommand.ExecuteAsync(null);

        Assert.Equal("aaa.txt", opened.Root.Children[0].Name);
        Assert.Equal(original, opened.Root.Children.Skip(1));
        Assert.Same(selected, opened.ViewModel.SelectedFolderNode);
    });

    [Fact]
    public void AFileDeletedFromTheMiddleDisappearsAndEveryOtherNodeIsKept() => Run(async opened =>
    {
        var original = opened.Root.Children.ToArray();
        var selected = original[SmallFolder / 2];
        await opened.ViewModel.OpenFolderNodeAsync(selected, false);
        File.Delete(original[10].FullPath);

        await opened.ViewModel.RefreshFolderCommand.ExecuteAsync(null);

        Assert.Equal(original.Where((_, index) => index != 10), opened.Root.Children);
        Assert.Same(selected, opened.ViewModel.SelectedFolderNode);
    });

    [Fact]
    public void ASelectedFileThatWasDeletedLeavesNothingSelected() => Run(async opened =>
    {
        var selected = opened.Root.Children[SmallFolder / 2];
        await opened.ViewModel.OpenFolderNodeAsync(selected, false);
        File.Delete(selected.FullPath);

        await opened.ViewModel.RefreshFolderCommand.ExecuteAsync(null);

        Assert.Null(opened.ViewModel.SelectedFolderNode);
    });

    private static void WriteArtifact(int fileCount, double refreshMilliseconds)
    {
        if (Environment.GetEnvironmentVariable("FUMILUME_REVIEW_ARTIFACTS") is not { Length: > 0 } artifacts)
        {
            return;
        }

        Directory.CreateDirectory(artifacts);
        File.WriteAllText(Path.Combine(artifacts, "explorer-refresh.json"), JsonSerializer.Serialize(new
        {
            Environment = "MainWindowViewModel（ウィンドウ無し）",
            FileCount = fileCount,
            UnchangedRefreshMilliseconds = refreshMilliseconds,
            UnchangedCollectionNotifications = 0,
        }, new JsonSerializerOptions { WriteIndented = true }));
    }

    private sealed class FolderRefreshDialogs : IEditorDialogService
    {
        public Task<IReadOnlyList<string>> PickOpenPathsAsync() => Task.FromResult<IReadOnlyList<string>>([]);

        public Task<string?> PickSavePathAsync(string suggestedFileName) => Task.FromResult<string?>(null);

        public Task<UnsavedDocumentDecision> ConfirmUnsavedAsync(string documentName)
            => Task.FromResult(UnsavedDocumentDecision.Discard);

        public Task ShowErrorAsync(string title, string message) => Task.CompletedTask;

        public Task<int?> PickLineNumberAsync(int currentLine, int maximumLine) => Task.FromResult<int?>(null);

        public Task<string?> PromptTextAsync(string title, string message, string initialText)
            => Task.FromResult<string?>(null);

        public Task<bool> ConfirmAsync(string title, string message) => Task.FromResult(true);

        public Task<GrepQuery?> PickGrepQueryAsync(GrepQuery initial) => Task.FromResult<GrepQuery?>(null);

        public Task CheckForUpdatesAsync(bool manually) => Task.CompletedTask;

        public Task CopyTextAsync(string text) => Task.CompletedTask;
    }
}
