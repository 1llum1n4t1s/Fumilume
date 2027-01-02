using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Fumilume.Services;
using Fumilume.ViewModels;
using Fumilume.Views;
using VelopackUpdateDialog;

namespace Fumilume.Tests;

[Collection(HeadlessAppCollection.Name)]
public sealed class SystemShutdownTests(HeadlessAppFixture fixture)
{
    private const System.Reflection.BindingFlags Hidden =
        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;

    public static TheoryData<WindowCloseReason> SystemEndReasons()
    {
        var reasons = new TheoryData<WindowCloseReason> { WindowCloseReason.OSShutdown };
        if (OperatingSystem.IsWindows())
        {
            reasons.Add(WindowCloseReason.ApplicationShutdown);
        }

        return reasons;
    }

    [Theory]
    [MemberData(nameof(SystemEndReasons))]
    public void NothingToLoseLetsTheSystemEnd(WindowCloseReason reason) => fixture.Run(() =>
    {
        foreach (var restore in new[] { true, false })
        {
            using var scene = new Scene(restore);
            scene.EndSystem(reason);
            scene.PumpUntil(() => scene.Closed);
            Assert.Empty(scene.Blocks);
        }
    });

    [Theory]
    [MemberData(nameof(SystemEndReasons))]
    public void RestoringTabsKeepsUnsavedTextAndLetsTheSystemEnd(WindowCloseReason reason) => fixture.Run(() =>
    {
        using var scene = new Scene(restore: true);
        scene.Model.SelectedDocument!.Text = "kept";
        scene.EndSystem(reason);
        Assert.True(scene.Closed);
        Assert.Empty(scene.Blocks);
        Assert.Equal(["kept"], SessionStateService.Load().Tabs.Select(tab => tab.Text));
    });

    [Theory]
    [InlineData("保存")]
    [InlineData("保存しない")]
    [InlineData("キャンセル")]
    public void WithoutRestoringTabsUnsavedTextStopsTheSystemAndAsks(string answer) => fixture.Run(() =>
    {
        foreach (var reason in SystemEndReasons().Select(row => row.Data))
        {
            using var scene = new Scene(restore: false, confirmOnExit: true);
            var path = scene.OpenModified("saved-or-not");

            scene.EndSystem(reason);
            Assert.False(scene.Closed);
            var dialog = scene.Dialog();
            Assert.Equal("変更の保存", dialog.Title);
            Assert.Equal([true], scene.Blocks);

            scene.EndSystem(reason);
            Assert.False(scene.Closed);
            Assert.Same(dialog, Assert.Single(scene.Window.OwnedWindows));
            Assert.Equal([true], scene.Blocks);

            scene.Press(answer);
            var cancelled = answer == "キャンセル";
            scene.PumpUntil(() => scene.Window.OwnedWindows.Count == 0
                && (cancelled ? !scene.Window.IsClosingInProgress : scene.Closed));
            Assert.Equal(!cancelled, scene.Closed);
            Assert.Equal([true, false], scene.Blocks);
            Assert.Equal(answer == "保存" ? "saved-or-not" : "original", File.ReadAllText(path));
            Assert.Equal(cancelled, scene.Accepts());
            if (cancelled)
            {
                Assert.Equal("saved-or-not", scene.Model.SelectedDocument!.Text);
                scene.EndSystem(reason);
                Assert.Equal("変更の保存", scene.Dialog().Title);
                scene.Press("保存しない");
                scene.PumpUntil(() => scene.Closed);
            }
        }
    });

    [Theory]
    [InlineData("破棄して終了")]
    [InlineData("終了をやめる")]
    public void WithoutRestoringTabsUnshownTextStopsTheSystemAndAsks(string answer) => fixture.Run(() =>
    {
        foreach (var reason in SystemEndReasons().Select(row => row.Data))
        {
            using var scene = new Scene(restore: false, seed: "unseen");

            scene.EndSystem(reason);
            Assert.False(scene.Closed);
            var dialog = scene.Dialog();
            Assert.Equal([true], scene.Blocks);

            scene.EndSystem(reason);
            Assert.Same(dialog, Assert.Single(scene.Window.OwnedWindows));
            Assert.Equal(["unseen"], SessionStateService.Load().Tabs.Select(tab => tab.Text));

            scene.Press(answer);
            var discarded = answer == "破棄して終了";
            scene.PumpUntil(() => scene.Window.OwnedWindows.Count == 0
                && (discarded ? scene.Closed : !scene.Window.IsClosingInProgress));
            Assert.Equal(discarded, scene.Closed);
            Assert.Equal([true, false], scene.Blocks);
            Assert.Equal(discarded ? 0 : 1, SessionStateService.Load().Tabs.Count);
        }
    });

