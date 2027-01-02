using System.Text;
using System.Text.RegularExpressions;
using Fumilume.Models;
using Fumilume.Services;
using Fumilume.ViewModels;

namespace Fumilume.Tests;

public sealed class GrepTests
{
    [Fact]
    public async Task MatchesAreReportedWithTheirFileLineAndColumn()
    {
        using var storage = new TemporaryStorage();
        Write(storage, "one.txt", "一行目\n目的の言葉がある\n三行目");
        Write(storage, "two.txt", "無関係");

        var result = await Search(storage, "目的の言葉");

        var match = Assert.Single(result.Matches);
        Assert.Equal(Path.Combine(storage.Path, "one.txt"), match.FilePath);
        Assert.Equal(2, match.LineNumber);
        Assert.Equal(1, match.Column);
        Assert.Equal("目的の言葉がある", match.LineText);
        Assert.Equal(2, result.SearchedFiles);
    }

    [Fact]
    public async Task CrOnlyFilesReportTheSameLineNumberAsTheEditor()
    {
        using var storage = new TemporaryStorage();
        Write(storage, "classic-mac.txt", "一行目\r目的の言葉\r三行目");

        var match = Assert.Single((await Search(storage, "目的の言葉")).Matches);

        Assert.Equal(2, match.LineNumber);
        Assert.Equal("目的の言葉", match.LineText);
    }

    [Fact]
    public async Task SubfoldersAreSearchedOnlyWhenAsked()
    {
        using var storage = new TemporaryStorage();
        Directory.CreateDirectory(Path.Combine(storage.Path, "nested"));
        Write(storage, "top.txt", "みつかる");
        Write(storage, Path.Combine("nested", "deep.txt"), "みつかる");

        Assert.Equal(2, (await Search(storage, "みつかる")).Matches.Count);
        Assert.Single((await Search(storage, "みつかる", recursive: false)).Matches);
    }

    [Fact]
    public async Task TheFileMaskLimitsWhichFilesAreRead()
    {
        using var storage = new TemporaryStorage();
        Write(storage, "note.txt", "対象");
        Write(storage, "note.md", "対象");
        Write(storage, "note.cs", "対象");

        var result = await Search(storage, "対象", mask: "*.txt, *.md");

        Assert.Equal(2, result.Matches.Count);
        Assert.DoesNotContain(result.Matches, match => match.FilePath.EndsWith(".cs", StringComparison.Ordinal));
    }

    [Fact]
    public async Task CaseSensitivityFollowsTheQuery()
    {
        using var storage = new TemporaryStorage();
        Write(storage, "case.txt", "Fumilume\nfumilume");

        Assert.Equal(2, (await Search(storage, "fumilume")).Matches.Count);
        Assert.Single((await Search(storage, "fumilume", matchCase: true)).Matches);
    }

    [Fact]
    public async Task RegularExpressionsFindTheirFirstPositionOnTheLine()
    {
        using var storage = new TemporaryStorage();
        Write(storage, "log.txt", "2026-08-27 起動\nメッセージ");

        var result = await Search(storage, @"\d{4}-\d{2}-\d{2}", useRegex: true);

        var match = Assert.Single(result.Matches);
        Assert.Equal(1, match.LineNumber);
        Assert.Equal(1, match.Column);
    }

    [Fact]
    public async Task RegularExpressionColumnsAndAnchorsStayPerLineAcrossMixedNewLines()
    {
        using var storage = new TemporaryStorage();
        Write(storage, "mixed.txt", "id=1 key=alpha\r\nkey=beta\nprefix key=gamma\rlast");

        var keys = (await Search(storage, @"(?<=key=)\w+", useRegex: true)).Matches;
        Assert.Equal(new[] { 1, 2, 3 }, keys.Select(match => match.LineNumber));
        Assert.Equal(new[] { 10, 5, 12 }, keys.Select(match => match.Column));
        Assert.Equal(new[] { "id=1 key=alpha", "key=beta", "prefix key=gamma" }, keys.Select(match => match.LineText));

        var anchored = Assert.Single((await Search(storage, "^key", useRegex: true)).Matches);
        Assert.Equal(2, anchored.LineNumber);
        Assert.Equal(1, anchored.Column);
    }

