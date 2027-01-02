using Fumilume.Models;
using Fumilume.Services;
using Fumilume.ViewModels;

namespace Fumilume.Tests;

public sealed partial class NonBlockingFileOperationTests
{
    private static Task Bounded(Task task) => task.WaitAsync(Limit, TestContext.Current.CancellationToken);

    [Fact]
    public void ASaveHeldByAnOperationDoesNotHoldTheNextOneInSaveAll() => RunStage(async stage =>
    {
        var held = await OpenDocumentAsync(stage, stage.Inner);
        var free = await OpenDocumentAsync(stage, Path.Combine(stage.Outside, "spare.txt"));
        held.Text = "held";
        free.Text = "free";
        var (running, release) = await HoldShellAsync(stage, "rename");

        var all = stage.Model.SaveAllCommand.ExecuteAsync(null);
        await Settle();
        Assert.Equal("free", File.ReadAllText(free.FilePath!));
        Assert.False(all.IsCompleted);
        release.SetResult();
        await Bounded(running);
        await Bounded(all);

        Assert.Equal("held", File.ReadAllText(held.FilePath!));
        Assert.False(held.IsModified);
    });

    [Fact]
    public void ADeleteAskedAfterTwoSavesRunsAfterBoth() => RunStage(async stage =>
    {
        var document = await OpenDocumentAsync(stage, stage.Inner);
        document.Text = "first";
        var release = stage.Files.HoldWrites();

        var first = stage.Model.SaveCommand.ExecuteAsync(null);
        document.Text = "second";
        var second = stage.Model.SaveCommand.ExecuteAsync(null);
        var delete = stage.Model.DeletePathAsync(stage.Inner);
        await Settle();
        release.SetResult();
        await Bounded(first);
        await Bounded(second);
        await Bounded(delete);

        Assert.False(File.Exists(stage.Inner));
    });

    [Fact]
    public void ASaveAskedWhileADeleteWaitsIsWrittenAfterIt() => RunStage(async stage =>
    {
        var path = Path.Combine(stage.Outside, "spare.txt");
        var document = await OpenDocumentAsync(stage, path);
        document.Text = "edited";
        var (running, release) = await HoldShellAsync(stage, "rename");

        var delete = stage.Model.DeletePathAsync(path);
        var save = stage.Model.SaveCommand.ExecuteAsync(null);
        await Settle();
        release.SetResult();
        await Bounded(running);
        await Bounded(delete);
        await Bounded(save);

        Assert.Equal("edited", File.ReadAllText(path));
    });

    [Fact]
    public void ClosingAfterASaveAsThatHasNotFinishedAsksFirst() => RunStage(async stage =>
    {
        var document = await OpenDocumentAsync(stage, stage.Inner);
        var target = Path.Combine(stage.Outside, "as.txt");
        stage.Dialogs.SavePath = target;
        stage.Dialogs.Decision = UnsavedDocumentDecision.Cancel;
        var release = stage.Files.HoldWrites();

        var save = stage.Model.SaveAsCommand.ExecuteAsync(null);
        await Settle();
        await Bounded(document.CloseTabCommand.ExecuteAsync(null));
        Assert.Contains(document, stage.Model.Tabs);
        release.SetResult();
        await Bounded(save);

        Assert.Equal(target, document.FilePath);
    });

    [Fact]
    public void ASaveAsIsAskedAndWrittenWhileAnOperationHoldsTheDocument() => RunStage(async stage =>
    {
        var document = await OpenDocumentAsync(stage, stage.Inner);
        document.Text = "edited";
        var target = Path.Combine(stage.Outside, "escape.txt");
        stage.Dialogs.SavePath = target;
        var (running, release) = await HoldShellAsync(stage, "rename");

        var save = stage.Model.SaveCommand.ExecuteAsync(null);
        await Bounded(stage.Model.SaveAsCommand.ExecuteAsync(null));
        Assert.Equal("edited", File.ReadAllText(target));
        await Bounded(save);
        release.SetResult();
        await Bounded(running);

        Assert.Equal(target, document.FilePath);
        Assert.NotEqual("edited", File.ReadAllText(Path.Combine(stage.Work, "renamed", "inner.txt")));
    });

    [Fact]
    public void SaveAllAfterASaveDoesNotWriteTheSameTextTwice() => RunStage(async stage =>
    {
        stage.Model.Options.CreateBackupOnSave = true;
        var document = await OpenDocumentAsync(stage, Path.Combine(stage.Outside, "spare.txt"));
        document.Text = "edited";
        var original = File.ReadAllText(document.FilePath!);
        var release = stage.Files.HoldWrites();

        var save = stage.Model.SaveCommand.ExecuteAsync(null);
        var all = stage.Model.SaveAllCommand.ExecuteAsync(null);
        release.SetResult();
        await Bounded(save);
        await Bounded(all);

        Assert.Equal(original, File.ReadAllText(document.FilePath + ".bak"));
    });