    [Fact]
    public void ASystemEndWhileTheExitQuestionIsShownDoesNotAskTwice() => fixture.Run(() =>
    {
        using var scene = new Scene(restore: false, confirmOnExit: true);
        scene.OpenModified("edited");
        scene.Window.Close();
        var dialog = scene.Dialog();

        scene.EndSystem(WindowCloseReason.OSShutdown);

        Assert.False(scene.Closed);
        Assert.Same(dialog, Assert.Single(scene.Window.OwnedWindows));
        Assert.Equal([true], scene.Blocks);
        dialog.Close();
        scene.PumpUntil(() => !scene.Window.IsClosingInProgress);
        Assert.Equal([true, false], scene.Blocks);
    });

    [Fact]
    public void ASystemEndDuringTheRestartConfirmationReachesTheWindow() => fixture.Run(() =>
    {
        using var scene = new Scene(restore: false);
        scene.OpenModified("unsaved");
        var restart = scene.Window.PrepareForUpdateRestartAsync();
        scene.Dialog();
        scene.ShowApplyingUpdateScreen();

        scene.EndSystem(WindowCloseReason.OSShutdown);

        Assert.False(scene.Closed);
        Assert.Equal([true], scene.Blocks);
        Assert.Single(scene.Dialogs);
        scene.Press("キャンセル");
        scene.PumpUntil(() => restart.IsCompleted);
        Assert.False(restart.Result);
        Assert.Equal([true, false], scene.Blocks);
        Assert.Equal("unsaved", scene.Model.SelectedDocument!.Text);
    });

    [Fact]
    public void ACommittedUpdateRestartIsNotStoppedBySystemEnd() => fixture.Run(() =>
    {
        using var scene = new Scene(restore: false);
        scene.OpenModified("discarded for the update");
        var restart = scene.Window.PrepareForUpdateRestartAsync();
        scene.Press("保存しない");
        scene.PumpUntil(() => restart.IsCompleted);
        Assert.True(restart.Result);
        scene.ShowApplyingUpdateScreen();

        scene.EndSystem(WindowCloseReason.OSShutdown);

        Assert.True(scene.Closed);
        Assert.Empty(scene.Blocks);
        Assert.Empty(SessionStateService.Load().Tabs);
    });

    [Fact]
    public void ASystemEndWhileTheUpdateIsAppliedKeepsUnsavedText() => fixture.Run(() =>
    {
        using var scene = new Scene(restore: true);
        scene.Model.SelectedDocument!.Text = "kept";
        scene.ShowApplyingUpdateScreen();

        scene.EndSystem(WindowCloseReason.OSShutdown);

        Assert.True(scene.Closed);
        Assert.Equal(["kept"], SessionStateService.Load().Tabs.Select(tab => tab.Text));
    });

    [Theory]
    [InlineData("保存しない")]
    [InlineData("保存")]
    [InlineData("キャンセル")]
    public void ATabAnsweredBeforeTheSystemEndQuestionIsNotAskedAgain(string answer) => fixture.Run(() =>
    {
        using var scene = new Scene(restore: false);
        var path = scene.OpenModified("edited");
        var document = scene.Model.SelectedDocument!;
        document.CloseTabCommand.Execute(null);
        var first = scene.Dialog();
        scene.EndSystem(WindowCloseReason.OSShutdown);
        Assert.Same(first, Assert.Single(scene.Dialogs));

        scene.Press(answer);
        scene.PumpUntil(() => scene.Closed || scene.Dialogs.Any(dialog => dialog != first));

        if (answer == "キャンセル")
        {
            Assert.False(scene.Closed);
            scene.Press("キャンセル");
            scene.PumpUntil(() => !scene.Window.IsClosingInProgress);
            Assert.Equal("edited", document.Text);
        }
        else
        {
            Assert.True(scene.Closed);
        }

        Assert.Equal(answer == "保存" ? "edited" : "original", File.ReadAllText(path));
    });