    [Fact]
    public async Task BinaryFilesAreSkipped()
    {
        using var storage = new TemporaryStorage();
        File.WriteAllBytes(Path.Combine(storage.Path, "image.dat"), [0x50, 0x4B, 0x00, 0x01, 0x41]);
        Write(storage, "text.txt", "A");

        var result = await Search(storage, "A");

        Assert.Single(result.Matches);
        Assert.Equal(1, result.SearchedFiles);
        Assert.Equal(1, result.SkippedFiles);
    }

    [Fact]
    public async Task Utf16FilesAreStillSearched()
    {
        using var storage = new TemporaryStorage();
        File.WriteAllText(Path.Combine(storage.Path, "utf16.txt"), "検索できる", new UnicodeEncoding(false, true));

        var result = await Search(storage, "検索できる");

        Assert.Single(result.Matches);
    }

    [Theory]
    [InlineData(DocumentEncoding.Utf32BigEndian)]
    [InlineData(DocumentEncoding.ShiftJis)]
    [InlineData(DocumentEncoding.EucJp)]
    [InlineData(DocumentEncoding.Iso2022Jp)]
    public async Task AdditionalTextEncodingsAreStillSearched(DocumentEncoding encoding)
    {
        using var storage = new TemporaryStorage();
        File.WriteAllText(
            Path.Combine(storage.Path, "encoded.txt"),
            "検索できる",
            DocumentEncodingService.GetEncoding(encoding));

        var result = await Search(storage, "検索できる");

        Assert.Single(result.Matches);
    }

    [Fact]
    public async Task CancellingStopsTheSearch()
    {
        using var storage = new TemporaryStorage();
        Write(storage, "note.txt", "内容");
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();

        await Assert.ThrowsAsync<OperationCanceledException>(
            () => new GrepService(new DocumentFileService())
                .SearchAsync(Query(storage, "内容"), cancellation.Token));
    }

    [Fact]
    public async Task AMissingFolderYieldsNothingInsteadOfThrowing()
    {
        using var storage = new TemporaryStorage();

        var result = await new GrepService(new DocumentFileService()).SearchAsync(
            Query(storage, "何か") with { Folder = Path.Combine(storage.Path, "存在しない") },
            TestContext.Current.CancellationToken);

        Assert.Empty(result.Matches);
    }

    [Fact]
    public async Task AnEmptyPatternYieldsNothing()
    {
        using var storage = new TemporaryStorage();
        Write(storage, "note.txt", "内容");

        var result = await Search(storage, string.Empty);

        Assert.Equal((0, 0, 0, false), (result.Matches.Count, result.SearchedFiles, result.SkippedFiles, result.ReachedLimit));
    }

    [Fact]
    public async Task AnInvalidRegularExpressionIsRejected()
    {
        using var storage = new TemporaryStorage();
        Write(storage, "note.txt", "内容");

        await Assert.ThrowsAsync<RegexParseException>(() => Search(storage, "[", useRegex: true));
    }

    [Fact]
    public async Task HiddenFilesAreNotSearched()
    {
        using var storage = new TemporaryStorage();
        Write(storage, "visible.txt", "対象");
        Write(storage, "hidden.txt", "対象");
        File.SetAttributes(Path.Combine(storage.Path, "hidden.txt"), FileAttributes.Hidden);

        var match = Assert.Single((await Search(storage, "対象")).Matches);

        Assert.Equal(Path.Combine(storage.Path, "visible.txt"), match.FilePath);
    }

    [Fact]
    public async Task AFileMatchingTwoMasksIsReadOnce()
    {
        using var storage = new TemporaryStorage();
        Write(storage, "note.txt", "対象");

        var result = await Search(storage, "対象", mask: "*.txt;note.*");

        Assert.Equal((1, 1), (result.Matches.Count, result.SearchedFiles));
    }

