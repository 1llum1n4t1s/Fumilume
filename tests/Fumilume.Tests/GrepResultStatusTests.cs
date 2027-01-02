using Fumilume.Services;
using Fumilume.ViewModels;

namespace Fumilume.Tests;

public sealed class GrepResultStatusTests
{
    private static readonly GrepQuery Query = new("needle", @"C:\tmp\search", "*", true, false, false);

    private static GrepMatch Match(int line) => new(@"C:\tmp\search\text.txt", line, 1, "needle");

    [Fact]
    public async Task NoMatchesInOneSearchedFile()
    {
        var tab = CreateTab(new GrepResult([], SearchedFiles: 1, SkippedFiles: 0, ReachedLimit: false));

        await tab.RunAsync();

        Assert.Equal("見つかりませんでした（1 ファイルを検索）", tab.Status);
    }

    [Fact]
    public async Task NoMatchesAndAnUnreadableFile()
    {
        var tab = CreateTab(new GrepResult([], SearchedFiles: 1, SkippedFiles: 1, ReachedLimit: false));

        await tab.RunAsync();

        Assert.Equal("見つかりませんでした（1 ファイルを検索） ／ 読めない 1 ファイルは除外", tab.Status);
    }

    [Fact]
    public async Task OnlyUnreadableFiles()
    {
        var tab = CreateTab(new GrepResult([], SearchedFiles: 0, SkippedFiles: 1, ReachedLimit: false));

        await tab.RunAsync();

        Assert.Equal("見つかりませんでした（0 ファイルを検索） ／ 読めない 1 ファイルは除外", tab.Status);
    }

    [Fact]
    public async Task AMatchAndAnUnreadableFile()
    {
        var tab = CreateTab(new GrepResult([Match(1)], SearchedFiles: 1, SkippedFiles: 1, ReachedLimit: false));

        await tab.RunAsync();

        Assert.Equal("1 件（1 ファイル） ／ 読めない 1 ファイルは除外", tab.Status);
    }

    [Fact]
    public async Task AMatchInOneFile()
    {
        var tab = CreateTab(new GrepResult([Match(1)], SearchedFiles: 1, SkippedFiles: 0, ReachedLimit: false));

        await tab.RunAsync();

        Assert.Equal("1 件（1 ファイル）", tab.Status);
    }

    [Fact]
    public async Task TheMatchLimitIsReportedBeforeTheUnreadableFiles()
    {
        var matches = Enumerable.Range(1, GrepService.MaximumMatches).Select(Match).ToArray();
        var tab = CreateTab(new GrepResult(matches, SearchedFiles: 1, SkippedFiles: 1, ReachedLimit: true));

        await tab.RunAsync();

        Assert.Equal(
            $"{GrepService.MaximumMatches:N0} 件（1 ファイル） ※ {GrepService.MaximumMatches:N0} 件で打ち切りました ／ 読めない 1 ファイルは除外",
            tab.Status);
    }

    [Fact]
    public async Task TheMatchesAreListedInTheOrderTheyWereFoundAndTheFirstIsSelected()
    {
        var found = new[] { Match(3), Match(5) };
        var tab = CreateTab(new GrepResult(found, SearchedFiles: 1, SkippedFiles: 0, ReachedLimit: false));

        await tab.RunAsync();

        Assert.Equal(found, tab.Matches.Select(item => item.Match));
        Assert.Equal(found[0], tab.SelectedMatch?.Match);
    }

    [Fact]
    public async Task ASearchThatIsCancelledReportsWhatWasCollected()
    {
        var tab = CreateTab(new ThrowingGrepService(new OperationCanceledException()));

        await tab.RunAsync();

        Assert.Equal("検索を中止しました（0 件）", tab.Status);
    }

    [Fact]
    public async Task ASearchThatFailsReportsTheReason()
    {
        var tab = CreateTab(new ThrowingGrepService(new InvalidOperationException("壊れた")));

        await tab.RunAsync();

        Assert.Equal("検索できませんでした（壊れた）", tab.Status);
    }

    [Theory]
    [InlineData("*.txt;/dir/*.txt", "", "1 件（1 ファイル）", "「/dir/*.txt」")]
    [InlineData("/dir/*.txt", "", "見つかりませんでした（0 ファイルを検索）", "「/dir/*.txt」")]
    [InlineData("*.txt", "foo.", "見つかりませんでした（0 ファイルを検索）", "この名前は扱えません")]
    public async Task TheReasonForNotSearchingReachesTheStatus(
        string mask, string folder, string summary, string reason)
    {
        Assert.SkipWhen(folder.Length > 0 && !OperatingSystem.IsWindows(), "扱えない名前は Windows の規則。");
        using var storage = new TemporaryStorage();
        File.WriteAllText(Path.Combine(storage.Path, "a.txt"), "needle");
        var query = new GrepQuery("needle", Path.Combine(storage.Path, folder), mask, false, false, false);
        var tab = new GrepResultTabViewModel(
            query, new GrepService(new DocumentFileService()), _ => Task.CompletedTask, _ => Task.CompletedTask);

        await tab.RunAsync();

        Assert.StartsWith(summary + " ／ ", tab.Status);
        Assert.Contains(reason, tab.Status);
    }

    private static GrepResultTabViewModel CreateTab(GrepResult result) => CreateTab(new FakeGrepService(result));

    private static GrepResultTabViewModel CreateTab(IGrepService grep)
        => new(Query, grep, _ => Task.CompletedTask, _ => Task.CompletedTask);

    private sealed class FakeGrepService(GrepResult result) : IGrepService
    {
        public Task<GrepResult> SearchAsync(GrepQuery query, CancellationToken cancellationToken = default)
            => Task.FromResult(result);
    }

    private sealed class ThrowingGrepService(Exception failure) : IGrepService
    {
        public Task<GrepResult> SearchAsync(GrepQuery query, CancellationToken cancellationToken = default)
            => Task.FromException<GrepResult>(failure);
    }
}
