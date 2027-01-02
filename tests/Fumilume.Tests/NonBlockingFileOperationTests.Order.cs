using System.Collections.Specialized;
using System.Diagnostics;
using Fumilume.Models;
using Fumilume.Services;
using Fumilume.ViewModels;

namespace Fumilume.Tests;

public sealed partial class NonBlockingFileOperationTests
{
    public static TheoryData<string, string> OvertakingSaves()
    {
        var data = new TheoryData<string, string>();
        foreach (var waiting in new[] { "scope", "resolve" })
        foreach (var then in new[] { "save", "saveall", "closesave", "reload" })
        {
            data.Add(waiting, then);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(OvertakingSaves))]
    public void ALaterSaveOrReloadDoesNotOvertakeAWaitingSaveAs(string waiting, string then) => RunStage(async stage =>
    {
        var original = Path.Combine(stage.Outside, "spare.txt");
        var document = await OpenDocumentAsync(stage, original);
        document.Text = "edited";
        var target = waiting == "scope"
            ? Path.Combine(stage.Box, "new.txt")
            : Path.Combine(stage.Destination, "new.txt");
        stage.Dialogs.SavePath = target;
        stage.Dialogs.Decision = UnsavedDocumentDecision.Save;

        var held = waiting == "scope" ? await HoldShellAsync(stage, "rename") : default;
        var gate = waiting == "resolve" ? stage.Files.Close(stage.Destination) : null;
        var first = SelectAndRunAsync(stage, document, stage.Model.SaveAsCommand);
        await Settle();
        var second = then switch
        {
            "save" => SelectAndRunAsync(stage, document, stage.Model.SaveCommand),
            "saveall" => stage.Model.SaveAllCommand.ExecuteAsync(null),
            "closesave" => stage.Model.CloseTabCommand.ExecuteAsync(document),
            _ => SelectAndRunAsync(stage, document, stage.Model.ReloadCommand),
        };
        await Settle();
        var originalWhileWaiting = File.ReadAllText(original);
        held.Release?.SetResult();
        gate?.SetResult();
        await Task.WhenAll(first, second, held.Operation ?? Task.CompletedTask).WaitAsync(Limit, TestContext.Current.CancellationToken);

        Assert.Equal("spare", originalWhileWaiting);
        Assert.Equal("spare", File.ReadAllText(original));
        Assert.Equal("edited", File.ReadAllText(target));
        if (then != "closesave")
        {
            Assert.Equal(target, document.FilePath);
            Assert.False(document.IsModified);
            Assert.Equal("edited", document.Text);
        }
    });

    [Fact]
    public void StackedSavesAndReloadsEndAsIfRunOneAtATime()
    {
        var differences = new List<string>();
        var counts = new Dictionary<string, int>();
        foreach (var seed in new[] { 52, 126, 157, 248, 342, 389, 391, 397, 400, 402, 441, 500, 507, 510 })
        {
            var outcome = OrderOracle.Run(fixture, seed);
            foreach (var (name, count) in outcome.Counts)
            {
                counts[name] = counts.GetValueOrDefault(name) + count;
            }

            if (outcome.Violations.Count > 0)
            {
                differences.Add($"seed {seed} {string.Join(" | ", outcome.Script)}\n{string.Join('\n', outcome.Violations)}");
            }
        }

        Assert.True(differences.Count == 0, $"{differences.Count}\n{string.Join('\n', differences.Take(4))}");
        Assert.All(
            new[] { "overtook", "deferred", "superseded", "verdict-held", "tab-gone", "joined-save" },
            name => Assert.True(counts.GetValueOrDefault(name) > 0, $"{name} was never reached"));
    }