    [Fact]
    public async Task AFileOverTheSizeLimitIsSkipped()
    {
        using var storage = new TemporaryStorage();
        await using (var stream = new FileStream(
            Path.Combine(storage.Path, "huge.txt"), FileMode.Create, FileAccess.Write))
        {
            stream.SetLength(GrepService.MaximumFileBytes + 1);
        }

        var result = await Search(storage, "A");

        Assert.Equal((0, 0, 1), (result.Matches.Count, result.SearchedFiles, result.SkippedFiles));
    }

    [Theory]
    [InlineData(typeof(IOException))]
    [InlineData(typeof(UnauthorizedAccessException))]
    [InlineData(typeof(InvalidDataException))]
    [InlineData(typeof(NotSupportedException))]
    public async Task AFileThatCannotBeReadIsCountedAndTheRestOfTheSearchContinues(Type failure)
    {
        using var storage = new TemporaryStorage();
        Write(storage, "a-broken.txt", "対象");
        Write(storage, "b-fine.txt", "対象");
        var files = new FailingDocumentFileService(failure, "a-broken.txt");

        var result = await new GrepService(files).SearchAsync(
            Query(storage, "対象"), TestContext.Current.CancellationToken);

        Assert.Equal(
            (Path.Combine(storage.Path, "b-fine.txt"), 1, 1),
            (Assert.Single(result.Matches).FilePath, result.SearchedFiles, result.SkippedFiles));
    }

