using System.Diagnostics;
using System.Runtime.InteropServices;
using Fumilume.Services;
using Xunit;

namespace Fumilume.Tests;

[CollectionDefinition(nameof(CurrentDirectoryCollection), DisableParallelization = true)]
public sealed class CurrentDirectoryCollection;

[Collection(nameof(CurrentDirectoryCollection))]
public sealed class PathResolutionTests
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern uint GetShortPathName(string path, char[] buffer, uint size);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetCurrentDirectory(string path);

    private static string ShortPath(string path)
    {
        var buffer = new char[1024];
        return new string(buffer, 0, (int)GetShortPathName(path, buffer, 1024));
    }

    private static void Command(params string[] arguments)
    {
        using var process = Process.Start(new ProcessStartInfo("cmd.exe", arguments) { CreateNoWindow = true })!;
        process.WaitForExit();
    }

    [Fact]
    public void EveryArgumentOpensWhatTheSystemWouldOpenOrIsRefused()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows のパス解決を確かめる。");
        using var storage = new TemporaryStorage();
        var work = Directory.CreateDirectory(Path.Combine(storage.Path, "long current folder")).FullName;
        File.WriteAllText(Path.Combine(storage.Path, "a.txt"), "root");
        File.WriteAllText(Path.Combine(work, "a.txt"), "work");
        File.WriteAllText(Path.Combine(work, "a long file name.txt"), "long");
        File.WriteAllText(@"\\?\" + Path.Combine(work, "a.txt."), "dot");
        File.WriteAllText(@"\\?\" + Path.Combine(work, "a.txt "), "space");
        Directory.CreateDirectory(Path.Combine(work, "foo"));
        Directory.CreateDirectory(@"\\?\" + Path.Combine(work, "foo "));
        File.WriteAllText(Path.Combine(work, "foo", "a.txt"), "foo");
        File.WriteAllText(@"\\?\" + Path.Combine(work, "foo ", "a.txt"), "foo space");
        var previous = Environment.CurrentDirectory;
        var drive = Enumerable.Range('H', 15).Select(letter => (char)letter + ":")
            .First(letter => !Directory.Exists(letter + "\\"));
        var failures = new List<string>();
        var summary = new List<string>();
        Command("/c", "subst", drive, storage.Path);
        try
        {
            var directories = new (string Name, string Path)[]
            {
                ("long", work),
                ("8.3", ShortPath(work)),
                ("subst", drive + @"\long current folder"),
                ("unc", @"\\localhost\" + work[0] + "$" + work[2..]),
                ("trailing-space", @"\\?\" + Path.Combine(work, "foo ")),
            };
            foreach (var (name, directory) in directories)
            {
                if (!SetCurrentDirectory(directory))
                {
                    summary.Add($"{name}: cwd unavailable");
                    continue;
                }

                var absolute = name == "trailing-space" ? Path.Combine(work, "a.txt") : Path.Combine(directory, "a.txt");
                var arguments = new[]
                {
                    "a.txt", @".\a.txt", @"..\a.txt", work[..2] + "a.txt", @"\a.txt", absolute,
                    absolute.Replace('\\', '/'), "./a.txt", "ALONGF~1.TXT", ShortPath(Path.Combine(work, "a long file name.txt")),
                    "a.txt.", "a.txt ", @"foo \a.txt", @"foo\a.txt", @"foo.\a.txt", absolute + ".", absolute + " ",
                    @"\\?\" + Path.Combine(work, "a.txt."), @"\\?\" + Path.Combine(work, "a.txt"),
                    @"\\.\" + Path.Combine(work, "a.txt"), @"\\.\" + Path.Combine(work, "a.txt."), "CON", "NUL",
                };
                var opened = 0;
                var refused = 0;
                var missing = 0;
                foreach (var argument in arguments)
                {
                    var resolved = FileNameRules.Resolve(argument);
                    if (resolved.UnusableName is not null)
                    {
                        refused++;
                        if (FileNameRules.Resolve(resolved.FullPath).UnusableName is null)
                        {
                            failures.Add($"{name} [{argument}] 拒否した結果 [{resolved.FullPath}] が受け手で使える");
                        }

                        continue;
                    }

                    var expected = FileIdentity.TryRead(argument);
                    var actual = FileIdentity.TryRead(resolved.FullPath);
                    var reopened = FileIdentity.TryRead(Path.GetFullPath(resolved.FullPath));
                    if (expected != actual || expected != reopened)
                    {
                        failures.Add($"{name} [{argument}] -> [{resolved.FullPath}] 実体が違う");
                    }

                    if (expected is null)
                    {
                        missing++;
                    }
                    else
                    {
                        opened++;
                    }
                }

                summary.Add($"{name}: {arguments.Length} 形 / 開く {opened} / 拒否 {refused} / 両方とも無い {missing}");
            }
        }
        finally
        {
            Environment.CurrentDirectory = previous;
            Command("/c", "subst", drive, "/d");
            File.Delete(@"\\?\" + Path.Combine(work, "a.txt."));
            File.Delete(@"\\?\" + Path.Combine(work, "a.txt "));
            Directory.Delete(@"\\?\" + Path.Combine(work, "foo "), recursive: true);
        }

        TestContext.Current.SendDiagnosticMessage(string.Join(" | ", summary));
        File.WriteAllLines(
            Path.Combine(AppContext.BaseDirectory, "path-resolution-matrix.txt"), summary.Concat(failures));
        Assert.Empty(failures);
    }

    [Fact]
    public async Task ADestinationReachedThroughADriveLetterInsideTheSourceIsRefused()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "subst は Windows の機能。");
        using var storage = new TemporaryStorage();
        var folder = Directory.CreateDirectory(Path.Combine(storage.Path, "source")).FullName;
        Directory.CreateDirectory(Path.Combine(folder, "inner"));
        await File.WriteAllTextAsync(Path.Combine(folder, "file.txt"), "body", TestContext.Current.CancellationToken);
        var drive = Enumerable.Range('H', 15).Select(letter => (char)letter + ":")
            .Reverse().First(letter => !Directory.Exists(letter + "\\"));
        Command("/c", "subst", drive, folder);
        try
        {
            foreach (var move in new[] { false, true })
            {
                var result = ManagedFileTransfer.Transfer(
                    [folder], drive + @"\inner", move, renameOnCollision: false);

                Assert.False(result.IsSuccess);
                Assert.Contains("自分自身", result.ErrorMessage);
                Assert.Empty(Directory.EnumerateFileSystemEntries(Path.Combine(folder, "inner")));
            }
        }
        finally
        {
            Command("/c", "subst", drive, "/d");
        }
    }

    [Fact]
    public void FoldersThatDifferOnlyInCaseAreDifferentItems()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "大文字小文字を区別するフォルダーは fsutil で作る。");
        using var storage = new TemporaryStorage();
        var root = Directory.CreateDirectory(Path.Combine(storage.Path, "cased")).FullName;
        Command("/c", "fsutil", "file", "setCaseSensitiveInfo", root, "enable");
        var upper = Directory.CreateDirectory(Path.Combine(root, "Lib")).FullName;
        var lower = Directory.CreateDirectory(Path.Combine(root, "lib")).FullName;
        Assert.SkipUnless(FileIdentity.TryRead(upper) != FileIdentity.TryRead(lower), "区別を有効にできない。");

        Assert.False(FileIdentity.IsSameItem(upper, lower));
        Assert.False(FileIdentity.IsSameOrInside(lower, upper));
        Assert.True(FileIdentity.IsSameOrInside(Path.Combine(upper, "missing"), upper));
        Assert.True(ManagedFileTransfer.Transfer([upper], lower, move: true, renameOnCollision: false).IsSuccess);
        Assert.True(Directory.Exists(Path.Combine(lower, "Lib")));
    }
}
