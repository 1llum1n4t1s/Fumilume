using Avalonia;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using AvaloniaEdit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Velopack;
using Velopack.Locators;
using Velopack.Logging;
using Velopack.Sources;
using VelopackUpdateDialog;
using System.Text;
using Avalonia.Controls;
using Avalonia.Threading;
using Fumilume.Models;
using Fumilume.Services;
using Fumilume.ViewModels;
using Fumilume.Views;

namespace Fumilume.Tests;

[Collection(HeadlessAppCollection.Name)]
public sealed class ShellTurnAndSaveTests(HeadlessAppFixture fixture)
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);

    private sealed record Scene(
        MainWindowViewModel Model,
        NonBlockingFileOperationTests.GatedFiles Files,
        FakeShellFileService Shell,
        ScriptedDialogs Dialogs,
        string Work,
        string Folder,
        string Target,
        string Other,
        string Third);

    private void Run(Func<Scene, Task> body) => fixture.Run(() =>
    {
        using var storage = new TemporaryStorage();
        var work = Directory.CreateDirectory(Path.Combine(storage.Path, "work")).FullName;
        var folder = Directory.CreateDirectory(Path.Combine(work, "folder")).FullName;
        var target = Path.Combine(work, "target.txt");
        var other = Path.Combine(work, "other.txt");
        var third = Path.Combine(work, "third.txt");
        File.WriteAllText(target, "target");
        File.WriteAllText(other, "other");
        File.WriteAllText(third, "third");
        var shell = new FakeShellFileService(Path.Combine(storage.Path, "trash"));
        var files = new NonBlockingFileOperationTests.GatedFiles();
        var dialogs = new ScriptedDialogs();
        var vm = new MainWindowViewModel(files, dialogs, new AppSettings(), shellFiles: shell);

        SingleThreadedAsync.Run(() => body(new Scene(vm, files, shell, dialogs, work, folder, target, other, third)));
    });

    [Fact]
    public void AnErrorReportDoesNotHoldTheTurn() => Run(async scene =>
    {
        await scene.Shell.SetFileClipboardAsync([scene.Target], isCut: false);
        scene.Shell.Inject(FakeShellFileService.TransferOperation, ShellOperationOutcome.Failed);
        var report = new TaskCompletionSource();
        scene.Dialogs.HoldErrors = report.Task;

        var paste = scene.Model.PasteIntoFolderAsync(scene.Folder);
        await scene.Model.DeletePathAsync(scene.Target).WaitAsync(Limit, TestContext.Current.CancellationToken);

        Assert.False(paste.IsCompleted);
        Assert.Single(scene.Shell.CallsOf(FakeShellFileService.TrashOperation));
        report.SetResult();
        await paste;
    });

    [Fact]
    public void AWaitingOperationSaysWhatItWaitsFor() => Run(async scene =>
    {
        await scene.Shell.SetFileClipboardAsync([scene.Target], isCut: false);
        var release = scene.Files.Close(scene.Folder);
        var paste = scene.Model.PasteIntoFolderAsync(scene.Folder);

        var delete = scene.Model.DeletePathAsync(scene.Target);

        var notice = scene.Model.StatusMessage;
        Assert.Contains("target.txt の削除", notice, StringComparison.Ordinal);
        Assert.Contains("folder への貼り付け", notice, StringComparison.Ordinal);
        release.SetResult();
        await paste;
        await delete;
        Assert.NotEqual(notice, scene.Model.StatusMessage);
    });

    [Fact]
    public void ClosingDropsTheWaitingOperationWithoutAnError() => Run(async scene =>
    {
        await scene.Shell.SetFileClipboardAsync([scene.Target], isCut: false);
        var release = scene.Files.Close(scene.Folder);
        var paste = scene.Model.PasteIntoFolderAsync(scene.Folder);
        var delete = scene.Model.DeletePathAsync(scene.Target);

        scene.Model.AbandonWaitingShellOperations();
        await delete.WaitAsync(Limit, TestContext.Current.CancellationToken);
        release.SetResult();
        await paste;

        Assert.Empty(scene.Shell.CallsOf(FakeShellFileService.TrashOperation));
        Assert.Empty(scene.Dialogs.Errors);
    });

    [Fact]
    public void AnUnresponsiveCopyKeepsEditingAndSavingAvailable() => Run(async scene =>
    {
        var hold = new TaskCompletionSource();
        scene.Shell.HoldClipboardPreparation = _ => hold.Task;
        await scene.Model.OpenPathsAsync([scene.Other]);
        var copy = scene.Model.SetClipboardAsync(scene.Target, isCut: false);
        var paste = scene.Model.PasteIntoFolderAsync(scene.Folder);
        Assert.Contains("クリップボードへの登録を待っています", scene.Model.StatusMessage, StringComparison.Ordinal);

        var document = scene.Model.Documents.Single(item => item.FilePath == scene.Other);
        document.EditorDocument.Insert(0, "x");
        await scene.Model.SaveAllCommand.ExecuteAsync(null).WaitAsync(Limit, TestContext.Current.CancellationToken);

        Assert.Equal("xother", File.ReadAllText(scene.Other));
        Assert.False(paste.IsCompleted);
        hold.SetResult();
        await copy;
        await paste;
        Assert.True(File.Exists(Path.Combine(scene.Folder, "target.txt")));
    });

    [Fact]
    public void ANewItemForADeletedFolderIsNotMadeInItsParent() => Run(async scene =>
    {
        scene.Dialogs.Prompt = (_, _) => "made.txt";
        var release = scene.Files.Close(scene.Folder);
        var delete = scene.Model.DeletePathAsync(scene.Folder);
        var create = scene.Model.CreateItemAsync(scene.Folder, isFolder: false);

        release.SetResult();
        await delete;
        await create;

        Assert.Empty(scene.Shell.CallsOf(FakeShellFileService.CreateFileOperation));
        Assert.Contains("見つかりません", Assert.Single(scene.Dialogs.Errors), StringComparison.Ordinal);
    });

    [Fact]
    public void APasteSourceRemovedByAnEarlierOperationIsNotFound() => Run(async scene =>
    {
        await scene.Shell.SetFileClipboardAsync([scene.Target], isCut: false);
        scene.Model.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(MainWindowViewModel.StatusMessage)
                && scene.Model.StatusMessage.EndsWith("を削除しました", StringComparison.Ordinal))
            {
                File.WriteAllText(scene.Target, "another");
            }
        };
        var release = scene.Files.Close(scene.Target);
        var delete = scene.Model.DeletePathAsync(scene.Target);
        var paste = scene.Model.PasteIntoFolderAsync(scene.Folder);

        release.SetResult();
        await delete;
        await paste;

        Assert.Empty(scene.Shell.CallsOf(FakeShellFileService.TransferOperation));
        Assert.Contains("target.txt が見つかりません", Assert.Single(scene.Dialogs.Errors), StringComparison.Ordinal);
    });

    [Fact]
    public void AnUnfinishedTreeLoadDoesNotStopPastesReportsOrOpening() => Run(async scene =>
    {
        var cancellation = TestContext.Current.CancellationToken;
        await scene.Model.OpenFolderPathAsync(scene.Work);
        scene.Model.FolderRoots[0].LoadingTask = new TaskCompletionSource().Task;
        await scene.Shell.SetFileClipboardAsync([scene.Target], isCut: false);
        var made = Path.Combine(scene.Work, "made.txt");
        scene.Dialogs.Prompt = (title, _) => title == "名前の変更" ? "renamed.txt" : "made.txt";

        _ = scene.Model.PasteIntoFolderAsync(scene.Folder);
        _ = scene.Model.PasteIntoFolderAsync(scene.Work);
        await Until(() => File.Exists(Path.Combine(scene.Work, "target - コピー.txt"))
            || Directory.GetFiles(scene.Work, "target*").Length == 2, cancellation);
        _ = scene.Model.DeletePathAsync(scene.Other);
        await Until(() => !File.Exists(scene.Other), cancellation);
        File.WriteAllText(scene.Other, "again");
        _ = scene.Model.DeletePathAsync(scene.Other);
        await Until(() => !File.Exists(scene.Other), cancellation);
        scene.Shell.Inject(FakeShellFileService.RenameOperation, ShellOperationOutcome.Failed);
        _ = scene.Model.RenamePathAsync(scene.Third);
        await Until(() => scene.Dialogs.Errors.Count == 1, cancellation);
        _ = scene.Model.CreateItemAsync(scene.Work, isFolder: false);
        await Until(() => scene.Model.Documents.Any(document => document.FilePath == made), cancellation);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EachPasteKeepsTheCopyThatWasLatestWhenItWasAccepted(bool secondIsCut) => Run(async scene =>
    {
        var hold = new TaskCompletionSource();
        scene.Shell.HoldClipboardPreparation = _ => hold.Task;
        var first = Directory.CreateDirectory(Path.Combine(scene.Work, "first")).FullName;
        var second = Directory.CreateDirectory(Path.Combine(scene.Work, "second")).FullName;

        Task[] running =
        [
            scene.Model.SetClipboardAsync(scene.Target, isCut: false),
            scene.Model.PasteIntoFolderAsync(first),
            scene.Model.SetClipboardAsync(scene.Other, secondIsCut),
            scene.Model.PasteIntoFolderAsync(second),
        ];
        hold.SetResult();
        await Task.WhenAll(running).WaitAsync(Limit, TestContext.Current.CancellationToken);

        Assert.Equal(["target.txt"], Directory.GetFiles(first).Select(Path.GetFileName));
        Assert.Equal(["other.txt"], Directory.GetFiles(second).Select(Path.GetFileName));
        Assert.Equal(!secondIsCut, File.Exists(scene.Other));
    });

    [Fact]
    public void APasteWhoseCopyFailsPastesNothing() => Run(async scene =>
    {
        await scene.Model.SetClipboardAsync(scene.Other, isCut: true);
        var hold = new TaskCompletionSource();
        scene.Shell.HoldClipboardPreparation = _ => hold.Task;
        scene.Shell.Inject(FakeShellFileService.SetClipboardOperation, ShellOperationOutcome.Failed);

        var copy = scene.Model.SetClipboardAsync(scene.Target, isCut: false);
        var paste = scene.Model.PasteIntoFolderAsync(scene.Folder);
        hold.SetResult();
        await Task.WhenAll(copy, paste).WaitAsync(Limit, TestContext.Current.CancellationToken);

        Assert.True(File.Exists(scene.Other));
        Assert.Empty(Directory.GetFiles(scene.Folder));
        Assert.Contains(scene.Dialogs.Errors, message => message.Contains("貼り付けをやめました", StringComparison.Ordinal));
    });

    [Fact]
    public void ACopiedPathTextIsNotOverwrittenByASlowerFileCopy() => Run(async scene =>
    {
        var hold = new TaskCompletionSource();
        scene.Shell.HoldClipboardPreparation = _ => hold.Task;

        var copy = scene.Model.SetClipboardAsync(scene.Target, isCut: false);
        await scene.Model.CopyPathTextAsync(scene.Other);
        hold.SetResult();
        await copy;

        Assert.Empty(scene.Shell.CallsOf(FakeShellFileService.SetClipboardOperation));
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ASlowFileCopyDoesNotOverwriteWhatWasCopiedLater(bool fromEditor) => Run(async scene =>
    {
        var hold = new TaskCompletionSource();
        scene.Shell.HoldClipboardPreparation = _ => hold.Task;
        var copy = scene.Model.SetClipboardAsync(scene.Target, isCut: false);
        var paste = scene.Model.PasteIntoFolderAsync(scene.Folder);

        scene.Shell.CopyOutside(fromEditor ? null : scene.Other);
        hold.SetResult();
        await Task.WhenAll(copy, paste).WaitAsync(Limit, TestContext.Current.CancellationToken);

        Assert.Empty(scene.Shell.CallsOf(FakeShellFileService.SetClipboardOperation));
        Assert.Equal(1, scene.Shell.DiscardedPreparations);
        Assert.Equal(["target.txt"], Directory.GetFiles(scene.Folder).Select(Path.GetFileName));
    });

    [Fact]
    public void AnEarlierTextCopyStillBeingWrittenDoesNotDefeatALaterFileCopy() => Run(async scene =>
    {
        var earlier = new TaskCompletionSource();
        var hold = new TaskCompletionSource();
        scene.Shell.HoldClipboardPreparation = _ => hold.Task;
        scene.Shell.ReadLatency = () => earlier.Task;
        var read = scene.Model.PasteIntoFolderAsync(scene.Folder);
        scene.Dialogs.TextCopied = () => scene.Shell.CopyOutside();
        var text = scene.Model.CopyPathTextAsync(scene.Third);
        var copy = scene.Model.SetClipboardAsync(scene.Other, isCut: false);

        earlier.SetResult();
        await Task.WhenAll(read, text);
        hold.SetResult();
        await copy.WaitAsync(Limit, TestContext.Current.CancellationToken);

        Assert.Equal([scene.Other], scene.Shell.Clipboard!.Paths);
    });

    [Fact]
    public void ACopySupersededInTheAppDiscardsWhatItPrepared() => Run(async scene =>
    {
        var hold = new TaskCompletionSource();
        scene.Shell.HoldClipboardPreparation = _ => hold.Task;

        var first = scene.Model.SetClipboardAsync(scene.Target, isCut: false);
        var second = scene.Model.SetClipboardAsync(scene.Other, isCut: false);
        hold.SetResult();
        await Task.WhenAll(first, second).WaitAsync(Limit, TestContext.Current.CancellationToken);

        Assert.Equal(1, scene.Shell.DiscardedPreparations);
        Assert.Equal([scene.Other], scene.Shell.Clipboard!.Paths);
    });

    [Fact]
    public void ClearingAfterAnEarlierMoveDoesNotDefeatALaterCopy() => Run(async scene =>
    {
        await scene.Model.SetClipboardAsync(scene.Target, isCut: true);
        var release = scene.Files.Close(scene.Folder);
        var paste = scene.Model.PasteIntoFolderAsync(scene.Folder);
        var hold = new TaskCompletionSource();
        scene.Shell.HoldClipboardPreparation = _ => hold.Task;
        var copy = scene.Model.SetClipboardAsync(scene.Other, isCut: false);

        release.SetResult();
        await paste;
        hold.SetResult();
        await copy.WaitAsync(Limit, TestContext.Current.CancellationToken);

        Assert.Equal([scene.Other], scene.Shell.Clipboard!.Paths);
    });

    [Fact]
    public void ASecondPasteOfChangedContentsIsAcceptedWhileReadingIsSlow() => Run(async scene =>
    {
        var read = new TaskCompletionSource();
        scene.Shell.ReadLatency = () => read.Task;
        scene.Shell.CopyOutside(scene.Target);
        var first = scene.Model.PasteIntoFolderAsync(scene.Folder);
        scene.Shell.CopyOutside(scene.Other);
        var second = scene.Model.PasteIntoFolderAsync(scene.Folder);

        read.SetResult();
        await Task.WhenAll(first, second).WaitAsync(Limit, TestContext.Current.CancellationToken);

        Assert.Equal(
            ["other.txt", "target.txt"],
            Directory.GetFiles(scene.Folder).Select(Path.GetFileName).Order());
    });

    [Fact]
    public void ASecondPasteOfAMovedFileAndADeleteOfTheFolderItWentIntoStop() => Run(async scene =>
    {
        var later = Directory.CreateDirectory(Path.Combine(scene.Work, "later")).FullName;
        await scene.Model.SetClipboardAsync(scene.Target, isCut: true);
        var release = scene.Files.Close(later);

        Task[] running =
        [
            scene.Model.PasteIntoFolderAsync(scene.Folder),
            scene.Model.PasteIntoFolderAsync(later),
            scene.Model.DeletePathAsync(scene.Folder),
        ];
        release.SetResult();
        await Task.WhenAll(running).WaitAsync(Limit, TestContext.Current.CancellationToken);

        Assert.Equal(2, scene.Dialogs.Errors.Count);
        Assert.All(scene.Dialogs.Errors, error => Assert.Contains("先の操作で場所か中身が変わったため中止しました", error, StringComparison.Ordinal));
        Assert.Empty(Directory.GetFileSystemEntries(later));
        Assert.True(File.Exists(Path.Combine(scene.Folder, Path.GetFileName(scene.Target))));
    });

    [Fact]
    public void TenThousandMovesAreAppliedWithoutAStall() => Run(async scene =>
    {
        var from = Path.Combine(scene.Work, "from");
        var to = Directory.CreateDirectory(Path.Combine(scene.Work, "to")).FullName;
        var sources = Enumerable.Range(0, 10_000).Select(index => Path.Combine(from, $"{index}.txt")).ToArray();
        Directory.CreateDirectory(from);
        foreach (var source in sources)
        {
            File.Create(source).Dispose();
        }

        scene.Model.Options.Settings.CaretPositions = Enumerable.Range(0, 200)
            .ToDictionary(index => Path.Combine(from, $"{index}.txt"), index => index);
        await scene.Shell.SetFileClipboardAsync(sources, isCut: true);
        var watch = new System.Diagnostics.Stopwatch();
        scene.Shell.TransferInstead = (moved, into) =>
        {
            var changes = moved.Select(path => new ShellTransfer(path, Path.Combine(into, Path.GetFileName(path))));
            var result = ShellOperationResult.Success([.. changes]);
            watch.Start();
            return result;
        };

        await scene.Model.PasteIntoFolderAsync(to);

        Assert.InRange(watch.ElapsedMilliseconds, 0, 900);
        Assert.Contains(Path.Combine(to, "199.txt"), scene.Model.Options.Settings.CaretPositions.Keys);
    });

    private sealed class SlowSource(string? version) : IUpdateSource
    {
        public TaskCompletionSource Reply { get; } = new();

        public TaskCompletionSource Download { get; } = new();

        public int Requests { get; private set; }

        public async Task<VelopackAssetFeed> GetReleaseFeed(
            IVelopackLogger logger, string? appId, string channel, Guid? stagingId = null, VelopackAsset? latestLocalRelease = null)
        {
            Requests++;
            await Reply.Task;
            return new VelopackAssetFeed
            {
                Assets = version is null
                    ? []
                    :
                    [
                        new VelopackAsset
                        {
                            PackageId = "Fumilume",
                            Version = SemanticVersion.Parse(version),
                            Type = VelopackAssetType.Full,
                            FileName = "Fumilume-full.nupkg",
                            SHA1 = new string('0', 40),
                            Size = 1,
                        },
                    ],
            };
        }

        public Task DownloadReleaseEntry(
            IVelopackLogger logger, VelopackAsset releaseEntry, string localFile, Action<int> progress, CancellationToken cancelToken = default)
            => Download.Task;
    }

    private sealed class UpdateScene(MainWindow window, SlowSource source, string packages)
    {
        public MainWindow Window { get; } = window;

        public SlowSource Source { get; } = source;

        public Task Check(bool manually) => Check(manually, TimeSpan.FromSeconds(30));

        public Task Check(bool manually, TimeSpan limit)
            => UpdateService.CheckAsync(
                Window,
                manually,
                _ => ManagerFails
                    ? throw new InvalidOperationException("no manager")
                    : new UpdateManager(Source, null, new TestVelopackLocator("Fumilume", "1.0.0", packages)),
                limit);

        public bool ManagerFails { get; set; }

        public Window[] Shown => [.. Window.OwnedWindows];

        public int UpdateScreens => Shown.Count(shown => shown is UpdateDialogWindow);
    }

    private void RunUpdate(string? version, Action<UpdateScene> scenario) => fixture.Run(() =>
    {
        using var storage = new TemporaryStorage();
        var window = new MainWindow(new AppSettings { CheckUpdatesOnStartup = false, RestoreSession = false });
        window.Show();
        Dispatcher.UIThread.RunJobs();
        window.ForwardingReceiver = null;
        scenario(new UpdateScene(window, new SlowSource(version), storage.Path));
        foreach (var document in ((MainWindowViewModel)window.DataContext!).Documents)
        {
            document.Text = string.Empty;
        }

        window.Close();
        Dispatcher.UIThread.RunJobs();
    });

    private static void PumpFor(int milliseconds)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (watch.ElapsedMilliseconds < milliseconds)
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(5);
        }
    }

    [Fact]
    public void TheAutomaticUpdateScreenWaitsForADialogOpenedDuringTheRequest() => RunUpdate("2.0.0", scene =>
    {
        var check = scene.Check(manually: false);
        var prompt = new EditorDialogService(scene.Window).PromptTextAsync("名前の入力", "a", "a");
        scene.Source.Reply.SetResult();
        PumpFor(200);

        Assert.Equal(0, scene.UpdateScreens);
        Assert.Single(scene.Shown).Close();
        PumpUntil(() => scene.UpdateScreens == 1);
        Assert.True(prompt.IsCompleted);
        Assert.Single(scene.Shown).Close();
        PumpUntil(() => check.IsCompleted);
        Assert.Equal(1, scene.Source.Requests);
    });

    [Fact]
    public void TheAutomaticUpdateScreenDoesNotComeBetweenTheCloseConfirmations() => RunUpdate("2.0.0", scene =>
    {
        var model = (MainWindowViewModel)scene.Window.DataContext!;
        model.Documents.Single().Text = "one";
        model.NewDocumentCommand.Execute(null);
        model.SelectedDocument!.Text = "two";
        var check = scene.Check(manually: false);
        var restart = scene.Window.PrepareForUpdateRestartAsync();
        scene.Source.Reply.SetResult();
        for (var question = 0; question < 2; question++)
        {
            PumpFor(150);
            Assert.Equal(0, scene.UpdateScreens);
            var buttons = Assert.Single(scene.Shown).GetVisualDescendants().OfType<Button>();
            buttons.Single(button => "保存しない".Equals(button.Content)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }

        PumpUntil(() => restart.IsCompleted && scene.UpdateScreens == 1);
        Assert.Single(scene.Shown).Close();
        PumpUntil(() => check.IsCompleted);
    });

    [Fact]
    public void ClosingTheWindowDuringTheAutomaticCheckDropsIt() => RunUpdate("2.0.0", scene =>
    {
        var check = scene.Check(manually: false);
        scene.Window.Close();
        Dispatcher.UIThread.RunJobs();
        scene.Source.Reply.SetResult();
        PumpUntil(() => check.IsCompleted);

        Assert.True(check.IsCompletedSuccessfully);
        Assert.Empty(scene.Shown);
    });

    [Theory]
    [InlineData(null, false)]
    [InlineData(null, true)]
    [InlineData("2.0.0", false)]
    [InlineData("2.0.0", true)]
    public void AManualCheckTakesOverTheAutomaticOne(string? version, bool afterReply) => RunUpdate(version, scene =>
    {
        var dialog = new EditorDialogService(scene.Window).PromptTextAsync("名前の入力", "a", "a");
        var automatic = scene.Check(manually: false);
        if (afterReply && version is not null)
        {
            scene.Source.Reply.SetResult();
            PumpFor(100);
        }

        var manual = scene.Check(manually: true);
        PumpUntil(() => scene.UpdateScreens == 1);
        scene.Source.Reply.TrySetResult();
        PumpFor(200);

        Assert.True(manual.IsCompleted);
        Assert.Equal(1, scene.UpdateScreens);
        var screen = scene.Shown.Single(shown => shown is UpdateDialogWindow);
        var state = ((UpdateDialogViewModel)screen.DataContext!).State;
        Assert.Equal(version is null ? UpdateState.UpToDate : UpdateState.Available, state);
        Assert.Equal(1, scene.Source.Requests);
        screen.Close();
        PumpUntil(() => automatic.IsCompleted);
        scene.Shown.Single().Close();
        PumpUntil(() => dialog.IsCompleted);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AManualCheckAskedAtTheAutomaticDeadlineShowsAResult(bool waitForExpiry) => RunUpdate(null, scene =>
    {
        var automatic = scene.Check(manually: false, TimeSpan.FromMilliseconds(300));
        Thread.Sleep(600);
        if (waitForExpiry)
        {
            PumpFor(100);
        }

        var manual = scene.Check(manually: true);
        PumpUntil(() => scene.UpdateScreens == 1);
        scene.Source.Reply.SetResult();
        var screen = (UpdateDialogViewModel)scene.Shown.Single().DataContext!;
        PumpUntil(() => screen.State == UpdateState.UpToDate);

        scene.Shown.Single().Close();
        PumpUntil(() => automatic.IsCompleted && manual.IsCompleted);
        Assert.Empty(scene.Shown);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AManualCheckAskedAsTheScreenClosesIsNotDropped(bool manualFirst) => RunUpdate("2.0.0", scene =>
    {
        var first = scene.Check(manualFirst);
        scene.Source.Reply.SetResult();
        PumpUntil(() => scene.UpdateScreens == 1);
        PumpFor(50);
        scene.Shown.Single().Close();
        var again = scene.Check(manually: true);
        PumpUntil(() => scene.UpdateScreens == 1 && scene.Source.Requests == 2);
        PumpFor(50);

        Assert.True(again.IsCompleted);
        Assert.Equal(1, scene.UpdateScreens);
        scene.Shown.Single().Close();
        PumpUntil(() => first.IsCompleted);
        Assert.Empty(scene.Shown);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AManualCheckDuringASlowCleanupIsAnnouncedAndRunsAfterIt(bool manualFirst) => RunUpdate("2.0.0", scene =>
    {
        var model = (MainWindowViewModel)scene.Window.DataContext!;
        SetDialogs(model, new ScriptedDialogs { Updates = scene.Check });
        var command = model.CheckForUpdatesCommand;
        var first = manualFirst ? command.ExecuteAsync(null) : scene.Check(manually: false);
        scene.Source.Reply.SetResult();
        PumpUntil(() => scene.UpdateScreens == 1);
        var screen = (UpdateDialogViewModel)scene.Shown.Single().DataContext!;
        PumpUntil(() => screen.State == UpdateState.Available);
        var download = screen.DownloadAndApplyAsync();
        PumpFor(100);
        scene.Shown.Single().Close();
        PumpFor(50);
        Assert.True(command.CanExecute(null));
        command.Execute(null);
        command.Execute(null);
        PumpFor(100);

        Assert.Equal(0, scene.UpdateScreens);
        Assert.Equal(1, scene.Source.Requests);
        Assert.Contains("更新を確認しています", model.StatusMessage);

        scene.Source.Download.SetCanceled();
        PumpUntil(() => scene.UpdateScreens == 1 && scene.Source.Requests == 2);
        PumpFor(50);
        Assert.Equal(1, scene.UpdateScreens);
        Assert.DoesNotContain("更新を確認しています", model.StatusMessage);
        scene.Shown.Single().Close();
        PumpUntil(() => first.IsCompleted);
        Assert.True(download.IsCompleted);
    });

    [Fact]
    public void AFailureAfterTheCleanupWithdrawsTheAnnouncement() => RunUpdate("2.0.0", scene =>
    {
        var model = (MainWindowViewModel)scene.Window.DataContext!;
        var first = scene.Check(manually: true);
        scene.Source.Reply.SetResult();
        PumpUntil(() => scene.UpdateScreens == 1);
        var screen = (UpdateDialogViewModel)scene.Shown.Single().DataContext!;
        PumpUntil(() => screen.State == UpdateState.Available);
        _ = screen.DownloadAndApplyAsync();
        PumpFor(100);
        scene.Shown.Single().Close();
        PumpFor(50);
        _ = scene.Check(manually: true);
        Assert.Contains("更新を確認しています", model.StatusMessage);
        scene.ManagerFails = true;
        scene.Source.Download.SetCanceled();
        PumpUntil(() => scene.Shown.Length == 1);

        Assert.Equal(0, scene.UpdateScreens);
        Assert.DoesNotContain("更新を確認しています", model.StatusMessage);
        scene.Shown.Single().Close();
        PumpUntil(() => first.IsCompleted);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ACancelledExitLeavesAWorkingUpdateScreen(bool manualFirst) => RunUpdate("2.0.0", scene =>
    {
        var model = (MainWindowViewModel)scene.Window.DataContext!;
        model.Documents.Single().Text = "draft";
        var first = scene.Check(manualFirst);
        scene.Source.Reply.SetResult();
        PumpUntil(() => scene.UpdateScreens == 1);
        var old = scene.Shown.Single();
        scene.Window.Close();
        PumpUntil(() => scene.Shown.Length == 2);
        scene.Shown.Single(shown => shown != old).GetVisualDescendants().OfType<Button>()
            .Single(button => "キャンセル".Equals(button.Content))
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        PumpUntil(() => scene.Shown.Length == 1);
        Assert.Same(old, scene.Shown.Single());
        var screen = (UpdateDialogViewModel)scene.Shown.Single().DataContext!;
        PumpUntil(() => screen.State == UpdateState.Available);
        var download = screen.DownloadAndApplyAsync();
        PumpFor(100);

        Assert.Equal(UpdateState.Downloading, screen.State);
        scene.Shown.Single().Close();
        scene.Source.Download.SetCanceled();
        PumpUntil(() => first.IsCompleted && download.IsCompleted);
    });

    [Fact]
    public void AStalledStopAndRestoreShareOneLimit() => fixture.Run(() =>
    {
        using var storage = new TemporaryStorage();
        var window = new MainWindow(new AppSettings { CheckUpdatesOnStartup = false, RestoreSession = true });
        window.Show();
        Dispatcher.UIThread.RunJobs();
        window.ForwardingReceiver = null;
        window.OpenBeforeCloseLimit = TimeSpan.FromMilliseconds(600);
        Initialization(window).SetValue(window.DataContext, new TaskCompletionSource().Task);
        window.StoppingForwarding = () => Task.Delay(500);
        var watch = System.Diagnostics.Stopwatch.StartNew();

        var restart = window.PrepareForUpdateRestartAsync();
        PumpUntil(() => restart.IsCompleted);

        Assert.InRange(watch.ElapsedMilliseconds, 500, 950);
        window.Close();
        Dispatcher.UIThread.RunJobs();
    });

    private static System.Reflection.FieldInfo Initialization(MainWindow window)
        => typeof(MainWindowViewModel).GetField(
            "_initialization", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;

    private const int CloseTableStride = 97;

    [Fact]
    public void NothingChangesBetweenTheRestartConfirmationAndTheExit() => fixture.Run(() =>
    {
        using var storage = new TemporaryStorage();
        var outside = Path.Combine(storage.Path, "outside.txt");
        var forwarded = Path.Combine(storage.Path, "forwarded.txt");
        File.WriteAllText(outside, "before");
        File.WriteAllText(forwarded, "forwarded");
        var window = new MainWindow(new AppSettings { CheckUpdatesOnStartup = false, RestoreSession = true });
        var model = (MainWindowViewModel)window.DataContext!;
        window.Show();
        Dispatcher.UIThread.RunJobs();
        window.ForwardingReceiver = null;
        var opened = model.OpenPathsAsync([outside]);
        PumpUntil(() => opened.IsCompleted);
        var document = model.SelectedDocument!;
        window.FindControl<TextEditor>("Editor")!.TextArea.Focus();
        var restart = window.PrepareForUpdateRestartAsync();
        PumpUntil(() => restart.IsCompleted);
        Assert.True(restart.Result);
        var tabs = model.Tabs.Count;

        var droppedFile = Path.Combine(storage.Path, "dropped.txt");
        File.WriteAllText(droppedFile, "dropped file");
        using var files = new DataTransfer();
        var item = window.StorageProvider.TryGetFileFromPathAsync(new Uri(droppedFile)).GetAwaiter().GetResult();
        files.Add(DataTransferItem.CreateFile(Assert.IsAssignableFrom<Avalonia.Platform.Storage.IStorageFile>(item)));
        var textArea = window.FindControl<TextEditor>("Editor")!.TextArea;

        void Act()
        {
            textArea.RaiseEvent(new DragEventArgs(DragDrop.DropEvent, files, textArea, default, KeyModifiers.None)
            {
                DragEffects = DragDropEffects.Copy,
            });
            window.KeyPressQwerty(PhysicalKey.N, RawInputModifiers.Control);
            window.KeyTextInput("typed");
            window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            window.KeyPressQwerty(PhysicalKey.Delete, RawInputModifiers.None);
            var data = new DataTransfer();
            data.Add(DataTransferItem.CreateText("dropped"));
            window.DragDrop(new Point(300, 300), RawDragEventType.Drop, data, DragDropEffects.Copy);
            Dispatcher.UIThread.RunJobs();
        }

        File.WriteAllText(outside, "after");
        window.ReceiveForwardedArguments([forwarded]);
        Act();
        PumpFor(1500);

        Assert.Equal(tabs, model.Tabs.Count);
        Assert.Equal("before", document.Text);
        Assert.False(window.IsEnabled);

        window.AbandonUpdateRestart();
        PumpUntil(() => model.Documents.Any(opening => opening.FilePath == forwarded));
        Assert.True(window.IsEnabled);
        PumpFor(200);
        Assert.DoesNotContain(model.Documents, opening => opening.FilePath == droppedFile);
        var count = model.Tabs.Count;
        window.KeyPressQwerty(PhysicalKey.N, RawInputModifiers.Control);
        Dispatcher.UIThread.RunJobs();
        window.KeyTextInput("typed");
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(count + 1, model.Tabs.Count);
        Assert.Equal("typed", model.SelectedDocument!.Text);
        model.SelectedDocument!.Text = string.Empty;
        window.Close();
        Dispatcher.UIThread.RunJobs();
    });

    [Fact]
    public void AnUpdaterThatReturnsWithoutEndingTheProcessGivesTheInputBack() => fixture.Run(() =>
    {
        var abandoned = 0;
        var process = new UpdateService.SessionSavingUpdateProcess(
            new ReturningProcess(), () => Task.FromResult(true), () => abandoned++);
        var applying = Task.Run(
            () =>
            {
                process.StartProcess("update", ["apply"], "", false);
                process.Exit(0);
            });

        PumpUntil(() => applying.IsCompleted);

        Assert.True(applying.IsCompletedSuccessfully);
        Assert.Equal(1, abandoned);
    });

    private sealed class ReturningProcess : IProcessImpl
    {
        public string GetCurrentProcessPath() => "";

        public uint GetCurrentProcessId() => 1;

        public void StartProcess(string exePath, IEnumerable<string> args, string workDir, bool showWindow)
        {
        }

        public void Exit(int exitCode)
        {
        }
    }

    private enum Happening
    {
        Typing,
        ExternalChange,
        ExternalDelete,
        NewTab,
        SecondClose,
        UpdateRestart,
        Logoff,
        ToggleRestore,
    }

    [Fact]
    public void NothingIsLostWhateverHappensWhileClosing()
    {
        var index = 0;
        var failures = new List<string>();
        foreach (var update in new[] { false, true })
        foreach (var restore in new[] { false, true })
        foreach (var restoring in new[] { false, true })
        foreach (var secondEdited in new[] { false, true })
        foreach (var moment in new[] { 0, 1, 2 })
        foreach (var happening in Enum.GetValues<Happening>())
        foreach (var answer in Enum.GetValues<UnsavedDocumentDecision>())
        {
            if (index++ % CloseTableStride != 0)
            {
                continue;
            }

            var name = $"update={update} restore={restore} restoring={restoring} b={secondEdited} at={moment} {happening} {answer}";
            if (CloseOnce(update, restore, restoring, secondEdited, moment, happening, answer) is { } lost)
            {
                failures.Add($"{name}: {lost}");
            }
        }

        Assert.True(failures.Count == 0, $"{failures.Count}\n{string.Join('\n', failures.Take(15))}");
    }

    private string? CloseOnce(
        bool update, bool restore, bool restoring, bool secondEdited, int moment, Happening happening, UnsavedDocumentDecision answer)
    {
        string? lost = null;
        fixture.Run(() =>
        {
            using var storage = new TemporaryStorage();
            var first = Path.Combine(storage.Path, "a.txt");
            var second = Path.Combine(storage.Path, "b.txt");
            File.WriteAllText(first, "a");
            File.WriteAllText(second, "b");
            var window = new MainWindow(new AppSettings
            {
                CheckUpdatesOnStartup = false, RestoreSession = restore, ConfirmOnExit = false,
            });
            var model = (MainWindowViewModel)window.DataContext!;
            var discarded = new HashSet<(object, bool)>();
            var questions = 0;
            var happened = false;
            var closed = false;
            Task noticed = Task.CompletedTask;
            Task<bool>? restart = null;
            var dialogs = new ScriptedDialogs();
            SetDialogs(model, dialogs);
            window.Show();
            Dispatcher.UIThread.RunJobs();
            window.ForwardingReceiver = null;
            window.OpenBeforeCloseLimit = TimeSpan.FromMilliseconds(1);
            var opened = model.OpenPathsAsync([first, second]);
            PumpUntil(() => opened.IsCompleted);
            var a = model.Documents.Single(document => document.FilePath == first);
            var b = model.Documents.Single(document => document.FilePath == second);
            a.EditorDocument.Insert(0, "x");
            if (secondEdited)
            {
                b.EditorDocument.Insert(0, "y");
            }

            if (restoring)
            {
                Initialization(window).SetValue(model, new TaskCompletionSource().Task);
            }

            void Happen()
            {
                if (happened)
                {
                    return;
                }

                happened = true;
                switch (happening)
                {
                    case Happening.Typing:
                        a.EditorDocument.Insert(0, "z");
                        break;
                    case Happening.ExternalChange:
                        File.WriteAllText(first, "changed outside");
                        noticed = model.ProcessExternalFileChangeAsync(first);
                        break;
                    case Happening.ExternalDelete:
                        File.Delete(first);
                        noticed = model.ProcessExternalFileChangeAsync(first);
                        break;
                    case Happening.NewTab:
                        model.NewDocumentCommand.Execute(null);
                        model.SelectedDocument!.Text = "new";
                        break;
                    case Happening.SecondClose:
                        window.Close();
                        break;
                    case Happening.UpdateRestart:
                        _ = window.PrepareForUpdateRestartAsync();
                        break;
                    case Happening.Logoff:
                        model.PersistSessionStateForShutdown();
                        break;
                    case Happening.ToggleRestore:
                        model.Options.RestoreSession = !model.Options.RestoreSession;
                        break;
                }

                PumpUntil(() => noticed.IsCompleted);
            }

            dialogs.Unsaved = name =>
            {
                var document = model.Documents.First(candidate => candidate.DisplayName == name);
                var shown = (document.EditorDocument.Version, document.IsMissingOnDisk);
                if (questions++ == moment)
                {
                    Happen();
                }

                if (answer == UnsavedDocumentDecision.Discard)
                {
                    discarded.Add(shown);
                }

                return Task.FromResult(answer);
            };
            window.StoppingForwarding = () =>
            {
                if (moment == 2)
                {
                    Happen();
                }

                return Task.CompletedTask;
            };

            void Judge()
            {
                var session = model.Options.RestoreSession ? SessionStateService.LoadWithStatus().State.Tabs : [];
                foreach (var document in model.Documents)
                {
                    var onDisk = !document.IsModified
                        && (document.FilePath is { } path
                            ? File.Exists(path) && File.ReadAllText(path) == document.Text
                            : document.Text.Length == 0);
                    var stored = session.Any(tab => tab.FilePath == document.FilePath && tab.Text == document.Text);
                    if (!onDisk && !stored && !discarded.Contains((document.EditorDocument.Version, document.IsMissingOnDisk)))
                    {
                        lost = $"{document.DisplayName} '{document.Text}'";
                    }
                }
            }

            window.Closed += (_, _) =>
            {
                closed = true;
                Judge();
            };
            if (update)
            {
                restart = window.PrepareForUpdateRestartAsync();
                PumpUntil(() => restart.IsCompleted);
                if (restart.Result)
                {
                    Judge();
                }
            }
            else
            {
                window.Close();
                PumpFor(20);
            }

            if (!closed)
            {
                window.StoppingForwarding = null;
                dialogs.Unsaved = null;
                dialogs.Decision = UnsavedDocumentDecision.Discard;
                closed = true;
                var judged = lost;
                window.Close();
                PumpFor(20);
                lost = judged;
            }
        });
        return lost;
    }

    [Fact]
    public void AFileDeletedWhileAnotherIsBeingConfirmedIsAskedAboutToo() => fixture.Run(() =>
    {
        using var storage = new TemporaryStorage();
        var first = Path.Combine(storage.Path, "a.txt");
        var second = Path.Combine(storage.Path, "b.txt");
        File.WriteAllText(first, "a");
        File.WriteAllText(second, "b");
        var window = new MainWindow(new AppSettings { CheckUpdatesOnStartup = false, RestoreSession = false });
        var viewModel = (MainWindowViewModel)window.DataContext!;
        var asked = new List<string>();
        var answer = new TaskCompletionSource<UnsavedDocumentDecision>();
        var dialogs = new ScriptedDialogs
        {
            Unsaved = name =>
            {
                asked.Add(name);
                return asked.Count == 1 ? answer.Task : Task.FromResult(UnsavedDocumentDecision.Cancel);
            },
        };
        SetDialogs(viewModel, dialogs);
        window.Show();
        Dispatcher.UIThread.RunJobs();
        window.ForwardingReceiver = null;
        var opened = viewModel.OpenPathsAsync([first, second]);
        PumpUntil(() => opened.IsCompleted);
        viewModel.Documents.Single(document => document.FilePath == first).EditorDocument.Insert(0, "x");

        var restart = window.PrepareForUpdateRestartAsync();
        Dispatcher.UIThread.RunJobs();
        File.Delete(second);
        var noticed = viewModel.ProcessExternalFileChangeAsync(second);
        PumpUntil(() => noticed.IsCompleted);
        answer.SetResult(UnsavedDocumentDecision.Discard);
        PumpUntil(() => restart.IsCompleted);

        Assert.False(restart.Result);
        Assert.Contains(asked, name => name.Contains("b.txt", StringComparison.Ordinal));
        dialogs.Unsaved = _ => Task.FromResult(UnsavedDocumentDecision.Discard);
        window.Close();
        Dispatcher.UIThread.RunJobs();
    });

    [Fact]
    public void ClosingWithSessionRestoreWaitsOnlyOnce() => fixture.Run(() =>
    {
        using var storage = new TemporaryStorage();
        var window = new MainWindow(new AppSettings { CheckUpdatesOnStartup = false, RestoreSession = true });
        var viewModel = (MainWindowViewModel)window.DataContext!;
        window.Show();
        Dispatcher.UIThread.RunJobs();
        window.ForwardingReceiver = null;
        var document = viewModel.Documents.Single();
        var stops = 0;
        window.StoppingForwarding = () =>
        {
            if (stops++ == 0)
            {
                document.EditorDocument.Insert(0, "typed");
            }

            return Task.CompletedTask;
        };

        var restart = window.PrepareForUpdateRestartAsync();
        PumpUntil(() => restart.IsCompleted);

        Assert.True(restart.Result);
        Assert.Equal(1, stops);
        window.Close();
        Dispatcher.UIThread.RunJobs();
    });

    [Fact]
    public void SavingOtherDocumentsKeepsTheSelectedTab() => Run(async scene =>
    {
        await scene.Model.OpenPathsAsync([scene.Target, scene.Other, scene.Third]);
        var documents = scene.Model.Documents.ToDictionary(document => document.FilePath!);
        documents[scene.Target].EditorDocument.Insert(0, "x");
        documents[scene.Other].EditorDocument.Insert(0, "x");
        scene.Model.SelectedTab = documents[scene.Third];

        await scene.Model.SaveAllCommand.ExecuteAsync(null);

        Assert.Same(documents[scene.Third], scene.Model.SelectedTab);
        documents[scene.Target].EditorDocument.Insert(0, "y");
        scene.Dialogs.Decision = UnsavedDocumentDecision.Save;
        await scene.Model.CloseTabCommand.ExecuteAsync(documents[scene.Target]);

        Assert.DoesNotContain(documents[scene.Target], scene.Model.Tabs);
        Assert.Same(documents[scene.Third], scene.Model.SelectedTab);
    });

    [Fact]
    public void ASecondPickerIsNotOpenedWhileOneIsShown() => Run(async scene =>
    {
        await scene.Model.OpenPathsAsync([scene.Target]);
        var pick = new TaskCompletionSource<string?>();
        scene.Dialogs.Picking = pick.Task;

        var first = scene.Model.SaveAsCommand.ExecuteAsync(null);
        var second = scene.Model.SaveAsCommand.ExecuteAsync(null);
        var firstOpen = scene.Model.OpenCommand.ExecuteAsync(null);
        var secondOpen = scene.Model.OpenCommand.ExecuteAsync(null);

        Assert.Equal(1, scene.Dialogs.SavePicks);
        Assert.Equal(1, scene.Dialogs.OpenPicks);
        pick.SetResult(null);
        await Task.WhenAll(first, second, firstOpen, secondOpen);
    });

    [Theory]
    [InlineData(DocumentEncoding.Utf8, "\n")]
    [InlineData(DocumentEncoding.Utf8Bom, "\r\n")]
    [InlineData(DocumentEncoding.ShiftJis, "\r\n")]
    public void ARestoredEditThatWasAlreadyWrittenComesBackSaved(DocumentEncoding encoding, string newLine)
        => Run(async scene =>
        {
            await scene.Model.OpenPathsAsync([scene.Target]);
            var document = scene.Model.Documents.Single();
            var content = new TextDocumentContent($"保存した本文{newLine}二行目", encoding, newLine);
            await new DocumentFileService().WriteAsync(scene.Target, content);
            document.RestoreUnsaved(scene.Target, content);
            document.SetRestoredDiskStamp(new DiskStamp(1, 1), "1:00");

            await scene.Model.ProcessExternalFileChangeAsync(scene.Target);

            Assert.False(document.IsModified);
            Assert.Equal(0, scene.Dialogs.Confirms);
        });

    [Fact]
    public void AFileCopiedAfterAnOutsideCopyWinsOverATextCopyStillRetrying() => Run(async scene =>
    {
        var text = new TaskCompletionSource();
        scene.Dialogs.HoldText = text.Task;
        scene.Dialogs.TextCopied = () => scene.Shell.CopyOutside();
        var first = scene.Model.CopyPathTextAsync(scene.Other);
        scene.Shell.CopyOutside(scene.Third);

        var second = scene.Model.SetClipboardAsync(scene.Target, isCut: false);
        text.SetResult();
        await first;
        await second.WaitAsync(Limit, TestContext.Current.CancellationToken);

        Assert.Equal([scene.Target], scene.Shell.Clipboard?.Paths);
    });

    [Fact]
    public void SavingOpeningAndClosingInsideTheOperatedFoldersLosesNoText()
    {
        for (var seed = 0; seed < RandomSeeds; seed++)
        {
            var random = new Random(seed);
            Run(async scene =>
            {
                var cancellation = TestContext.Current.CancellationToken;
                var sources = Enumerable.Range(0, 4).Select(index => Path.Combine(scene.Folder, $"doc{index}.txt")).ToArray();
                foreach (var source in sources)
                {
                    File.WriteAllText(source, "seed " + Path.GetFileName(source));
                }

                var moved = Directory.CreateDirectory(Path.Combine(scene.Work, "moved")).FullName;
                await scene.Model.OpenPathsAsync(sources);
                var documents = scene.Model.Documents.Where(document => sources.Contains(document.FilePath)).ToArray();
                var latest = documents.ToDictionary(document => document, document => document.Text);
                var renames = 0;
                scene.Dialogs.Prompt = (_, _) => $"renamed{renames++}";
                scene.Shell.Latency = () => Task.Delay(random.Next(1, 4), cancellation);
                var running = new List<Task>();
                var saves = new List<Task>();
                var trail = new List<string>();
                for (var step = 0; step < 14; step++)
                {
                    var document = documents[random.Next(documents.Length)];
                    var kind = random.Next(8);
                    trail.Add($"{kind}:{document.DisplayName}");
                    var folder = Path.GetDirectoryName(document.FilePath!)!;
                    switch (kind)
                    {
                        case 0:
                            running.Add(scene.Model.RenamePathAsync(folder == scene.Work ? document.FilePath! : folder));
                            break;
                        case 1:
                            running.Add(scene.Model.RenamePathAsync(document.FilePath!));
                            break;
                        case 2:
                            await scene.Shell.SetFileClipboardAsync([document.FilePath!], isCut: true);
                            running.Add(scene.Model.PasteIntoFolderAsync(moved));
                            break;
                        case 3:
                            running.Add(scene.Model.DeletePathAsync(document.FilePath!));
                            break;
                        case 4:
                        case 5:
                            if (scene.Model.Tabs.Contains(document))
                            {
                                document.Text = latest[document] = $"edit {step} of {Array.IndexOf(documents, document)}";
                                scene.Model.SelectedTab = document;
                                saves.Add(scene.Model.SaveCommand.ExecuteAsync(null));
                            }

                            break;
                        case 6:
                            saves.Add(scene.Model.OpenPathsAsync([document.FilePath!]));
                            break;
                        default:
                            saves.Add(scene.Model.CanCloseAsync());
                            break;
                    }

                    if (random.Next(2) == 0)
                    {
                        await Task.Delay(random.Next(4), cancellation);
                    }
                }

                await Task.WhenAll(running.Concat(saves)).WaitAsync(Limit, cancellation);

                var disk = Directory.GetFiles(Path.GetDirectoryName(scene.Work)!, "*", SearchOption.AllDirectories)
                    .Select(File.ReadAllText)
                    .ToHashSet(StringComparer.Ordinal);
                var held = scene.Model.Documents.Select(document => document.Text).ToHashSet(StringComparer.Ordinal);
                foreach (var document in documents)
                {
                    var text = latest[document];
                    Assert.True(
                        disk.Contains(text) || held.Contains(text),
                        $"seed {seed}: {text} was lost\n{string.Join('\n', trail)}");
                    if (scene.Model.Tabs.Contains(document) && !document.IsModified)
                    {
                        Assert.Equal(text, File.ReadAllText(document.FilePath!));
                    }
                }
            });
        }
    }

    [Fact]
    public void RandomShellOperationsEndInTheSameTreeAsRunningThemInOrder()
    {
        for (var seed = 0; seed < RandomSeeds; seed++)
        {
            var random = new Random(seed);
            Run(async scene =>
            {
                var cancellation = TestContext.Current.CancellationToken;
                Directory.CreateDirectory(Path.Combine(scene.Folder, "inner"));
                File.WriteAllText(Path.Combine(scene.Folder, "nested.txt"), "nested");
                File.WriteAllText(Path.Combine(scene.Folder, "inner", "deep.txt"), "deep");
                var model = new ModelTree(scene.Work);
                var first = new TaskCompletionSource();
                var started = false;
                var created = 0;
                scene.Dialogs.Pause = async () =>
                {
                    if (!started)
                    {
                        started = true;
                        await first.Task;
                    }

                    await Task.Delay(random.Next(2), cancellation);
                };
                scene.Dialogs.Prompt = (title, initial) => title == "名前の変更" ? "r" + initial : $"made{created++}.txt";
                scene.Shell.HoldClipboardPreparation = _ => Task.Delay(random.Next(3), cancellation);
                scene.Dialogs.TextCopied = () => scene.Shell.CopyOutside();
                Func<Task> latency = () => random.Next(4) == 0 ? Task.Delay(1, cancellation) : Task.CompletedTask;
                scene.Shell.Latency = latency;
                scene.Files.Latency = latency;
                if (seed % 2 == 0)
                {
                    scene.Shell.ReadLatency = () => Task.Delay(random.Next(3), cancellation);
                }

                var blocker = Path.Combine(scene.Work, "blocker");
                Directory.CreateDirectory(blocker);
                model.Directories.Add(blocker);
                var files = model.Files.Keys.Order(StringComparer.Ordinal).ToArray();
                var directories = model.Directories.Where(path => path != scene.Work).Order(StringComparer.Ordinal).ToArray();
                var items = files.Concat(directories).ToArray();
                var folders = directories.Append(scene.Work).ToArray();
                var extra = new Random(seed + 10_000);
                var outside = Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(scene.Work)!, "outside")).FullName;
                var unrelated = Path.Combine(outside, "unrelated.txt");
                File.WriteAllText(unrelated, "unrelated");
                await scene.Model.OpenPathsAsync([unrelated]);
                var aside = scene.Model.Documents.Single(document => document.FilePath == unrelated);
                var written = "unrelated";
                var running = new List<Task> { scene.Model.RenamePathAsync(blocker) };
                model.Rename(model.Refer(blocker));
                var accepted = new HashSet<string> { "0" + blocker };
                var copies = 0;
                ModelCopy? latest = null;
                Task latestCopy = Task.CompletedTask;
                var trail = new List<string>();
                for (var step = 0; step < 12; step++)
                {
                    var item = items[random.Next(items.Length)];
                    var folder = folders[random.Next(folders.Length)];
                    var kind = random.Next(8);
                    trail.Add($"{kind}:{Path.GetRelativePath(scene.Work, item)}>{Path.GetRelativePath(scene.Work, folder)}");
                    switch (kind)
                    {
                        case 0:
                            if (accepted.Add("0" + item))
                            {
                                model.Rename(model.Refer(item));
                            }

                            running.Add(scene.Model.RenamePathAsync(item));
                            break;
                        case 1:
                            if (accepted.Add("1" + item))
                            {
                                model.Delete(model.Refer(item));
                            }

                            running.Add(scene.Model.DeletePathAsync(item));
                            break;
                        case 2:
                        case 3:
                            copies++;
                            latest = new ModelCopy(item, kind == 3);
                            latestCopy = scene.Model.SetClipboardAsync(item, kind == 3);
                            running.Add(latestCopy);
                            break;
                        case 4:
                            var content = !latestCopy.IsCompleted
                                ? latest
                                : scene.Shell.Clipboard is { } held
                                    ? new ModelCopy(held.Paths[0], held.IsCut)
                                    : null;
                            if (content is not null && accepted.Add($"4{folder}\n{copies}{content}"))
                            {
                                model.Paste(model.Refer(folder, guardsContent: false), model.Refer(content.Path), content.IsCut);
                            }

                            running.Add(scene.Model.PasteIntoFolderAsync(folder));
                            break;
                        case 5:
                            if (accepted.Add("5" + folder))
                            {
                                model.Create(model.Refer(folder, guardsContent: false));
                            }

                            running.Add(scene.Model.CreateItemAsync(folder, isFolder: false));
                            break;
                        case 7:
                            await Until(() => ClipboardTurn(scene.Model).IsCompleted, cancellation);
                            copies++;
                            latest = null;
                            latestCopy = Task.CompletedTask;
                            scene.Shell.CopyOutside(item, random.Next(2) == 0);
                            break;
                        default:
                            copies++;
                            latest = null;
                            latestCopy = scene.Model.CopyPathTextAsync(item);
                            await latestCopy.WaitAsync(Limit, cancellation);
                            break;
                    }

                    switch (extra.Next(6))
                    {
                        case 0:
                            aside.Text = written = $"unrelated {step}";
                            scene.Model.SelectedTab = aside;
                            await scene.Model.SaveCommand.ExecuteAsync(null).WaitAsync(Limit, cancellation);
                            break;
                        case 1:
                            scene.Model.SelectedTab = aside;
                            await scene.Model.ReloadCommand.ExecuteAsync(null).WaitAsync(Limit, cancellation);
                            break;
                        case 2:
                            var opened = Path.Combine(outside, $"opened{step}.txt");
                            File.WriteAllText(opened, "opened");
                            await scene.Model.OpenPathsAsync([opened]).WaitAsync(Limit, cancellation);
                            break;
                        case 3:
                            await scene.Model.CanCloseAsync().WaitAsync(Limit, cancellation);
                            break;
                    }

                    if (random.Next(3) == 0)
                    {
                        await Task.Delay(random.Next(3), cancellation);
                    }
                }

                first.SetResult();
                await Task.WhenAll(running).WaitAsync(Limit, cancellation);
                model.Run();
                Assert.Equal(written, File.ReadAllText(unrelated));

                var actual = Directory.GetFileSystemEntries(scene.Work, "*", SearchOption.AllDirectories)
                    .Select(path => Describe(scene.Work, path, File.Exists(path) ? File.ReadAllText(path) : null))
                    .Order(StringComparer.Ordinal);
                var expected = model.Files.Select(file => Describe(scene.Work, file.Key, file.Value))
                    .Concat(model.Directories.Select(path => Describe(scene.Work, path, null)))
                    .Order(StringComparer.Ordinal);
                Assert.True(
                    expected.SequenceEqual(actual),
                    $"seed {seed}\n{string.Join('\n', trail)}\nexpected {string.Join(',', expected)}\nactual {string.Join(',', actual)}");
            });
        }
    }

    private static Task ClipboardTurn(MainWindowViewModel viewModel)
        => (Task)typeof(MainWindowViewModel)
            .GetField("_clipboardTurn", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .GetValue(viewModel)!;

    private const int RandomSeeds = 40;

    private static string Describe(string root, string path, string? content)
        => $"{Path.GetRelativePath(root, path)}={content ?? "<dir>"}";

    private static async Task Until(Func<bool> done, CancellationToken cancellation)
    {
        for (var attempt = 0; attempt < 500 && !done(); attempt++)
        {
            await Task.Delay(10, cancellation);
        }

        Assert.True(done());
    }

    private static void PumpUntil(Func<bool> done)
    {
        for (var attempt = 0; attempt < 500 && !done(); attempt++)
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(10);
        }

        Assert.True(done());
    }

    private static void SetDialogs(MainWindowViewModel viewModel, IEditorDialogService dialogs)
        => typeof(MainWindowViewModel)
            .GetField("_dialogs", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .SetValue(viewModel, dialogs);

    [Fact]
    public void DialogsOfOneWindowAreShownOneAtATime() => fixture.Run(() =>
    {
        using var storage = new TemporaryStorage();
        var owner = new Window();
        owner.Show();
        var dialogs = new EditorDialogService(owner);

        var first = dialogs.PromptTextAsync("一枚目", "a", "a");
        var second = dialogs.PromptTextAsync("二枚目", "b", "b");
        var third = dialogs.ConfirmAsync("三枚目", "c");
        Dispatcher.UIThread.RunJobs();

        var shown = Assert.Single(owner.OwnedWindows);
        Assert.Equal("一枚目", shown.Title);
        shown.Close();
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("二枚目", Assert.Single(owner.OwnedWindows).Title);

        owner.Close();
        Dispatcher.UIThread.RunJobs();
        Assert.True(first.IsCompleted);
        Assert.True(second.IsCompleted);
        Assert.True(third.IsCompleted);
        Assert.False(third.Result);
    });

    [Fact]
    public void TextTypedAfterTheCloseConfirmationIsAskedAboutAgain() => fixture.Run(() =>
    {
        using var storage = new TemporaryStorage();
        var window = new MainWindow(new AppSettings { CheckUpdatesOnStartup = false, RestoreSession = false });
        var viewModel = (MainWindowViewModel)window.DataContext!;
        var dialogs = new ScriptedDialogs { Decision = UnsavedDocumentDecision.Discard };
        typeof(MainWindowViewModel)
            .GetField("_dialogs", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .SetValue(viewModel, dialogs);
        window.Show();
        Dispatcher.UIThread.RunJobs();
        window.ForwardingReceiver = null;
        var document = viewModel.Documents.Single();
        document.EditorDocument.Insert(0, "before");
        var typed = false;
        window.StoppingForwarding = () =>
        {
            if (!typed)
            {
                typed = true;
                document.EditorDocument.Insert(0, "after");
            }

            return Task.CompletedTask;
        };

        var restart = window.PrepareForUpdateRestartAsync();
        Dispatcher.UIThread.RunJobs();

        Assert.True(restart.IsCompleted);
        Assert.True(restart.Result);
        Assert.Equal(2, dialogs.UnsavedQuestions);
        window.Close();
        Dispatcher.UIThread.RunJobs();
    });

    private sealed class ScriptedDialogs : IEditorDialogService
    {
        public List<string> Errors { get; } = [];
        public Task HoldErrors { get; set; } = Task.CompletedTask;
        public Func<Task> Pause { get; set; } = () => Task.CompletedTask;
        public Func<string, string, string?> Prompt { get; set; } = (_, _) => null;
        public UnsavedDocumentDecision Decision { get; set; } = UnsavedDocumentDecision.Cancel;
        public Func<string, Task<UnsavedDocumentDecision>>? Unsaved { get; set; }
        public Task<string?> Picking { get; set; } = Task.FromResult<string?>(null);
        public int SavePicks { get; private set; }
        public int OpenPicks { get; private set; }
        public int Confirms { get; private set; }
        public int UnsavedQuestions { get; private set; }

        public async Task<IReadOnlyList<string>> PickOpenPathsAsync()
        {
            OpenPicks++;
            await Picking;
            return [];
        }

        public Task<string?> PickSavePathAsync(string suggestedFileName)
        {
            SavePicks++;
            return Picking;
        }

        public Task<UnsavedDocumentDecision> ConfirmUnsavedAsync(string documentName)
        {
            UnsavedQuestions++;
            return Unsaved?.Invoke(documentName) ?? Task.FromResult(Decision);
        }

        public async Task ShowErrorAsync(string title, string message)
        {
            Errors.Add(message);
            await HoldErrors;
        }

        public async Task<string?> PromptTextAsync(string title, string message, string initialText)
        {
            await Pause();
            return Prompt(title, initialText);
        }

        public async Task<bool> ConfirmAsync(string title, string message)
        {
            Confirms++;
            await Pause();
            return true;
        }

        public Task<int?> PickLineNumberAsync(int currentLine, int maximumLine) => Task.FromResult<int?>(null);
        public Task<GrepQuery?> PickGrepQueryAsync(GrepQuery initial) => Task.FromResult<GrepQuery?>(null);
        public Func<bool, Task> Updates { get; set; } = _ => Task.CompletedTask;
        public Task CheckForUpdatesAsync(bool manually) => Updates(manually);
        public Action? TextCopied { get; set; }
        public Task HoldText { get; set; } = Task.CompletedTask;

        public async Task CopyTextAsync(string text)
        {
            await HoldText;
            TextCopied?.Invoke();
        }
    }
}