    [Fact]
    public void AReopenedPreviewPdfDoesNotBecomeASecondPreviewTab() => RunStage(async stage =>
    {
        var pdfPath = Path.Combine(stage.Box, "a.pdf");
        File.WriteAllBytes(pdfPath, PdfTextSelectionE2ETests.CreateFixturePdf());
        await stage.Model.OpenFolderFileAsync(pdfPath, permanent: false);
        var (running, release) = await HoldShellAsync(stage, "rename");
        await stage.Model.OpenFolderFileAsync(Path.Combine(stage.Outside, "spare.txt"), permanent: false);
        release.SetResult();
        await running.WaitAsync(Limit, TestContext.Current.CancellationToken);

        var preview = Assert.Single(stage.Model.Tabs, tab => tab.IsPreview);
        Assert.IsType<DocumentViewModel>(preview);
        Assert.False(Assert.Single(stage.Model.Tabs.OfType<PdfDocumentViewModel>()).IsPreview);
        DisposePdfs(stage);
    });

    [Fact]
    public void AnEmptyTabMadeWhileThePdfIsClosedStaysSelected() => RunStage(async stage =>
    {
        var pdfPath = Path.Combine(stage.Box, "a.pdf");
        File.WriteAllBytes(pdfPath, PdfTextSelectionE2ETests.CreateFixturePdf());
        var secondPath = Path.Combine(stage.Box, "b.pdf");
        File.WriteAllBytes(secondPath, PdfTextSelectionE2ETests.CreateFixturePdf());
        await stage.Model.OpenPathsAsync([pdfPath, secondPath]);
        var (running, release) = await HoldShellAsync(stage, "rename");
        var filler = Assert.Single(stage.Model.Documents);
        stage.Model.NewDocumentCommand.Execute(null);
        var made = stage.Model.SelectedTab;
        release.SetResult();
        await running.WaitAsync(Limit, TestContext.Current.CancellationToken);

        Assert.Same(made, stage.Model.SelectedTab);
        Assert.Same(made, Assert.Single(stage.Model.Documents));
        Assert.DoesNotContain(filler, stage.Model.Tabs);
        Assert.Equal(2, stage.Model.Tabs.OfType<PdfDocumentViewModel>().Count());
        DisposePdfs(stage);
    });

    [Fact]
    public void ASessionTakenWhileThePdfIsClosedStillHoldsIt() => RunStage(async stage =>
    {
        var pdfPath = Path.Combine(stage.Box, "a.pdf");
        File.WriteAllBytes(pdfPath, PdfTextSelectionE2ETests.CreateFixturePdf());
        var other = Path.Combine(stage.Outside, "spare.txt");
        await stage.Model.OpenPathsAsync([pdfPath, other]);
        var pdf = Assert.Single(stage.Model.Tabs.OfType<PdfDocumentViewModel>());
        stage.Model.SelectedTab = pdf;
        pdf.IsPinned = true;
        var before = stage.Model.CaptureSession();
        var (running, release) = await HoldShellAsync(stage, "rename");

        var during = stage.Model.CaptureSession();
        release.SetResult();
        await running.WaitAsync(Limit, TestContext.Current.CancellationToken);
        var after = stage.Model.CaptureSession();

        static string[] Describe(SessionState session) => [.. session.Tabs.Select((tab, index) =>
            $"{Path.GetFileName(tab.FilePath)} {tab.IsPinned} {tab.PdfPage} {index == session.SelectedTabIndex}")];
        Assert.Equal(Describe(before), Describe(during));
        Assert.Equal(Describe(before), Describe(after));
        DisposePdfs(stage);
    });

    private static void DisposePdfs(Stage stage)
    {
        foreach (var pdf in stage.Model.Tabs.OfType<PdfDocumentViewModel>().ToArray())
        {
            pdf.Dispose();
        }
    }