    [Fact]
    public void ASystemEndWhileTheSavePathIsChosenWaitsForTheSave() => fixture.Run(() =>
    {
        using var scene = new Scene(restore: false);
        var chosen = new TaskCompletionSource<string?>();
        var picking = false;
        typeof(MainWindowViewModel).GetField("_dialogs", Hidden)!.SetValue(scene.Model, new EditorDialogService(scene.Window)
        {
            ChooseSavePath = _ =>
            {
                picking = true;
                return chosen.Task;
            },
        });
        var document = scene.Model.SelectedDocument!;
        document.Text = "untitled";
        document.CloseTabCommand.Execute(null);
        scene.Dialog();
        scene.EndSystem(WindowCloseReason.OSShutdown);

        scene.Press("保存");
        scene.PumpUntil(() => picking || scene.Dialogs.Any());
        Assert.True(picking);
        Assert.Empty(scene.Dialogs);
        chosen.SetResult(scene.NewPath());
        scene.PumpUntil(() => scene.Closed || scene.Dialogs.Any());

        Assert.True(scene.Closed);
    });

    [Theory]
    [InlineData("保存しない")]
    [InlineData("保存")]
    public void ASaveThatDoesNotFinishIsAskedAboutAndEitherAnswerExits(string answer) => fixture.Run(() =>
    {
        using var scene = new Scene(restore: false);
        var path = scene.OpenModified("edited");
        scene.Model.SaveSettleLimit = TimeSpan.FromMilliseconds(100);
        scene.Model.SelectedDocument!.CloseTabCommand.Execute(null);
        var first = scene.Dialog();
        scene.EndSystem(WindowCloseReason.OSShutdown);
        scene.PumpUntil(() => scene.Model.Order.IsSeatFree);
        var files = MainWindowE2ETestHelper.HoldFiles(scene.Model);
        try
        {
            scene.Press("保存");
            scene.PumpUntil(() => scene.Dialogs.Any(dialog => dialog != first));
            Assert.Equal("変更の保存", scene.Dialog().Title);
            scene.Press(answer);
            if (answer == "保存しない")
            {
                scene.PumpUntil(() => scene.Closed);
                Assert.Equal("original", File.ReadAllText(path));
            }
        }
        finally
        {
            files.Dispose();
        }

        if (answer == "保存")
        {
            scene.PumpUntil(() => scene.Closed);
            Assert.Equal("edited", File.ReadAllText(path));
        }
    });

    [Theory]
    [InlineData(WindowCloseReason.OSShutdown)]
    [InlineData(WindowCloseReason.WindowClosing)]
    public void AnExitDuringSaveAllAsksAboutNoneOfItsDocuments(WindowCloseReason reason) => fixture.Run(() =>
    {
        using var scene = new Scene(restore: false);
        var chosen = new TaskCompletionSource<string?>();
        typeof(MainWindowViewModel).GetField("_dialogs", Hidden)!.SetValue(
            scene.Model, new EditorDialogService(scene.Window) { ChooseSavePath = _ => chosen.Task });
        scene.Model.SelectedDocument!.Text = "untitled";
        var path = scene.OpenModified("edited");
        scene.Model.SaveAllCommand.Execute(null);
        scene.EndSystem(reason);
        Assert.Empty(scene.Dialogs);

        var untitled = scene.NewPath();
        chosen.SetResult(untitled);
        scene.PumpUntil(() => scene.Closed || scene.Dialogs.Any());

        Assert.True(scene.Closed);
        Assert.Equal(("untitled", "edited"), (File.ReadAllText(untitled), File.ReadAllText(path)));
    });

    private sealed class Scene : IDisposable
    {
        private readonly TemporaryStorage _storage = new();
        private readonly SingleInstanceCoordinator _receiver;
        private readonly SingleInstanceCoordinator _sender;

