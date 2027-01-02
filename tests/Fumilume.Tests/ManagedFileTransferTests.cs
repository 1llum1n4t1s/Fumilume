using Fumilume.Services;

namespace Fumilume.Tests;

public sealed class ManagedFileTransferTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "fumilume-transfer-" + Guid.NewGuid().ToString("N"));

    public ManagedFileTransferTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Make(string relative, string? content = "x")
    {
        var path = Path.GetFullPath(Path.Combine(_root, relative));
        if (content is null)
        {
            Directory.CreateDirectory(path);
        }
        else
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, content);
        }

        return path;
    }

    [Fact]
    public void CopyingIntoTheSameFolderNumbersTheCopies()
    {
        var source = Make("a.txt");

        var first = ManagedFileTransfer.Transfer([source], _root, move: false, renameOnCollision: true);
        var second = ManagedFileTransfer.Transfer([source], _root, move: false, renameOnCollision: true);

        Assert.True(first.IsSuccess);
        Assert.Equal(Path.Combine(_root, "a のコピー.txt"), Assert.Single(first.Completed).Destination);
        Assert.Equal(Path.Combine(_root, "a のコピー 2.txt"), Assert.Single(second.Completed).Destination);
        Assert.True(File.Exists(source));
    }

    [Fact]
    public void CollisionsInAnotherFolderAreSkippedAndCounted()
    {
        var a = Make("src/a.txt", "new");
        var b = Make("src/b.txt");
        var c = Make("src/c.txt");
        Make("dst/a.txt", "old");
        Make("dst/c.txt", "old");

        var result = ManagedFileTransfer.Transfer([a, b, c], Path.Combine(_root, "dst"), move: false, renameOnCollision: false);

        Assert.True(result.IsFailed);
        Assert.Equal("2 件は転送先に同名の項目があるため、上書きせずに飛ばしました。", result.ErrorMessage);
        Assert.Equal(Path.Combine(_root, "dst", "b.txt"), Assert.Single(result.Completed).Destination);
        Assert.Equal("old", File.ReadAllText(Path.Combine(_root, "dst", "a.txt")));
    }

    [Fact]
    public void MovingAFolderMovesItsContents()
    {
        var folder = Make(Path.Combine("src", "dir"), content: null);
        Make("src/dir/inner/file.txt", "body");
        Directory.CreateDirectory(Path.Combine(_root, "dst"));

        var result = ManagedFileTransfer.Transfer([folder], Path.Combine(_root, "dst"), move: true, renameOnCollision: false);

        Assert.True(result.IsSuccess);
        Assert.Equal(new ShellTransfer(folder, Path.Combine(_root, "dst", "dir"), MovedWhole: true), Assert.Single(result.Completed));
        Assert.False(Directory.Exists(folder));
        Assert.Equal("body", File.ReadAllText(Path.Combine(_root, "dst", "dir", "inner", "file.txt")));
    }

    [Fact]
    public void CopyingAFolderCopiesItsContentsAndKeepsTheSource()
    {
        var folder = Make("src/dir", content: null);
        Make("src/dir/inner/file.txt", "body");

        var result = ManagedFileTransfer.Transfer([folder], Path.Combine(_root, "src"), move: false, renameOnCollision: true);

        Assert.True(result.IsSuccess);
        Assert.Equal(Path.Combine(_root, "src", "dir のコピー"), Assert.Single(result.Completed).Destination);
        Assert.Equal("body", File.ReadAllText(Path.Combine(_root, "src", "dir のコピー", "inner", "file.txt")));
        Assert.True(File.Exists(Path.Combine(folder, "inner", "file.txt")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TransferringAFolderIntoItselfOrItsDescendantFails(bool move)
    {
        var folder = Make("dir/inner/file.txt");
        var parent = Path.Combine(_root, "dir");

        var intoItself = ManagedFileTransfer.Transfer([parent], parent, move, renameOnCollision: true);
        var intoChild = ManagedFileTransfer.Transfer([parent], Path.Combine(parent, "inner"), move, renameOnCollision: true);

        var verb = move ? "移動" : "コピー";
        Assert.Equal($"「dir」を自分自身またはその中へは{verb}できません。", intoItself.ErrorMessage);
        Assert.Equal($"「dir」を自分自身またはその中へは{verb}できません。", intoChild.ErrorMessage);
        Assert.Empty(intoItself.Completed);
        Assert.Empty(intoChild.Completed);
        Assert.True(File.Exists(folder));
    }

    [Fact]
    public void NoSourcesIsASuccessThatDoesNothing()
    {
        var result = ManagedFileTransfer.Transfer([], _root, move: true, renameOnCollision: true);

        Assert.True(result.IsSuccess);
        Assert.Empty(result.Completed);
    }

    [Fact]
    public void AMissingDestinationFolderFailsBeforeTouchingTheSource()
    {
        var source = Make("a.txt");
        var missing = Path.Combine(_root, "nowhere");

        var result = ManagedFileTransfer.Transfer([source], missing, move: true, renameOnCollision: true);

        Assert.Equal($"転送先のフォルダが見つかりません: {missing}", result.ErrorMessage);
        Assert.Empty(result.Completed);
        Assert.True(File.Exists(source));
    }

    [Fact]
    public void AMissingSourceIsReportedAndTheOthersStillTransfer()
    {
        var present = Make("src/present.txt");
        var ghost = Path.Combine(_root, "src", "ghost.txt");
        var destination = Directory.CreateDirectory(Path.Combine(_root, "dst")).FullName;

        var result = ManagedFileTransfer.Transfer([ghost, present], destination, move: false, renameOnCollision: false);

        Assert.Equal("1 件が失敗しました。「ghost.txt」: 元の項目が見つかりません。", result.ErrorMessage);
        Assert.Equal(
            new ShellTransfer(present, Path.Combine(destination, "present.txt")),
            Assert.Single(result.Completed));
    }

    [Fact]
    public void SkippedAndFailedItemsAreReportedTogether()
    {
        var taken = Make("src/taken.txt");
        var ghost = Path.Combine(_root, "src", "ghost.txt");
        Make("dst/taken.txt", "old");

        var result = ManagedFileTransfer.Transfer(
            [taken, ghost], Path.Combine(_root, "dst"), move: false, renameOnCollision: false);

        Assert.Equal(
            "1 件は転送先に同名の項目があるため、上書きせずに飛ばしました。 1 件が失敗しました。「ghost.txt」: 元の項目が見つかりません。",
            result.ErrorMessage);
        Assert.Empty(result.Completed);
    }

    [Fact]
    public void MovingAFileMovesItAndKeepsItsContent()
    {
        var source = Make("src/a.txt", "body");
        var destination = Directory.CreateDirectory(Path.Combine(_root, "dst")).FullName;

        var result = ManagedFileTransfer.Transfer([source], destination, move: true, renameOnCollision: false);

        Assert.True(result.IsSuccess);
        Assert.Equal(new ShellTransfer(source, Path.Combine(destination, "a.txt"), MovedWhole: true), Assert.Single(result.Completed));
        Assert.False(File.Exists(source));
        Assert.Equal("body", File.ReadAllText(Path.Combine(destination, "a.txt")));
    }

    [Fact]
    public void MovingAFileOntoATakenNameRenamesItWhenAsked()
    {
        var source = Make("src/a.txt", "new");
        Make("dst/a.txt", "old");

        var result = ManagedFileTransfer.Transfer(
            [source], Path.Combine(_root, "dst"), move: true, renameOnCollision: true);

        var renamed = Path.Combine(_root, "dst", "a のコピー.txt");
        Assert.Equal(new ShellTransfer(source, renamed, MovedWhole: true), Assert.Single(result.Completed));
        Assert.Equal("new", File.ReadAllText(renamed));
        Assert.Equal("old", File.ReadAllText(Path.Combine(_root, "dst", "a.txt")));
        Assert.False(File.Exists(source));
    }

    [Fact]
    public void MovingIntoTheFolderItIsAlreadyInChangesNothing()
    {
        var source = Make("a.txt", "body");

        var result = ManagedFileTransfer.Transfer([source], _root, move: true, renameOnCollision: true);

        Assert.Equal(new ShellTransfer(source, source, MovedWhole: true), Assert.Single(result.Completed));
        Assert.Equal("body", File.ReadAllText(source));
    }

    [Fact]
    public void MovingIntoTheSameFolderWrittenWithATrailingSeparatorChangesNothing()
    {
        var source = Make("a.txt", "body");

        var result = ManagedFileTransfer.Transfer(
            [source], _root + Path.DirectorySeparatorChar, move: true, renameOnCollision: true);

        Assert.Equal(new ShellTransfer(source, source, MovedWhole: true), Assert.Single(result.Completed));
    }

    [Fact]
    public void CrossVolumeMove_WhenSourceRemovalFails_ReportsFailureButKeepsTheCompletedCopy()
    {
        var folder = Make(Path.Combine("src", "dir"), content: null);
        Make("src/dir/inner/file.txt", "body");
        var destination = Directory.CreateDirectory(Path.Combine(_root, "dst")).FullName;
        var hooks = new ManagedFileTransfer.Hooks(
            ForceCopyThenDelete: true,
            DeleteSource: _ => throw new IOException("locked"));

        var result = ManagedFileTransfer.Transfer([folder], destination, move: true, renameOnCollision: false, hooks);

        Assert.True(result.IsFailed);
        Assert.Equal(
            "1 件が失敗しました。「dir」: コピーは完了しましたが、元のフォルダを削除できませんでした。locked",
            result.ErrorMessage);
        Assert.Equal(new ShellTransfer(folder, Path.Combine(destination, "dir"), MovedWhole: true), Assert.Single(result.Completed));
        Assert.Equal("body", File.ReadAllText(Path.Combine(destination, "dir", "inner", "file.txt")));
        Assert.True(File.Exists(Path.Combine(folder, "inner", "file.txt")));
    }

    [Fact]
    public void CrossVolumeMove_WhenTheCopyFails_RemovesTheUnfinishedCopyAndKeepsTheSource()
    {
        var folder = Make(Path.Combine("src", "dir"), content: null);
        var locked = Make("src/dir/locked.txt", "body");
        Make("src/dir/other.txt", "other");
        var destination = Directory.CreateDirectory(Path.Combine(_root, "dst")).FullName;
        var hooks = new ManagedFileTransfer.Hooks(true, _ => throw new InvalidOperationException("元は消さない"));
        using var holder = new FileStream(locked, FileMode.Open, FileAccess.Write, FileShare.None);

        var result = ManagedFileTransfer.Transfer([folder], destination, move: true, renameOnCollision: false, hooks);

        Assert.StartsWith("1 件が失敗しました。「dir」: ", result.ErrorMessage);
        Assert.Empty(result.Completed);
        Assert.False(Directory.Exists(Path.Combine(destination, "dir")));
        Assert.True(File.Exists(locked));
        Assert.True(File.Exists(Path.Combine(folder, "other.txt")));
    }

    [Fact]
    public void MovingAFolderLinkMovesOnlyTheLink()
    {
        var real = Make("real/file.txt", "body");
        var link = Path.Combine(_root, "link");
        var destination = Directory.CreateDirectory(Path.Combine(_root, "dst")).FullName;
        var moved = Path.Combine(destination, "link");
        try
        {
            TestLinks.CreateDirectoryLink(link, Path.GetDirectoryName(real)!);

            var result = ManagedFileTransfer.Transfer([link], destination, move: true, renameOnCollision: false);

            Assert.True(result.IsSuccess, result.ErrorMessage);
            Assert.False(Directory.Exists(link));
            Assert.True((File.GetAttributes(moved) & FileAttributes.ReparsePoint) != 0);
            Assert.Equal("body", File.ReadAllText(real));
        }
        finally
        {
            foreach (var path in new[] { link, moved })
            {
                if (Directory.Exists(path))
                {
                    Directory.Delete(path);
                }
            }
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void MovingAFileLinkRecreatesTheLinkAndKeepsTheTarget(bool targetExists)
    {
        var target = Path.Combine(_root, "target.txt");
        if (targetExists)
        {
            File.WriteAllText(target, "body");
        }

        var link = Path.Combine(_root, "link.txt");
        Assert.SkipUnless(TestLinks.TryCreateFileLink(link, target), "ファイルのシンボリックリンクを作る権限が無い。");
        var destination = Directory.CreateDirectory(Path.Combine(_root, "dst")).FullName;
        var moved = Path.Combine(destination, "link.txt");
        try
        {
            var result = ManagedFileTransfer.Transfer([link], destination, move: true, renameOnCollision: false);

            Assert.True(result.IsSuccess, result.ErrorMessage);
            Assert.Null(new FileInfo(link).LinkTarget);
            Assert.False(File.Exists(link));
            Assert.Equal(target, new FileInfo(moved).LinkTarget);
            Assert.Equal(targetExists, File.Exists(target));
        }
        finally
        {
            File.Delete(moved);
            File.Delete(link);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ADestinationThatLeadsBackInsideTheSourceIsRefusedBeforeAnythingIsCopied(bool move)
    {
        var folder = Make(Path.Combine("src", "dir"), content: null);
        var inner = Make("src/dir/inner", content: null);
        Make("src/dir/file.txt", "body");
        var link = Path.Combine(_root, "into");
        TestLinks.CreateDirectoryLink(link, inner);
        try
        {
            var result = ManagedFileTransfer.Transfer([folder], link, move, renameOnCollision: false);

            Assert.False(result.IsSuccess);
            Assert.Contains("自分自身", result.ErrorMessage);
            Assert.Empty(Directory.EnumerateFileSystemEntries(inner));
            Assert.Equal("body", File.ReadAllText(Path.Combine(folder, "file.txt")));
        }
        finally
        {
            Directory.Delete(link);
        }
    }

    [Fact]
    public void CrossVolumeMove_DeletesTheSourceAfterCopying()
    {
        var folder = Make(Path.Combine("src", "dir"), content: null);
        Make("src/dir/file.txt", "body");
        var destination = Directory.CreateDirectory(Path.Combine(_root, "dst")).FullName;
        var hooks = new ManagedFileTransfer.Hooks(true, path => Directory.Delete(path, recursive: true));

        var result = ManagedFileTransfer.Transfer([folder], destination, move: true, renameOnCollision: false, hooks);

        Assert.True(result.IsSuccess, result.ErrorMessage);
        Assert.False(Directory.Exists(folder));
        Assert.Equal("body", File.ReadAllText(Path.Combine(destination, "dir", "file.txt")));
    }
}