    [Fact]
    public async Task AFailureOutsideTheReadableKindsEndsTheSearch()
    {
        using var storage = new TemporaryStorage();
        Write(storage, "note.txt", "対象");
        var files = new FailingDocumentFileService(typeof(InvalidOperationException), "note.txt");

        await Assert.ThrowsAsync<InvalidOperationException>(() => new GrepService(files).SearchAsync(
            Query(storage, "対象"), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task TheSearchStopsAtTheMatchLimit()
    {
        using var storage = new TemporaryStorage();
        Write(storage, "short-lines.txt", string.Concat(Enumerable.Repeat("needle\n", GrepService.MaximumMatches + 1)));

        var result = await Search(storage, "needle");

        Assert.Equal(
            (GrepService.MaximumMatches, true, new GrepMatch(Path.Combine(storage.Path, "short-lines.txt"), 1, 1, "needle")),
            (result.Matches.Count, result.ReachedLimit, result.Matches[0]));
        Assert.Equal(
            new GrepMatch(Path.Combine(storage.Path, "short-lines.txt"), GrepService.MaximumMatches, 1, "needle"),
            result.Matches[^1]);
    }

    [Fact]
    public async Task EveryMatchBeforeTheLimitKeepsItsColumnAndLine()
    {
        using var storage = new TemporaryStorage();
        Write(storage, "short-lines.txt", string.Concat(Enumerable.Repeat("needle\n", GrepService.MaximumMatches + 1)));

        var result = await Search(storage, "needle");

        Assert.All(result.Matches, match => Assert.Equal((1, "needle"), (match.Column, match.LineText)));
    }

    [Fact]
    public async Task ExactlyTheMatchLimitIsReportedAsReachingIt()
    {
        using var storage = new TemporaryStorage();
        Write(storage, "short-lines.txt", string.Concat(Enumerable.Repeat("needle\n", GrepService.MaximumMatches)));

        var result = await Search(storage, "needle");

        Assert.Equal((GrepService.MaximumMatches, true), (result.Matches.Count, result.ReachedLimit));
    }

    [Fact]
    public async Task ALineStartPatternMatchesEveryLineIncludingTheEmptyOneAfterTheLastNewLine()
    {
        using var storage = new TemporaryStorage();
        Write(storage, "mixed.txt", "needle\r\n xneedle\rneedle\n");
        var path = Path.Combine(storage.Path, "mixed.txt");

        var result = await Search(storage, "^", mask: "mixed.txt", useRegex: true);

        Assert.Equal(
            [
                new GrepMatch(path, 1, 1, "needle"),
                new GrepMatch(path, 2, 1, " xneedle"),
                new GrepMatch(path, 3, 1, "needle"),
                new GrepMatch(path, 4, 1, string.Empty),
            ],
            result.Matches);
    }

    [Fact]
    public void SearchingOpensAResultTabAndJumpingOpensTheFileAtThatLine() => SingleThreadedAsync.Run(async () =>
    {
        using var storage = new TemporaryStorage();
        var path = Path.Combine(storage.Path, "target.txt");
        File.WriteAllText(path, "一行目\n二行目\n探している行\n四行目");

        var viewModel = new MainWindowViewModel(
            new DocumentFileService(),
            new StubDialogService { GrepQuery = Query(storage, "探している行") },
            new AppSettings());
        await viewModel.GrepCommand.ExecuteAsync(null);

        var tab = Assert.IsType<GrepResultTabViewModel>(viewModel.SelectedTab);
        var item = Assert.Single(tab.Matches);
        Assert.Equal("探している行", item.Preview);
        Assert.Contains("target.txt", item.Location);

        await tab.OpenSelectedCommand.ExecuteAsync(null);

        var document = viewModel.SelectedDocument!;
        Assert.Equal(path, document.FilePath);
        Assert.Equal(3, document.CurrentLine);
        Assert.Equal("探している行", document.SelectedText);
    });

    [Fact]
    public async Task CancellingTheDialogLeavesTheWorkspaceUntouched()
    {
        using var storage = new TemporaryStorage();
        var viewModel = new MainWindowViewModel(
            new DocumentFileService(),
            new StubDialogService(),
            new AppSettings());

        await viewModel.GrepCommand.ExecuteAsync(null);

        Assert.Single(viewModel.Tabs);
        Assert.False(viewModel.IsGrepSelected);
    }

    [Fact]
    public async Task TheSearchConditionsAreRememberedForTheNextSearch()
    {
        using var storage = new TemporaryStorage();
        Write(storage, "note.txt", "覚える");
        var dialogs = new StubDialogService { GrepQuery = Query(storage, "覚える", mask: "*.txt") };
        var settings = new AppSettings();
        var viewModel = new MainWindowViewModel(new DocumentFileService(), dialogs, settings);

        await viewModel.GrepCommand.ExecuteAsync(null);

        Assert.Equal("覚える", settings.GrepPattern);
        Assert.Equal(storage.Path, settings.GrepFolder);
        Assert.Equal("*.txt", settings.GrepFileMask);
        Assert.Equal("覚える", SettingsService.Load().GrepPattern);
    }

    [Fact]
    public void ClosingTheLastResultTabLeavesAnEmptyDocument() => SingleThreadedAsync.Run(async () =>
    {
        using var storage = new TemporaryStorage();
        Write(storage, "note.txt", "内容");
        var viewModel = new MainWindowViewModel(
            new DocumentFileService(),
            new StubDialogService { GrepQuery = Query(storage, "内容") },
            new AppSettings());
        await viewModel.GrepCommand.ExecuteAsync(null);
        var tab = Assert.IsType<GrepResultTabViewModel>(viewModel.SelectedTab);

        Assert.Contains(viewModel.Documents, document => document.Text.Length == 0);

        await viewModel.CloseTabCommand.ExecuteAsync(tab);

        Assert.DoesNotContain(viewModel.Tabs, item => item.IsGrepTab);
        Assert.NotEmpty(viewModel.Documents);
    });

    [Fact]
    public async Task LinksBackToParentsAreVisitedOnceAndOutsideLinksAreSearchedLast()
    {
        using var storage = new TemporaryStorage();
        var root = Directory.CreateDirectory(Path.Combine(storage.Path, "root")).FullName;
        var nested = Directory.CreateDirectory(Path.Combine(root, "nested")).FullName;
        var outside = Directory.CreateDirectory(Path.Combine(storage.Path, "outside")).FullName;
        File.WriteAllText(Path.Combine(nested, "in.txt"), "needle");
        File.WriteAllText(Path.Combine(outside, "out.txt"), "needle");
        var links = new[]
        {
            (Path.Combine(root, "a-outside"), outside),
            (Path.Combine(nested, "back"), root),
            (Path.Combine(outside, "again"), outside),
        };
        try
        {
            foreach (var (link, target) in links)
            {
                TestLinks.CreateDirectoryLink(link, target);
            }

            var result = await new GrepService(new DocumentFileService()).SearchAsync(
                new GrepQuery("needle", root, "*.txt", true, false, false), TestContext.Current.CancellationToken);

            Assert.Equal(
                [Path.Combine(nested, "in.txt"), Path.Combine(root, "a-outside", "out.txt")],
                result.Matches.Select(match => match.FilePath));
        }
        finally
        {
            foreach (var (link, _) in links)
            {
                Directory.Delete(link);
            }
        }
    }

    [Fact]
    public async Task RootedMasksAreReportedInsteadOfSearchingOutsideTheFolder()
    {
        using var storage = new TemporaryStorage();
        var root = Directory.CreateDirectory(Path.Combine(storage.Path, "root")).FullName;
        var outside = Directory.CreateDirectory(Path.Combine(storage.Path, "outside")).FullName;
        File.WriteAllText(Path.Combine(root, "in.txt"), "needle");
        File.WriteAllText(Path.Combine(outside, "out.txt"), "needle");
        var rooted = Path.Combine(outside, "*.txt").Replace(" ", "?");
        var masks = OperatingSystem.IsWindows()
            ? new[] { rooted, @"\*.txt", "/dir/*.txt", "C:*.cs" }
            : [rooted, "/dir/*.txt"];
        var service = new GrepService(new DocumentFileService());

        var mixed = await service.SearchAsync(
            new GrepQuery("needle", root, string.Join(';', masks.Append("*.txt")), false, false, false),
            TestContext.Current.CancellationToken);
        var onlyRooted = await service.SearchAsync(
            new GrepQuery("needle", root, rooted, true, false, false), TestContext.Current.CancellationToken);

        Assert.Equal([Path.Combine(root, "in.txt")], mixed.Matches.Select(match => match.FilePath));
        Assert.All(masks, mask => Assert.Contains(mask, mixed.Notice));
        Assert.Empty(onlyRooted.Matches);
        Assert.Contains(rooted, onlyRooted.Notice);
    }

    [Fact]
    public async Task OneFolderReachedThroughDifferentSpellingsIsSearchedOnceButHardLinksAreBothListed()
    {
        using var storage = new TemporaryStorage();
        var real = Directory.CreateDirectory(Path.Combine(storage.Path, "real")).FullName;
        File.WriteAllText(Path.Combine(real, "a.txt"), "needle");
        if (OperatingSystem.IsWindows())
        {
            RunCommand("mklink", "/H", Path.Combine(real, "b.txt"), Path.Combine(real, "a.txt"));
        }
        else
        {
            File.WriteAllText(Path.Combine(real, "b.txt"), "needle");
        }

        var link = Path.Combine(storage.Path, "link");
        TestLinks.CreateDirectoryLink(link, real);
        try
        {
            var result = await new GrepService(new DocumentFileService()).SearchAsync(
                new GrepQuery("needle", link, "*.txt;../real/*.txt", true, false, false),
                TestContext.Current.CancellationToken);

            Assert.Equal(
                [Path.Combine(link, "a.txt"), Path.Combine(link, "b.txt")],
                result.Matches.Select(match => match.FilePath).Order());
        }
        finally
        {
            Directory.Delete(link);
        }
    }

    [Fact]
    public async Task FoldersAndFilesThatDifferOnlyInCaseAreAllSearched()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "大文字小文字を区別するフォルダーの指定は Windows の機能。");
        using var storage = new TemporaryStorage();
        var root = Directory.CreateDirectory(Path.Combine(storage.Path, "cased")).FullName;
        Assert.SkipUnless(
            RunCommand("fsutil", "file", "setCaseSensitiveInfo", root, "enable") == 0,
            "この環境では大文字小文字を区別するフォルダーを作れない。");
        foreach (var name in new[] { "Lib", "lib" })
        {
            Directory.CreateDirectory(Path.Combine(root, name));
            File.WriteAllText(Path.Combine(root, name, "A.txt"), "needle");
        }

        File.WriteAllText(Path.Combine(root, "lib", "a.txt"), "needle");

        var result = await new GrepService(new DocumentFileService()).SearchAsync(
            new GrepQuery("needle", root, "*.txt", true, false, false), TestContext.Current.CancellationToken);

        Assert.Equal(3, result.Matches.Count);
    }

    private static int RunCommand(params string[] command)
    {
        var start = new System.Diagnostics.ProcessStartInfo("cmd.exe")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var argument in command.Prepend("/c"))
        {
            start.ArgumentList.Add(argument);
        }

        using var process = System.Diagnostics.Process.Start(start)!;
        process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return process.ExitCode;
    }

