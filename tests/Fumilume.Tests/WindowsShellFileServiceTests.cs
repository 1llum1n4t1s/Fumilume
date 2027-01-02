using Fumilume.Services;
using System.Runtime.Versioning;

namespace Fumilume.Tests;

[SupportedOSPlatform("windows")]
public sealed class WindowsShellFileServiceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "Fumilume.Tests", "Shell-" + Guid.NewGuid().ToString("N"));
    private readonly WindowsShellFileService _service = new(ownerWindow: null, suppressShellUi: true);

    public WindowsShellFileServiceTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string MakeFile(string relativePath, string content = "x")
    {
        var path = Path.Combine(_root, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    [Fact]
    public async Task Rename_ChangesNameAndReportsTransfer()
    {
        var source = MakeFile("a.txt", "body");

        var result = await _service.RenameAsync(source, "b.txt");

        var target = Path.Combine(_root, "b.txt");
        Assert.True(result.IsSuccess, result.ErrorMessage);
        Assert.Equal(new ShellTransfer(source, target, MovedWhole: true), Assert.Single(result.Completed));
        Assert.False(File.Exists(source));
        Assert.Equal("body", File.ReadAllText(target));
    }

    [Fact]
    public async Task Rename_CaseOnlyChange_IsAccepted()
    {
        var source = MakeFile("memo.txt");

        var result = await _service.RenameAsync(source, "MEMO.txt");

        Assert.True(result.IsSuccess, result.ErrorMessage);
        Assert.Equal(Path.Combine(_root, "MEMO.txt"), Assert.Single(result.Completed).Destination);
        Assert.Contains("MEMO.txt", Directory.EnumerateFiles(_root).Select(Path.GetFileName));
    }

    [Fact]
    public async Task Rename_FolderToExistingName_FailsWithoutChanges()
    {
        var source = MakeFile(@"dir\inner.txt");
        MakeFile("taken\\other.txt");

        var result = await _service.RenameAsync(Path.GetDirectoryName(source)!, "taken");

        Assert.Equal(FileNameRules.ExistsMessage("taken"), result.ErrorMessage);
        Assert.Empty(result.Completed);
        Assert.True(File.Exists(source));
    }

    [Fact]
    public async Task Rename_MissingSource_Fails()
    {
        var missing = Path.Combine(_root, "ghost.txt");

        var result = await _service.RenameAsync(missing, "b.txt");

        Assert.Equal($"「{missing}」が見つかりません。", result.ErrorMessage);
        Assert.Empty(result.Completed);
    }

    [Fact]
    public async Task Rename_ToTheSameName_SucceedsWithoutTouchingTheFile()
    {
        var source = MakeFile("a.txt", "body");

        var result = await _service.RenameAsync(source, "a.txt");

        Assert.True(result.IsSuccess, result.ErrorMessage);
        Assert.Equal(new ShellTransfer(source, source), Assert.Single(result.Completed));
        Assert.Equal("body", File.ReadAllText(source));
    }

    [Fact]
    public async Task Rename_FolderGivenWithATrailingSeparator_RenamesTheFolder()
    {
        var inner = MakeFile(@"dir\inner.txt");
        var folder = Path.GetDirectoryName(inner)!;

        var result = await _service.RenameAsync(folder + Path.DirectorySeparatorChar, "renamed");

        var renamed = Path.Combine(_root, "renamed");
        Assert.True(result.IsSuccess, result.ErrorMessage);
        Assert.Equal(new ShellTransfer(folder, renamed, MovedWhole: true), Assert.Single(result.Completed));
        Assert.True(File.Exists(Path.Combine(renamed, "inner.txt")));
    }

    [Fact]
    public async Task Transfer_MarksOnlyAFolderThatMovedWhole()
    {
        var whole = Path.GetDirectoryName(MakeFile(@"from\whole\a.txt"))!;
        var merged = Path.GetDirectoryName(MakeFile(@"from\merged\b.txt"))!;
        var destination = Path.Combine(_root, "to");
        MakeFile(@"to\merged\c.txt");

        var result = await _service.TransferAsync([whole, merged], destination, move: true, renameOnCollision: false);

        Assert.True(result.IsSuccess, result.ErrorMessage);
        Assert.True(Assert.Single(result.Completed, item => item.Source == whole).MovedWhole);
        Assert.False(Assert.Single(result.Completed, item => item.Source == merged).MovedWhole);
    }

    [Fact]
    public async Task Transfer_CopyKeepsSourceAndReportsDestination()
    {
        var source = MakeFile("a.txt");
        var folder = Directory.CreateDirectory(Path.Combine(_root, "out")).FullName;

        var result = await _service.TransferAsync([source], folder, move: false, renameOnCollision: true);

        var destination = Path.Combine(folder, "a.txt");
        Assert.True(result.IsSuccess, result.ErrorMessage);
        Assert.Equal(new ShellTransfer(source, destination), Assert.Single(result.Completed));
        Assert.True(File.Exists(source));
        Assert.True(File.Exists(destination));
    }

    [Fact]
    public async Task Transfer_MoveRemovesSource()
    {
        var source = MakeFile(@"src\a.txt");
        var folder = Directory.CreateDirectory(Path.Combine(_root, "out")).FullName;

        var result = await _service.TransferAsync([source], folder, move: true, renameOnCollision: true);

        var destination = Path.Combine(folder, "a.txt");
        Assert.True(result.IsSuccess, result.ErrorMessage);
        Assert.Equal(destination, Assert.Single(result.Completed).Destination);
        Assert.False(File.Exists(source));
        Assert.True(File.Exists(destination));
    }

    [Fact]
    public async Task Transfer_CopyIntoSameFolderRenamesAutomatically()
    {
        var source = MakeFile("a.txt", "body");

        var result = await _service.TransferAsync([source], _root, move: false, renameOnCollision: true);

        Assert.True(result.IsSuccess, result.ErrorMessage);
        var transfer = Assert.Single(result.Completed);
        Assert.Equal(source, transfer.Source);
        Assert.NotEqual(source, transfer.Destination, StringComparer.OrdinalIgnoreCase);
        Assert.Equal(_root, Path.GetDirectoryName(transfer.Destination));
        Assert.Equal("body", File.ReadAllText(transfer.Destination));
        Assert.Equal("body", File.ReadAllText(source));
    }

    [Fact]
    public async Task Transfer_FolderIntoItsOwnSubfolder_Fails()
    {
        var inner = MakeFile(@"dir\sub\a.txt");
        var folder = Path.Combine(_root, "dir");

        var result = await _service.TransferAsync([folder], Path.GetDirectoryName(inner)!, move: true, renameOnCollision: true);

        Assert.Equal("フォルダを自分自身またはその中へ移動・コピーすることはできません。", result.ErrorMessage);
        Assert.Empty(result.Completed);
        Assert.True(File.Exists(inner));
    }

    [Fact]
    public async Task Transfer_NoSources_SucceedsWithNothingDone()
    {
        var result = await _service.TransferAsync([], _root, move: false, renameOnCollision: true);

        Assert.True(result.IsSuccess);
        Assert.Empty(result.Completed);
    }

    [Fact]
    public async Task Transfer_MissingDestination_Fails()
    {
        var source = MakeFile("a.txt");
        var missing = Path.Combine(_root, "nowhere");

        var result = await _service.TransferAsync([source], missing, move: true, renameOnCollision: true);

        Assert.Equal($"「{missing}」が見つかりません。", result.ErrorMessage);
        Assert.True(File.Exists(source));
    }

    [Fact]
    public async Task MoveToTrash_NoPaths_SucceedsWithNothingDone()
    {
        var result = await _service.MoveToTrashAsync([]);

        Assert.True(result.IsSuccess);
        Assert.Empty(result.Completed);
    }

    [Fact]
    public async Task MoveToTrash_InTheSuppressedTestMode_RefusesAndKeepsTheFile()
    {
        var source = MakeFile("a.txt");

        var result = await _service.MoveToTrashAsync([source]);

        Assert.Equal("テスト用の抑止モードでは削除しない。", result.ErrorMessage);
        Assert.True(File.Exists(source));
    }

    [Fact]
    public async Task CreateFile_NewName_CreatesAnEmptyFile()
    {
        var file = Path.Combine(_root, "new.txt");

        var result = await _service.CreateFileAsync(file);

        Assert.Equal(new ShellTransfer(file, file), Assert.Single(result.Completed));
        Assert.Equal(0, new FileInfo(file).Length);
    }

    [Fact]
    public async Task CreateFolder_NewName_CreatesTheFolder()
    {
        var folder = Path.Combine(_root, "newdir");

        var result = await _service.CreateFolderAsync(folder);

        Assert.Equal(new ShellTransfer(folder, folder), Assert.Single(result.Completed));
        Assert.True(Directory.Exists(folder));
    }

    [Fact]
    public async Task CreateFile_ExistingName_FailsAndKeepsTheContent()
    {
        var file = MakeFile("taken.txt", "body");

        var result = await _service.CreateFileAsync(file);

        Assert.Equal(FileNameRules.ExistsMessage("taken.txt"), result.ErrorMessage);
        Assert.Equal("body", File.ReadAllText(file));
    }

    [Fact]
    public async Task CreateFolder_NameOfAnExistingFile_Fails()
    {
        var file = MakeFile("taken.txt");

        var result = await _service.CreateFolderAsync(file);

        Assert.Equal(FileNameRules.ExistsMessage("taken.txt"), result.ErrorMessage);
        Assert.True(File.Exists(file));
    }

    [Fact]
    public async Task CreateFile_InAMissingFolder_Fails()
    {
        var parent = Path.Combine(_root, "nowhere");

        var result = await _service.CreateFileAsync(Path.Combine(parent, "new.txt"));

        Assert.Equal($"「{parent}」が見つかりません。", result.ErrorMessage);
        Assert.False(Directory.Exists(parent));
    }

    [Fact]
    public void Launcher_PathWithSemicolon_IsNotGivenToWindowsTerminal()
        => Assert.False(WindowsShellLauncher.IsSafeForWindowsTerminal(@"C:\work\a;calc"));

    [Fact]
    public void Launcher_LocalFolder_UsesCmdWithWorkingDirectoryOnly()
    {
        var folder = @"C:\work\a&calc ^ %PATH% ’x";

        var spec = WindowsShellLauncher.BuildFallbackTerminalSpec(@"C:\Windows\System32", folder);

        Assert.EndsWith("cmd.exe", spec.Executable);
        Assert.Empty(spec.Arguments);
        Assert.Equal(folder, spec.WorkingDirectory);
        Assert.Null(spec.Environment);
    }

    [Fact]
    public void Launcher_UncFolder_PassesThePathOnlyThroughAnEnvironmentVariable()
    {
        var folder = @"\\server\share\it's ‘x’ ’ ‚ ‛;calc";

        var spec = WindowsShellLauncher.BuildFallbackTerminalSpec(@"C:\Windows\System32", folder);

        var encoded = spec.Arguments[^1];
        var script = System.Text.Encoding.Unicode.GetString(Convert.FromBase64String(encoded));
        Assert.Equal(WindowsShellLauncher.PowerShellScript, script);
        Assert.DoesNotContain("share", script);
        Assert.Equal(folder, spec.Environment![WindowsShellLauncher.TerminalDirectoryVariable]);
    }

    [Fact]
    public void Launcher_ExplorerPathWithComma_IsQuoted()
    {
        var reveal = WindowsShellLauncher.BuildRevealSpec(@"C:\Windows\explorer.exe", @"C:\a,b\c.txt");
        var plain = WindowsShellLauncher.BuildRevealSpec(@"C:\Windows\explorer.exe", @"C:\ab\c.txt");
        var open = WindowsShellLauncher.BuildOpenFolderSpec(@"C:\Windows\explorer.exe", @"C:\a,b");

        Assert.Equal("/select,\"C:\\a,b\\c.txt\"", reveal.RawArguments);
        Assert.Equal(["/select,", @"C:\ab\c.txt"], plain.Arguments);
        Assert.Equal("\"C:\\a,b\"", open.RawArguments);
    }
}