        public Scene(bool restore, bool confirmOnExit = false, string? seed = null)
        {
            if (seed is not null)
            {
                Assert.True(SessionStateService.Save(new SessionState
                {
                    Tabs = [new SessionTabState { UntitledName = "無題 7", IsModified = true, Text = seed }],
                }));
            }

            var instance = "Fumilume.Tests." + Guid.NewGuid().ToString("N");
            _receiver = SingleInstanceCoordinator.Create(instance, _storage.Path);
            _sender = SingleInstanceCoordinator.Create(instance, _storage.Path);
            Window = new MainWindow(new AppSettings
            {
                CheckUpdatesOnStartup = false, RestoreSession = restore, ConfirmOnExit = confirmOnExit,
            });
            Window.Closed += (_, _) => Closed = true;
            Window.ForwardingReceiver = _receiver;
            Window.SystemShutdownBlocking = Blocks.Add;
            Window.Show();
            Dispatcher.UIThread.RunJobs();
        }

        public MainWindow Window { get; }

        public MainWindowViewModel Model => (MainWindowViewModel)Window.DataContext!;

        public bool Closed { get; private set; }

        public List<bool> Blocks { get; } = [];

        public string OpenModified(string text)
        {
            var path = NewPath();
            File.WriteAllText(path, "original");
            var open = Model.OpenForwardedPathsAsync([path]);
            PumpUntil(() => open.IsCompleted);
            Model.SelectedDocument!.Text = text;
            return path;
        }

        public void EndSystem(WindowCloseReason reason)
        {
            typeof(Avalonia.Controls.Window).GetMethod("CloseCore", Hidden)!.Invoke(Window, [reason, false, false]);
            Dispatcher.UIThread.RunJobs();
        }

        public IEnumerable<Window> Dialogs => Window.OwnedWindows.Where(window => window is not UpdateDialogWindow);

        public Window Dialog()
        {
            PumpUntil(() => Dialogs.Count() == 1);
            return Dialogs.Single();
        }

        public void ShowApplyingUpdateScreen()
        {
            var screen = new UpdateDialogWindow(new UpdateDialogViewModel(new Velopack.UpdateManager(
                new Velopack.Sources.SimpleFileSource(new DirectoryInfo(_storage.Path)),
                null,
                new Velopack.Locators.TestVelopackLocator("Fumilume", "1.0.0", _storage.Path))));
            typeof(UpdateDialogViewModel).GetField("_isApplyingUpdate", Hidden)!.SetValue(screen.DataContext, true);
            _ = screen.ShowDialog(Window);
            Dispatcher.UIThread.RunJobs();
            Assert.False(((UpdateDialogViewModel)screen.DataContext!).TryOnClosing());
        }

        public string NewPath() => Path.Combine(_storage.Path, Guid.NewGuid().ToString("N") + ".txt");

        public void Press(string label)
            => Dialog().GetVisualDescendants().OfType<Button>().Single(button => label.Equals(button.Content))
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        public bool Accepts()
            => Task.Run(() => _sender.ForwardArgumentsAsync([], default, 300)).GetAwaiter().GetResult();

        public void PumpUntil(Func<bool> done)
        {
            for (var attempt = 0; attempt < 500 && !done(); attempt++)
            {
                Dispatcher.UIThread.RunJobs();
                Thread.Sleep(10);
            }

            Assert.True(done());
        }

        public void Dispose()
        {
            if (!Closed)
            {
                foreach (var dialog in Window.OwnedWindows.ToArray())
                {
                    if (dialog is UpdateDialogWindow)
                    {
                        typeof(UpdateDialogViewModel).GetField("_isApplyingUpdate", Hidden)!
                            .SetValue(dialog.DataContext, false);
                    }

                    dialog.Close();
                }

                Dispatcher.UIThread.RunJobs();
                Model.Options.RestoreSession = true;
                Model.Options.ConfirmOnExit = false;
                Window.Close();
                PumpUntil(() => Closed);
            }

            _sender.Dispose();
            _receiver.Dispose();
            _storage.Dispose();
        }
    }
}