    private static void Write(TemporaryStorage storage, string relativePath, string text)
        => File.WriteAllText(Path.Combine(storage.Path, relativePath), text);

    private static GrepQuery Query(
        TemporaryStorage storage,
        string pattern,
        string mask = "*.*",
        bool recursive = true,
        bool matchCase = false,
        bool useRegex = false)
        => new(pattern, storage.Path, mask, recursive, matchCase, useRegex);

    private static Task<GrepResult> Search(
        TemporaryStorage storage,
        string pattern,
        string mask = "*.*",
        bool recursive = true,
        bool matchCase = false,
        bool useRegex = false)
        => new GrepService(new DocumentFileService()).SearchAsync(
            Query(storage, pattern, mask, recursive, matchCase, useRegex),
            TestContext.Current.CancellationToken);

    private sealed class FailingDocumentFileService(Type failure, string fileName) : IDocumentFileService
    {
        public Task<TextDocumentContent> ReadAsync(string path, CancellationToken cancellationToken = default)
        {
            if (Path.GetFileName(path) == fileName)
            {
                throw (Exception)Activator.CreateInstance(failure)!;
            }

            return Task.FromResult(new TextDocumentContent(File.ReadAllText(path), DocumentEncoding.Utf8, "\n"));
        }

        public Task WriteAsync(
            string path,
            TextDocumentContent content,
            bool createBackup = false,
            CancellationToken cancellationToken = default)
            => Task.CompletedTask;
    }

    private sealed class StubDialogService : IEditorDialogService
    {
        public GrepQuery? GrepQuery { get; init; }

        public Task<GrepQuery?> PickGrepQueryAsync(GrepQuery initial) => Task.FromResult(GrepQuery);

        public Task<IReadOnlyList<string>> PickOpenPathsAsync() => Task.FromResult<IReadOnlyList<string>>([]);

        public Task<string?> PickSavePathAsync(string suggestedFileName) => Task.FromResult<string?>(null);

        public Task<UnsavedDocumentDecision> ConfirmUnsavedAsync(string documentName)
            => Task.FromResult(UnsavedDocumentDecision.Discard);

        public Task ShowErrorAsync(string title, string message) => Task.CompletedTask;

        public Task<int?> PickLineNumberAsync(int currentLine, int maximumLine) => Task.FromResult<int?>(null);

        public Task<string?> PromptTextAsync(string title, string message, string initialText)
            => Task.FromResult<string?>(null);

        public Task<bool> ConfirmAsync(string title, string message) => Task.FromResult(true);

        public Task CheckForUpdatesAsync(bool manually) => Task.CompletedTask;
    }
}