    [Fact]
    public void AnotherTabClosesWhileOneIsWaitingForItsSave() => RunStage(async stage =>
    {
        var held = await OpenDocumentAsync(stage, stage.Inner);
        var free = await OpenDocumentAsync(stage, Path.Combine(stage.Outside, "spare.txt"));
        held.Text = "edited";
        stage.Dialogs.Decision = UnsavedDocumentDecision.Save;
        var (running, release) = await HoldShellAsync(stage, "rename");

        var closing = stage.Model.CloseTabCommand.ExecuteAsync(held);
        Assert.True(stage.Model.CloseTabCommand.CanExecute(free));
        await Bounded(stage.Model.CloseTabCommand.ExecuteAsync(free));
        Assert.DoesNotContain(free, stage.Model.Tabs);
        release.SetResult();
        await Bounded(running);
        await Bounded(closing);

        Assert.DoesNotContain(held, stage.Model.Tabs);
    });

    [Fact]
    public void AMergedMoveThatLeavesAFileBehindKeepsItsTab() => RunStage(async stage =>
    {
        var left = await OpenDocumentAsync(stage, stage.Inner);
        var moved = await OpenDocumentAsync(stage, stage.Closed);
        var merged = Directory.CreateDirectory(Path.Combine(stage.Destination, "box")).FullName;
        stage.Shell.TransferInstead = (_, _) =>
        {
            File.Move(stage.Closed, Path.Combine(merged, "closed.txt"));
            File.WriteAllText(Path.Combine(merged, "inner.txt"), "another");
            return ShellOperationResult.Success(
            [
                new ShellTransfer(stage.Box, merged),
                new ShellTransfer(stage.Closed, Path.Combine(merged, "closed.txt"), MovedWhole: true),
            ]);
        };
        await stage.Shell.SetFileClipboardAsync([stage.Box], isCut: true);

        await Bounded(stage.Model.PasteIntoFolderAsync(stage.Destination));

        Assert.Equal(stage.Inner, left.FilePath);
        Assert.Equal(Path.Combine(merged, "closed.txt"), moved.FilePath);
    });

    [Fact]
    public void ACaseOnlyFolderRenameCarriesATabSpelledAnotherWay() => RunStage(async stage =>
    {
        var document = await OpenDocumentAsync(stage, Path.Combine(stage.Work, "BOX", "inner.txt"));
        stage.Dialogs.Replies = new Queue<string>(["Box"]);

        await Bounded(stage.Model.RenamePathAsync(stage.Box));

        Assert.Equal(Path.Combine(stage.Work, "Box", "inner.txt"), document.FilePath);
    });

    [Fact]
    public void FollowingATabIsNotTheUserMovingTheTreeSelection() => RunStage(async stage =>
    {
        var stay = Path.Combine(stage.Work, "stay.txt");
        File.WriteAllText(stay, "stay");
        var document = await OpenDocumentAsync(stage, stay);
        stage.Model.NewDocumentCommand.Execute(null);
        await stage.Model.OpenFolderPathAsync(stage.Work);
        var root = Assert.Single(stage.Model.FolderRoots);
        root.IsExpanded = true;
        await stage.Model.RefreshFolderCommand.ExecuteAsync(null);
        stage.Model.SelectedTreeNode = root.Children.Single(node => node.Name == "box");
        var (running, release) = await HoldShellAsync(stage, "create");

        stage.Model.SelectedTab = document;
        await Settle();
        Assert.Equal("stay.txt", stage.Model.SelectedTreeNode?.Name);
        release.SetResult();
        await Bounded(running);
        await Settle();

        Assert.Equal("made.txt", stage.Model.SelectedTreeNode?.Name);
    });

    [Fact]
    public void ASelectedTwinThatDiffersOnlyInCaseKeepsItsSelection() => RunStage(async stage =>
    {
        var folder = CaseSensitiveFolder(stage.Work);
        File.WriteAllText(Path.Combine(folder, "a.txt"), "lower");
        File.WriteAllText(Path.Combine(folder, "A.txt"), "upper");
        await stage.Model.OpenFolderPathAsync(folder);
        var root = Assert.Single(stage.Model.FolderRoots);
        root.IsExpanded = true;
        await stage.Model.RefreshFolderCommand.ExecuteAsync(null);
        stage.Model.SelectedTreeNode = root.Children.Single(node => node.Name == "A.txt");

        await Bounded(stage.Model.RenamePathAsync(Path.Combine(folder, "a.txt")));

        Assert.Equal("A.txt", stage.Model.SelectedTreeNode?.Name);
    });

    [Fact]
    public void FoldersAreListedOnlyWhenASpellingIsActuallyCompared()
    {
        using var storage = new TemporaryStorage();
        var source = Path.Combine(storage.Path, "a.txt");
        var other = Path.Combine(storage.Path, "A.txt");
        File.WriteAllText(source, "a");

        var unasked = FolderCases.Of([source], _ => null, [source]);
        var asked = FolderCases.Of([source], _ => null, [other]);

        Assert.True(unasked.Separates(other, source));
        Assert.False(asked.Separates(other, source));
    }
}
