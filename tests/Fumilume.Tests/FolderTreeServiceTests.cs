using Fumilume.Services;

namespace Fumilume.Tests;

/// <summary>
/// FolderTreeService の一覧取得を、実ディスクの一時フォルダーで確認する（ディスクを読むことがこのサービスの仕事で、置き換える依存はない）。
/// Watch は 250 ms のまとめ待ちを伴う実監視で、FolderExplorerIntegrationTests の外部変更の反映が覆う。
/// </summary>
public sealed class FolderTreeServiceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"Fumilume-tree-{Guid.NewGuid():N}");
    private readonly FolderTreeService _service = new();

    public FolderTreeServiceTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, true);
        }
    }

    private string Folder(string name) => Directory.CreateDirectory(Path.Combine(_root, name)).FullName;

    private string File(string name, string contents = "x")
    {
        var path = Path.Combine(_root, name);
        System.IO.File.WriteAllText(path, contents);
        return path;
    }

    private Task<FolderTreeListing> ListAsync(bool hideSystem = false)
        => _service.ListAsync(_root, TestContext.Current.CancellationToken, hideSystem);

    // ---- ListAsync ----

    [Fact]
    public async Task AnEmptyFolderHasNoEntries()
    {
        var listing = await ListAsync();

        Assert.Empty(listing.Entries);
    }

    [Fact]
    public async Task AnEmptyFolderHasNoError()
    {
        var listing = await ListAsync();

        Assert.Null(listing.ErrorMessage);
    }

    [Fact]
    public async Task AFileAndAFolderCarryTheirPathNameAndKind()
    {
        var folder = Folder("docs");
        var file = File("note.txt");

        var listing = await ListAsync();

        Assert.Equal(
            [new FolderTreeEntry(folder, "docs", true, false), new FolderTreeEntry(file, "note.txt", false, false)],
            listing.Entries);
    }

    [Fact]
    public async Task FoldersComeBeforeFiles()
    {
        File("a.txt");
        Folder("z-folder");

        var listing = await ListAsync();

        Assert.Equal(["z-folder", "a.txt"], listing.Entries.Select(entry => entry.Name));
    }

    [Fact]
    public async Task NamesAreOrderedIgnoringCase()
    {
        File("b.txt");
        File("C.txt");
        File("a.txt");

        var listing = await ListAsync();

        Assert.Equal(["a.txt", "b.txt", "C.txt"], listing.Entries.Select(entry => entry.Name));
    }

    [Fact]
    public async Task SystemEntriesAreListedByDefault()
    {
        var path = File("system.sys");
        System.IO.File.SetAttributes(path, FileAttributes.System);

        var listing = await ListAsync();

        Assert.Equal(["system.sys"], listing.Entries.Select(entry => entry.Name));
    }

    [Fact]
    public async Task SystemEntriesAreHiddenWhenAsked()
    {
        var path = File("system.sys");
        File("visible.txt");
        System.IO.File.SetAttributes(path, FileAttributes.System);

        var listing = await ListAsync(hideSystem: true);

        Assert.Equal(["visible.txt"], listing.Entries.Select(entry => entry.Name));
    }

    [Fact]
    public async Task AMissingFolderHasNoEntries()
    {
        var missing = Path.Combine(_root, "missing");

        var listing = await _service.ListAsync(missing, TestContext.Current.CancellationToken);

        Assert.Empty(listing.Entries);
    }

    [Fact]
    public async Task AMissingFolderErrorNamesTheFailure()
    {
        var missing = Path.Combine(_root, "missing");

        var listing = await _service.ListAsync(missing, TestContext.Current.CancellationToken);

        Assert.StartsWith("フォルダーを読み込めません: ", listing.ErrorMessage);
    }

    [Fact]
    public async Task ACancelledListingIsReportedAsCancelled()
    {
        File("a.txt");
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _service.ListAsync(_root, cancelled.Token));
    }

    // ---- ListRootsAsync ----

    [Fact]
    public async Task TheRootsIncludeTheDriveOfTheTemporaryFolder()
    {
        var drive = Path.GetPathRoot(_root)!;

        var roots = await _service.ListRootsAsync(TestContext.Current.CancellationToken);

        var entry = Assert.Single(roots, root => root.FullPath == drive);
        Assert.Equal((true, false), (entry.IsDirectory, entry.IsReparsePoint));
    }

    [Fact]
    public async Task ADriveIsNamedByItsLetterAndLabel()
    {
        var drive = Path.GetPathRoot(_root)!;
        var letter = drive.TrimEnd(Path.DirectorySeparatorChar);

        var roots = await _service.ListRootsAsync(TestContext.Current.CancellationToken);

        var entry = Assert.Single(roots, root => root.FullPath == drive);
        Assert.True(entry.Name == letter || entry.Name.EndsWith($" ({letter})", StringComparison.Ordinal), entry.Name);
    }

    [Fact]
    public async Task ACancelledRootListingIsReportedAsCancelled()
    {
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _service.ListRootsAsync(cancelled.Token));
    }
}
