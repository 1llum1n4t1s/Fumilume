using Fumilume.Models;
using Fumilume.Services;
using Fumilume.ViewModels;

namespace Fumilume.Tests;

[Collection(HeadlessAppCollection.Name)]
public sealed class UnusableNameTests(HeadlessAppFixture fixture)
{
    private const string SkipReason = "末尾の点を持つ名前の取り違えは Windows のパス正規化で起きる。";

    [Theory]
    [InlineData(@"C:\work\foo.", "foo.")]
    [InlineData(@"C:\work\foo ", "foo ")]
    [InlineData(@"C:\work\foo \", "foo ")]
    [InlineData(@"C:\work\foo.\a.txt", "foo.")]
    [InlineData(@"C:\work\foo \a.txt", null)]
    [InlineData(@"C:\work\foo..\a.txt", null)]
    [InlineData(@"C:\work\...\a.txt", null)]
    [InlineData(@"CON", "CON")]
    [InlineData(@"\\server\share\nul", null)]
    [InlineData(@"\\wsl.localhost\Ubuntu\home\nul", null)]
    [InlineData(@"\\?\C:\work\foo.", null)]
    [InlineData(@"\\.\pipe\foo.", "foo.")]
    [InlineData(@"C:\work\...", "...")]
    [InlineData(@"C:\work\..\.\a.txt", null)]
    [InlineData(@"C:\work\PROGRA~1\a.txt", null)]
    [InlineData(@"C:/work/sub/a.txt", null)]
    [InlineData(@"..\work\a.txt", null)]
    [InlineData(@".\a.txt", null)]
    [InlineData(@"work/.gitignore", null)]
    [InlineData(@"\\server\share\a.txt", null)]
    [InlineData(@"\\server\share\", null)]
    [InlineData(@"\\?\C:\work\a.txt", null)]
    [InlineData(@"\\?\UNC\server\share\a.txt", null)]
    [InlineData(@"C:\", null)]
    [InlineData(@"C:a.txt", null)]
    [InlineData(@"C:\work\folder\", null)]
    public void WindowsRulesFindTheUnusableElement(string path, string? expected)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), SkipReason);

        Assert.Equal(expected, FileNameRules.FindUnusableName(path, windowsRules: true));
    }

    [Fact]
    public void ShortNamesOfExistingFoldersAreUsable()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "8.3 短縮名は Windows の機能。");
        using var storage = new TemporaryStorage();
        var folder = Directory.CreateDirectory(Path.Combine(storage.Path, "long folder name")).FullName;
        var file = Path.Combine(folder, "a long file name.txt");
        File.WriteAllText(file, "x");
        var buffer = new char[1024];
        var length = GetShortPathName(file, buffer, (uint)buffer.Length);
        var shortPath = new string(buffer, 0, (int)length);
        Assert.SkipUnless(shortPath.Contains('~'), "このボリュームは 8.3 短縮名を作らない。");

        Assert.Null(FileNameRules.FindUnusableName(shortPath));
        Assert.Equal("foo.", FileNameRules.FindUnusableName(
            Path.Combine(Path.GetDirectoryName(shortPath)!, "foo.")));
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", EntryPoint = "GetShortPathNameW",
        CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern uint GetShortPathName(string path, char[] buffer, uint capacity);

    [Fact]
    public void DotSegmentsAndRootsAreResolvedTheWayTheSystemResolvesThem()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), SkipReason);
        string[] roots = [@"C:\", @"\\server\share\", "C:", @"\", ""];
        string[] segments = ["a", ".", "..", "", "b c"];
        var mismatches = new List<string>();
        foreach (var root in roots)
        foreach (var first in segments)
        foreach (var second in segments)
        foreach (var third in segments)
        foreach (var separator in new[] { "\\", "/" })
        {
            var path = root + string.Join(separator, first, second, third);
            if (path.Length == 0
                || root.Length == 0 && path[0] is '\\' or '/'
                || root == @"\" && first.Length == 0)
            {
                continue;
            }

            if (FileNameRules.FindUnusableName(path, windowsRules: true) is { } name)
            {
                mismatches.Add($"{path} => {name} ({Path.GetFullPath(path)})");
            }
        }

        Assert.Empty(mismatches);
    }

    [Fact]
    public void OperationsStayOnTheChosenSideOfFoldersThatDifferByATrailingSpace() => fixture.Run(() =>
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), SkipReason);
        using var storage = new TemporaryStorage();
        var plain = Directory.CreateDirectory(Path.Combine(storage.Path, "foo")).FullName;
        var spaced = plain + " ";
        Directory.CreateDirectory(@"\\?\" + spaced);
        var chosen = Path.Combine(spaced, "a.txt");
        var other = Path.Combine(plain, "a.txt");
        File.WriteAllText(other, "plain");
        File.WriteAllText(@"\\?\" + chosen, "spaced");
        var shell = new FakeShellFileService(Path.Combine(storage.Path, "trash"));
        var dialogs = new RecordingDialogs();
        var files = new DocumentFileService();
        var vm = new MainWindowViewModel(files, dialogs, new AppSettings(), shellFiles: shell);
        try
        {
            SingleThreadedAsync.Run(async () =>
            {
                await vm.OpenFolderFileAsync(chosen, permanent: true);
                var document = Assert.Single(vm.Documents, item => item.FilePath == chosen);
                Assert.Equal("spaced", document.Text);
                document.Text = "saved";
                await vm.SaveCommand.ExecuteAsync(null);
                await vm.RenamePathAsync(chosen);
                await vm.DeletePathAsync(chosen);
                await vm.CreateItemAsync(chosen, isFolder: false);
                await vm.OpenTerminalAtAsync(chosen);
                await vm.RevealPathAsync(chosen);
            });

            Assert.Equal([other], Directory.GetFiles(plain));
            Assert.Equal("plain", File.ReadAllText(other));
            Assert.Equal("saved", File.ReadAllText(@"\\?\" + chosen));
            Assert.Empty(shell.Calls);
            Assert.Equal(5, dialogs.Errors.Count);
        }
        finally
        {
            foreach (var file in Directory.GetFiles(@"\\?\" + spaced))
            {
                File.Delete(file);
            }

            Directory.Delete(@"\\?\" + spaced);
        }
    });

    [Fact]
    public void AForwardedUnusableNameIsReportedInsteadOfVanishing() => fixture.Run(() =>
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), SkipReason);
        var dialogs = new RecordingDialogs();
        var vm = new MainWindowViewModel(new DocumentFileService(), dialogs, new AppSettings());

        SingleThreadedAsync.Run(() => vm.OpenForwardedPathsAsync([@"C:\fumilume-missing\foo."]));

        Assert.Contains("この名前は扱えません", Assert.Single(dialogs.Errors));
    });

    [Theory]
    [InlineData("aux.txt")]
    [InlineData("CON")]
    [InlineData("NUL.log")]
    [InlineData("COM1")]
    public void DeviceLikeNamesAreRefusedOnlyWhenTheSystemRewritesThem(string name)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), SkipReason);
        var path = @"C:\fumilume-name-probe\" + name;
        var rewritten = !string.Equals(Path.GetFullPath(path), path, StringComparison.Ordinal);

        Assert.Equal(rewritten ? name : null, FileNameRules.FindUnusableName(path, windowsRules: true));
    }

    [Fact]
    public void OtherSystemsAcceptEveryExistingName()
        => Assert.Null(FileNameRules.FindUnusableName("/work/foo./CON", windowsRules: false));

    [Fact]
    public void ForwardedArgumentsKeepTheUnusableName()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), SkipReason);

        Assert.Equal([@"C:\work\foo."], Program.NormalizeForwardedArguments([@"C:\work\foo."]));
    }

    [Fact]
    public void NoOperationOnAnUnusableNameReachesItsNeighbor() => fixture.Run(() =>
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), SkipReason);
        using var storage = new TemporaryStorage();
        var work = Directory.CreateDirectory(Path.Combine(storage.Path, "work")).FullName;
        var neighbor = Path.Combine(work, "foo");
        File.WriteAllText(neighbor, "neighbor");
        var odd = neighbor + ".";
        File.WriteAllText(@"\\?\" + odd, "odd");
        var shell = new FakeShellFileService(Path.Combine(storage.Path, "trash"));
        var dialogs = new RecordingDialogs();
        var vm = new MainWindowViewModel(new DocumentFileService(), dialogs, new AppSettings(), shellFiles: shell);
        try
        {
            SingleThreadedAsync.Run(async () =>
            {
                await vm.OpenFolderFileAsync(odd, permanent: true);
                await vm.RenamePathAsync(odd);
                await vm.DeletePathAsync(odd);
                await vm.SetClipboardAsync(odd, isCut: true);
                await vm.CopyPathTextAsync(odd);
                await vm.RevealPathAsync(odd);
                await vm.OpenFolderInShellAsync(odd);
                await vm.OpenTerminalAtAsync(odd);
                await vm.CreateItemAsync(odd, isFolder: false);
                await vm.PasteIntoFolderAsync(odd);
                await shell.SetFileClipboardAsync([odd], isCut: true);
                await vm.PasteIntoFolderAsync(Directory.CreateDirectory(Path.Combine(work, "to")).FullName);
            });

            Assert.Equal(12 - 1, dialogs.Errors.Count);
            Assert.All(dialogs.Errors, error => Assert.Contains("この名前は扱えません", error));
            Assert.Equal([FakeShellFileService.SetClipboardOperation], shell.Calls.Select(call => call.Operation));
            Assert.DoesNotContain(vm.Documents, document => document.FilePath is not null);
            Assert.Equal("neighbor", File.ReadAllText(neighbor));
            var node = new FolderTreeNode(new FolderTreeEntry(odd, "foo.", false, false), null, _ => { });
            SingleThreadedAsync.Run(async () =>
            {
                await vm.OpenFolderFileAsync(neighbor, permanent: true);
                await vm.OpenFolderNodePinnedAsync(node);
            });
            Assert.False(Assert.Single(vm.Documents, document => document.FilePath == neighbor).IsPinned);
        }
        finally
        {
            File.Delete(@"\\?\" + odd);
        }
    });

    [Fact]
    public async Task ListingAndOpeningAnUnusableFolderDoNotShowItsNeighbor()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), SkipReason);
        using var storage = new TemporaryStorage();
        var neighbor = Directory.CreateDirectory(Path.Combine(storage.Path, "foo")).FullName;
        File.WriteAllText(Path.Combine(neighbor, "a.txt"), "a");
        var odd = neighbor + ".";
        Directory.CreateDirectory(@"\\?\" + odd);
        var service = new FolderTreeService();
        try
        {
            var listing = await service.ListAsync(odd, TestContext.Current.CancellationToken);

            Assert.Empty(listing.Entries);
            Assert.Contains("この名前は扱えません", listing.ErrorMessage);
            await Assert.ThrowsAsync<IOException>(
                () => service.ValidateFolderAsync(odd, TestContext.Current.CancellationToken));
        }
        finally
        {
            Directory.Delete(@"\\?\" + odd);
        }
    }

    [Fact]
    public async Task SearchingSkipsUnusableNamesInsteadOfReadingTheirNeighbors()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), SkipReason);
        using var storage = new TemporaryStorage();
        var work = Directory.CreateDirectory(Path.Combine(storage.Path, "work")).FullName;
        var neighbor = Path.Combine(work, "foo");
        File.WriteAllText(neighbor, "needle");
        var odd = neighbor + ".";
        File.WriteAllText(@"\\?\" + odd, "other");
        try
        {
            var result = await new GrepService(new DocumentFileService()).SearchAsync(
                new GrepQuery("needle", work, "*", true, false, false), TestContext.Current.CancellationToken);

            Assert.Equal([neighbor], result.Matches.Select(match => match.FilePath));
            Assert.Equal(1, result.SkippedFiles);
        }
        finally
        {
            File.Delete(@"\\?\" + odd);
        }
    }

    private sealed class RecordingDialogs : IEditorDialogService
    {
        public List<string> Errors { get; } = [];

        public Task<IReadOnlyList<string>> PickOpenPathsAsync() => Task.FromResult<IReadOnlyList<string>>([]);

        public Task<string?> PickSavePathAsync(string suggestedFileName) => Task.FromResult<string?>(null);

        public Task<UnsavedDocumentDecision> ConfirmUnsavedAsync(string documentName)
            => Task.FromResult(UnsavedDocumentDecision.Discard);

        public Task ShowErrorAsync(string title, string message)
        {
            Errors.Add(message);
            return Task.CompletedTask;
        }

        public Task<int?> PickLineNumberAsync(int currentLine, int maximumLine) => Task.FromResult<int?>(null);

        public Task<string?> PromptTextAsync(string title, string message, string initialText)
            => Task.FromResult<string?>("new.txt");

        public Task<bool> ConfirmAsync(string title, string message) => Task.FromResult(true);

        public Task<GrepQuery?> PickGrepQueryAsync(GrepQuery initial) => Task.FromResult<GrepQuery?>(null);

        public Task CheckForUpdatesAsync(bool manually) => Task.CompletedTask;

        public Task CopyTextAsync(string text) => Task.CompletedTask;
    }
}