    public static TheoryData<string, string, string> Disturbances()
    {
        var data = new TheoryData<string, string, string>();
        foreach (var operation in new[] { "rename", "create" })
        foreach (var when in new[] { "early", "late" })
        foreach (var what in new[] { "reselect", "panel" })
        {
            data.Add(operation, when, what);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Disturbances))]
    public void TheNewItemDoesNotTakeASelectionTheUserMoved(string operation, string when, string what) => RunStage(async stage =>
    {
        File.WriteAllText(Path.Combine(stage.Work, "stay.txt"), "stay");
        await stage.Model.OpenFolderPathAsync(stage.Work);
        var root = Assert.Single(stage.Model.FolderRoots);
        root.IsExpanded = true;
        await stage.Model.RefreshFolderCommand.ExecuteAsync(null);
        stage.Model.SelectedTreeNode = root.Children.Single(node => node.Name == "box");
        var (running, release) = await HoldShellAsync(stage, operation);
        var made = operation == "rename" ? "renamed" : "made.txt";
        var disturbed = false;
        void Disturb()
        {
            if (disturbed)
            {
                return;
            }

            disturbed = true;
            if (what == "panel")
            {
                stage.Model.SidePanel.Kind = SidePanelKind.Outline;
            }
            else
            {
                stage.Model.SelectedTreeNode = root.Children.Single(node => node.Name == "stay.txt");
            }
        }

        if (when == "early")
        {
            Disturb();
        }
        else
        {
            root.Children.CollectionChanged += (_, change) =>
            {
                if (change.NewItems?.OfType<FolderTreeNode>().Any(node => node.Name == made) == true)
                {
                    Disturb();
                }
            };
        }

        release.SetResult();
        await running.WaitAsync(Limit, TestContext.Current.CancellationToken);

        Assert.True(disturbed);
        Assert.NotEqual(made, stage.Model.SelectedTreeNode?.Name);
        if (what == "reselect")
        {
            Assert.Equal("stay.txt", stage.Model.SelectedTreeNode?.Name);
        }
    });

    private static string CaseSensitiveFolder(string parent)
    {
        var folder = Directory.CreateDirectory(Path.Combine(parent, "cases")).FullName;
        using var process = Process.Start(new ProcessStartInfo("fsutil.exe", ["file", "setCaseSensitiveInfo", folder, "enable"])
        {
            CreateNoWindow = true,
            UseShellExecute = false,
        })!;
        process.WaitForExit();
        Assert.SkipUnless(process.ExitCode == 0, "大小を区別するフォルダーを作れない環境");
        return folder;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ACaseTwinThatVanishedIsNotFollowedToItsSiblingsNewPlace(bool openInATab) => RunStage(async stage =>
    {
        var folder = CaseSensitiveFolder(stage.Work);
        var lower = Path.Combine(folder, "a.txt");
        var upper = Path.Combine(folder, "A.txt");
        File.WriteAllText(lower, "lower");
        File.WriteAllText(upper, "upper");
        var document = openInATab ? await OpenDocumentAsync(stage, upper) : null;
        if (document is not null)
        {
            document.Text = "unsaved";
        }

        var release = new TaskCompletionSource();
        var started = new TaskCompletionSource();
        stage.Shell.Latency = () =>
        {
            started.TrySetResult();
            return release.Task;
        };
        var rename = stage.Model.RenamePathAsync(lower);
        await started.Task.WaitAsync(Limit, TestContext.Current.CancellationToken);
        var delete = openInATab ? Task.CompletedTask : stage.Model.DeletePathAsync(upper);
        File.Delete(upper);
        release.SetResult();
        await Task.WhenAll(rename, delete).WaitAsync(Limit, TestContext.Current.CancellationToken);

        Assert.Equal("lower", File.ReadAllText(Path.Combine(folder, "renamed")));
        if (document is not null)
        {
            Assert.Equal(upper, document.FilePath);
        }
    });

    [Theory]
    [InlineData("upper", false)]
    [InlineData("upper", true)]
    [InlineData("gone-before", false)]
    [InlineData("gone-before", true)]
    public void APathInACaseSensitiveFolderIsNotFollowedAcrossTheCaseDifference(string layout, bool openInATab) => RunStage(async stage =>
    {
        var folder = CaseSensitiveFolder(stage.Work);
        var source = layout == "upper"
            ? Path.Combine(Directory.CreateDirectory(Path.Combine(folder, "dir")).FullName, "a.txt")
            : Path.Combine(folder, "a.txt");
        var other = layout == "upper"
            ? Path.Combine(Directory.CreateDirectory(Path.Combine(folder, "Dir")).FullName, "a.txt")
            : Path.Combine(folder, "A.txt");
        File.WriteAllText(source, "source");
        File.WriteAllText(other, "other");
        var document = openInATab ? await OpenDocumentAsync(stage, other) : null;
        if (document is not null)
        {
            document.Text = "unsaved";
        }

        var unrelated = Path.Combine(stage.Outside, "spare.txt");
        var release = new TaskCompletionSource();
        var started = new TaskCompletionSource();
        stage.Shell.Latency = () =>
        {
            started.TrySetResult();
            return release.Task;
        };
        stage.Dialogs.Replies = new Queue<string>(layout == "gone-before" ? ["moved-aside", "renamed"] : ["renamed"]);
        var first = layout == "gone-before" ? stage.Model.RenamePathAsync(unrelated) : Task.CompletedTask;
        var rename = stage.Model.RenamePathAsync(source);
        await started.Task.WaitAsync(Limit, TestContext.Current.CancellationToken);
        var delete = openInATab ? Task.CompletedTask : stage.Model.DeletePathAsync(other);
        File.Delete(other);
        release.SetResult();
        await Task.WhenAll(first, rename, delete).WaitAsync(Limit, TestContext.Current.CancellationToken);

        Assert.Equal("source", File.ReadAllText(Path.Combine(Path.GetDirectoryName(source)!, "renamed")));
        if (document is not null)
        {
            Assert.Equal(other, document.FilePath);
        }
    });

    [Fact]
    public void ADifferentlySpelledPathInAnOrdinaryFolderStillFollows() => RunStage(async stage =>
    {
        var document = await OpenDocumentAsync(stage, Path.Combine(stage.Work, "BOX", "INNER.txt"));

        await stage.Model.RenamePathAsync(stage.Box).WaitAsync(Limit, TestContext.Current.CancellationToken);

        Assert.Equal(Path.Combine(stage.Work, "renamed", "INNER.txt"), document.FilePath);
    });

    [Fact]
    public void AFolderThatCannotBeAskedIsListedAndOneThatCannotBeListedFollowsOnlyTheExactSpelling()
    {
        using var storage = new TemporaryStorage();
        var folder = CaseSensitiveFolder(storage.Path);
        File.WriteAllText(Path.Combine(folder, "a.txt"), "a");
        File.WriteAllText(Path.Combine(folder, "A.txt"), "A");
        File.WriteAllText(Path.Combine(folder, "b.txt"), "b");
        var missing = Path.Combine(storage.Path, "missing", "c.txt");

        Assert.True(FileIdentity.IsCaseSensitive(folder + Path.DirectorySeparatorChar));
        Assert.False(FileIdentity.IsCaseSensitive(storage.Path + Path.DirectorySeparatorChar));
        string[] sources = [Path.Combine(folder, "a.txt"), Path.Combine(folder, "b.txt"), missing];
        var remap = new PathRemap(sources.Select(path => new ShellTransfer(path, string.Empty)), FolderCases.Of(sources, _ => null));

        Assert.True(remap.TryRebase(sources[0], out _));
        Assert.False(remap.TryRebase(Path.Combine(folder, "A.txt"), out _));
        Assert.True(remap.TryRebase(Path.Combine(folder, "B.txt"), out _));
        Assert.False(remap.TryRebase(Path.Combine(storage.Path, "missing", "C.txt"), out _));
        Assert.True(remap.TryRebase(missing, out _));
    }

    [Fact]
    public void AFailedTextCopyDoesNotLetTheFileCopyOverwriteALaterOutsideCopy() => RunStage(async stage =>
    {
        var text = new TaskCompletionSource();
        stage.Dialogs.HoldText = text.Task;
        var first = stage.Model.CopyPathTextAsync(stage.Inner);
        var second = stage.Model.SetClipboardAsync(stage.Closed, isCut: false);
        var external = Path.Combine(stage.Outside, "spare.txt");
        stage.Shell.CopyOutside(external);
        text.SetException(new InvalidOperationException("busy"));
        await Task.WhenAll(first, second).WaitAsync(Limit, TestContext.Current.CancellationToken);

        Assert.Equal([external], stage.Shell.Clipboard?.Paths);
        Assert.Contains("ファイルをクリップボードへ入れられませんでした。", stage.Dialogs.Errors);
    });

    [Fact]
    public void ASaveWaitsWhenTheOperationTouchesItsBackup() => RunStage(async stage =>
    {
        var path = Path.Combine(stage.Outside, "spare.txt");
        var backup = path + ".bak";
        File.WriteAllText(backup, "older");
        stage.Model.Options.CreateBackupOnSave = true;
        var document = await OpenDocumentAsync(stage, path);
        document.Text = "edited";
        var release = new TaskCompletionSource();
        var started = new TaskCompletionSource();
        stage.Shell.Latency = () =>
        {
            started.TrySetResult();
            return release.Task;
        };
        var rename = stage.Model.RenamePathAsync(backup);
        await started.Task.WaitAsync(Limit, TestContext.Current.CancellationToken);

        var save = SelectAndRunAsync(stage, document, stage.Model.SaveCommand);
        await Settle();
        var finishedEarly = save.IsCompleted;
        release.SetResult();
        await Task.WhenAll(rename, save).WaitAsync(Limit, TestContext.Current.CancellationToken);

        Assert.False(finishedEarly);
        Assert.Equal("older", File.ReadAllText(Path.Combine(stage.Outside, "renamed")));
        Assert.Equal("spare", File.ReadAllText(backup));
    });

    [Fact]
    public void TheWaitingNoticeIsRemovedWhenTheWaitEnds() => RunStage(async stage =>
    {
        await OpenDocumentAsync(stage, Path.Combine(stage.Outside, "spare.txt"));
        var document = await OpenDocumentAsync(stage, stage.Inner);
        document.Text = "edited";
        var (running, release) = await HoldShellAsync(stage, "rename");
        stage.Shell.Inject(FakeShellFileService.RenameOperation, ShellOperationOutcome.Failed);
        var save = SelectAndRunAsync(stage, document, stage.Model.SaveCommand);
        await Settle();
        Assert.Contains("完了を待っています", stage.Model.StatusMessage);
        await stage.Model.CloseTabCommand.ExecuteAsync(document);
        release.SetResult();
        await Task.WhenAll(running, save).WaitAsync(Limit, TestContext.Current.CancellationToken);

        Assert.DoesNotContain("完了を待っています", stage.Model.StatusMessage);
    });

    [Fact]
    public async Task AnUnrelatedLongPathIsNotTreatedAsTouched()
    {
        using var storage = new TemporaryStorage();
        var folder = storage.Path;
        for (var index = 0; index < 8; index++)
        {
            folder = Path.Combine(folder, new string((char)('a' + index), 40));
        }

        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, "long.txt");
        File.WriteAllText(path, "x");
        var other = Directory.CreateDirectory(Path.Combine(storage.Path, "other")).FullName;

        Assert.NotNull(FileIdentity.TryRead(path));
        Assert.NotNull(FileIdentity.TryRead(folder + Path.DirectorySeparatorChar));
        Assert.True(FileIdentity.IsSameItem(path, Path.Combine(folder, "LONG.txt")));
        var unrelated = await ShellPathScope.CaptureAsync([other]);
        Assert.False(await unrelated.MayTouchAsync(path));
        var touching = await ShellPathScope.CaptureAsync([folder]);
        Assert.True(await touching.MayTouchAsync(path));
        var from = await ShellPathScope.CaptureAsync([path]);
        Assert.True(await from.MayTouchAsync(path));
    }
}
