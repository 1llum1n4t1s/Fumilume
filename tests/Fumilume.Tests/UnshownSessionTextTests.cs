using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Fumilume.Services;
using Fumilume.ViewModels;
using Fumilume.Views;

namespace Fumilume.Tests;

[Collection(HeadlessAppCollection.Name)]
public sealed class UnshownSessionTextTests(HeadlessAppFixture fixture)
{
    private enum Stage
    {
        NotStarted,
        Stalled,
        Complete,
        BufferUnreadable,
        ListUnreadable,
        RecoveryUnreadable,
        DisabledStart,
        DisabledStartEmpty,
    }

    private enum Setting { Kept, TurnedOff, TurnedOn, TurnedOffAndOn, SavedThenTurnedOff }

    private enum Way { Close, Shutdown, UpdateRestart }

    private enum End { Discard, Stay, Crash, DiscardWhileTheListIsHeld, StayThenDiscard, DiscardAsTheRestoreAdvances }

    [Fact]
    public void UnsavedTextIsNeverDroppedWithoutBeingAskedAbout()
    {
        var failures = new List<string>();
        foreach (var stage in Enum.GetValues<Stage>())
        foreach (var setting in Enum.GetValues<Setting>())
        foreach (var way in Enum.GetValues<Way>())
        foreach (var end in Enum.GetValues<End>())
        {
            if (!RepeatsAnother(stage, setting, way, end) && CloseOnce(stage, setting, way, end) is { } problem)
            {
                failures.Add($"{stage} {setting} {way} {end}: {problem}");
            }
        }

        Assert.True(failures.Count == 0, $"{failures.Count}\n{string.Join('\n', failures.Take(25))}");
    }

    private static bool RepeatsAnother(Stage stage, Setting setting, Way way, End end)
        => (stage is Stage.DisabledStart or Stage.DisabledStartEmpty
                ? setting is Setting.TurnedOff or Setting.TurnedOffAndOn
                : setting == Setting.TurnedOn)
            || end == End.DiscardAsTheRestoreAdvances && stage != Stage.Stalled
            || end == End.Crash && way != Way.Close
            || way == Way.Shutdown && end is End.Stay or End.StayThenDiscard or End.DiscardAsTheRestoreAdvances
            || way == Way.UpdateRestart && stage is Stage.NotStarted or Stage.Stalled;

    private string? CloseOnce(Stage stage, Setting setting, Way way, End end)
    {
        string? problem = null;
        fixture.Run(() => SingleThreadedAsync.Run(async () =>
        {
            using var storage = new TemporaryStorage();
            var work = Directory.CreateDirectory(Path.Combine(storage.Path, "work")).FullName;
            var slow = Directory.CreateDirectory(Path.Combine(work, "slow")).FullName;
            var first = Path.Combine(work, "a.txt");
            var second = Path.Combine(slow, "b.txt");
            File.WriteAllText(first, "a");
            File.WriteAllText(second, "b");
            var empty = stage == Stage.DisabledStartEmpty;
            string[] texts = empty ? [] : ["edited-b", "untitled-text"];
            var seeded = new SessionState { Tabs = [new SessionTabState { FilePath = first }] };
            if (!empty)
            {
                seeded.Tabs.Add(new SessionTabState { FilePath = second, IsModified = true, Text = "edited-b" });
                seeded.Tabs.Add(new SessionTabState
                {
                    UntitledName = "無題 7", IsModified = true, Text = "untitled-text",
                });
            }

            Assert.True(SessionStateService.Save(seeded));
            var list = Path.Combine(storage.Path, "session.json");
            FileStream? held = null;
            if (stage == Stage.RecoveryUnreadable)
            {
                var recovered = new SessionState
                {
                    Tabs = [new SessionTabState { UntitledName = "無題 9", IsModified = true, Text = "recovered-text" }],
                };
                texts = [.. texts, "recovered-text"];
                Assert.True(SessionStateService.SaveRecovery(recovered, replaceExisting: false));
                var snapshot = Directory.GetDirectories(Path.Combine(storage.Path, "session-recovery")).Single();
                held = Hold(Path.Combine(snapshot, "session.json"), FileShare.None);
            }
            else if (stage == Stage.ListUnreadable)
            {
                held = Hold(list, FileShare.None);
            }
            else if (stage == Stage.BufferUnreadable)
            {
                var buffer = SessionStateService.Load().Tabs[1].BufferFile!;
                held = Hold(Path.Combine(storage.Path, "session", buffer), FileShare.None);
            }

            var startEnabled = stage is not (Stage.DisabledStart or Stage.DisabledStartEmpty);
            var files = new NonBlockingFileOperationTests.GatedFiles();
            var dialogs = new SilentDialogs { DiscardUnseen = end is not (End.Stay or End.StayThenDiscard) };
            TaskCompletionSource? gate = null;
            var model = new MainWindowViewModel(
                files, dialogs, new AppSettings { RestoreSession = startEnabled });
            var initialization = Task.CompletedTask;
            if (stage == Stage.Stalled)
            {
                gate = files.Close(slow);
            }

            if (stage != Stage.NotStarted)
            {
                initialization = model.InitializeAsync([]);
                if (stage != Stage.Stalled)
                {
                    await initialization;
                }
            }

            held?.Dispose();
            if (setting is Setting.TurnedOff or Setting.TurnedOffAndOn)
            {
                model.Options.RestoreSession = false;
            }

            if (setting is Setting.TurnedOn or Setting.TurnedOffAndOn)
            {
                model.Options.RestoreSession = true;
            }

            if (setting == Setting.SavedThenTurnedOff)
            {
                model.Options.RestoreSession = true;
                model.PersistSessionStateForShutdown();
                model.Options.RestoreSession = false;
            }

            if (end == End.DiscardAsTheRestoreAdvances)
            {
                dialogs.Asking = async () =>
                {
                    gate?.TrySetResult();
                    await initialization;
                };
            }

            var onScreen = model.Documents.Select(document => document.Text).ToArray();
            var endEnabled = model.Options.RestoreSession;
            var failing = end == End.DiscardWhileTheListIsHeld && File.Exists(list);
            var closed = false;
            if (end != End.Crash)
            {
                using var blocked = failing ? Hold(list, FileShare.Read) : null;
                if (way == Way.Shutdown)
                {
                    model.PersistSessionStateForShutdown();
                    closed = true;
                }
                else
                {
                    async Task<bool> Attempt()
                    {
                        var confirmation = new MainWindowViewModel.CloseConfirmation();
                        return await model.CanCloseAsync(confirmation)
                            && await model.PersistSessionStateAsync(
                                way == Way.UpdateRestart && stage is not (Stage.NotStarted or Stage.Stalled),
                                [],
                                confirmation);
                    }

                    closed = await Attempt();
                    if (end == End.StayThenDiscard && !closed)
                    {
                        dialogs.DiscardUnseen = true;
                        closed = await Attempt();
                    }
                }
            }

            onScreen = [.. onScreen, .. model.Documents.Select(document => document.Text)];
            if (closed && way != Way.Shutdown && end != End.Crash && !model.Options.RestoreSession
                && model.Documents.Any(document => document.IsModified && !dialogs.Asked.Contains(document.DisplayName)))
            {
                problem = "a shown document was not asked about";
                return;
            }

            var asked = dialogs.UnseenQuestions > 0;
            var discarded = asked && dialogs.DiscardUnseen && closed;
            if (end != End.Crash && !closed && !(asked && !dialogs.DiscardUnseen) && !(failing && endEnabled))
            {
                problem = "could not close";
                return;
            }

            if (empty && asked)
            {
                problem = "asked although nothing was left";
                return;
            }

            var shown = await Restart(enabled: true);
            foreach (var text in texts)
            {
                var times = shown.Count(candidate => candidate == text);
                if (times > 1)
                {
                    problem = $"'{text}' shown {times} times";
                }
                else if (end == End.Crash || endEnabled)
                {
                    if (times == 0)
                    {
                        problem = $"'{text}' lost";
                    }
                }
                else if (onScreen.Contains(text))
                {
                    continue;
                }
                else if (discarded && times != 0)
                {
                    problem = $"'{text}' came back after being discarded";
                }
                else if (!discarded && times == 0)
                {
                    problem = $"'{text}' lost without consent (asked={asked})";
                }
            }

            if (discarded && !endEnabled && (await Restart(enabled: false)).Any(texts.Contains))
            {
                problem ??= "shown by a disabled start";
            }
        }));
        return problem;
    }

    private static FileStream Hold(string path, FileShare share) => new(path, FileMode.Open, FileAccess.Read, share);

    private static async Task<IReadOnlyList<string>> Restart(bool enabled)
    {
        var model = new MainWindowViewModel(
            new DocumentFileService(), new SilentDialogs(), new AppSettings { RestoreSession = enabled });
        await model.InitializeAsync([]);
        return [.. model.Documents.Select(document => document.Text)];
    }

    [Theory]
    [InlineData(false, "stay")]
    [InlineData(false, "escape")]
    [InlineData(false, "discard")]
    [InlineData(true, "stay")]
    [InlineData(true, "discard")]
    public void TheWindowAsksBeforeDiscardingTextItNeverShowed(bool update, string answer) => fixture.Run(() =>
    {
        using var storage = new TemporaryStorage();
        Assert.True(SessionStateService.Save(new SessionState
        {
            Tabs = [new SessionTabState { UntitledName = "無題 7", IsModified = true, Text = "unseen" }],
        }));
        var window = new MainWindow(new AppSettings
        {
            CheckUpdatesOnStartup = false, RestoreSession = false, ConfirmOnExit = false,
        });
        var closed = false;
        window.Closed += (_, _) => closed = true;
        window.Show();
        Dispatcher.UIThread.RunJobs();
        window.ForwardingReceiver = null;
        Task<bool>? restart = null;
        if (update)
        {
            restart = window.PrepareForUpdateRestartAsync();
        }
        else
        {
            window.Close();
        }

        PumpUntil(() => window.OwnedWindows.Count == 1);
        var dialog = window.OwnedWindows.Single();
        var message = string.Concat(dialog.GetVisualDescendants().OfType<TextBlock>().Select(block => block.Text));
        Assert.Contains("前回の書きかけが 1 件残っています。", message);
        Assert.Contains(Guidance(), message);
        Assert.DoesNotContain("確認できます", message);
        if (answer == "escape")
        {
            dialog.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
        }
        else
        {
            var label = answer == "stay" ? "終了をやめる" : "破棄して終了";
            dialog.GetVisualDescendants().OfType<Button>().Single(button => label.Equals(button.Content))
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }

        var discard = answer == "discard";
        PumpUntil(() => window.OwnedWindows.Count == 0
            && (restart?.IsCompleted ?? (discard ? closed : !window.IsClosingInProgress)));
        Assert.Equal(discard && !update, closed);
        if (update)
        {
            Assert.Equal(discard, restart!.Result);
        }

        Assert.Equal(discard ? 0 : 1, SessionStateService.Load().Tabs.Count);
        if (!closed)
        {
            window.AbandonUpdateRestart();
            window.Close();
            if (!discard)
            {
                PumpUntil(() => window.OwnedWindows.Count == 1);
                window.OwnedWindows.Single().GetVisualDescendants().OfType<Button>()
                    .Single(button => "破棄して終了".Equals(button.Content))
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }

            PumpUntil(() => closed);
        }
    });

    private static string RestoreSettingLabel()
    {
        var window = new MainWindow(new AppSettings { CheckUpdatesOnStartup = false, RestoreSession = false });
        window.Show();
        var model = (MainWindowViewModel)window.DataContext!;
        model.OpenSettingsCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        var files = window.GetVisualDescendants().OfType<TabItem>().Single(item =>
            item.Header is Visual header && header.GetSelfAndVisualDescendants().OfType<TextBlock>().Any(block => block.Text == "ファイル")
            || item.Header is StackPanel panel && panel.Children.OfType<TextBlock>().Any(block => block.Text == "ファイル"));
        files.IsSelected = true;
        Dispatcher.UIThread.RunJobs();
        var boxes = window.GetVisualDescendants().OfType<CheckBox>().ToArray();
        var before = boxes.Select(box => box.IsChecked).ToArray();
        model.Options.RestoreSession = true;
        Dispatcher.UIThread.RunJobs();
        var label = (string)boxes.Where((box, index) => box.IsChecked != before[index]).Single().Content!;
        model.Options.RestoreSession = false;
        return label;
    }

    [Theory]
    [InlineData("empty")]
    [InlineData("buffers only")]
    [InlineData("several files")]
    [InlineData("pending")]
    public void ARecoveryFolderLeftBehindDoesNotDeferTheOthers(string leftover) => fixture.Run(() => SingleThreadedAsync.Run(async () =>
    {
        foreach (var enabled in new[] { true, false })
        {
            using var storage = new TemporaryStorage();
            Assert.True(SessionStateService.SaveRecovery(Unsaved("later"), replaceExisting: false));
            var root = Path.Combine(storage.Path, "session-recovery");
            var name = leftover switch
            {
                "pending" => ".pending-00000000000000000000000000000002",
                _ => "snapshot-000000000000000000000-00000000000000000000000000000002",
            };
            var left = Directory.CreateDirectory(Path.Combine(root, name)).FullName;
            if (leftover != "empty")
            {
                File.WriteAllText(Path.Combine(left, "tab-0-00000000000000000000000000000002.txt"), "old");
            }

            if (leftover is "several files" or "pending")
            {
                File.WriteAllText(Path.Combine(left, "tab-1-00000000000000000000000000000002.txt"), "older");
                File.WriteAllText(Path.Combine(left, "tab-1-00000000000000000000000000000002.utf16"), "older");
            }

            if (leftover == "pending")
            {
                File.WriteAllText(Path.Combine(left, "session.json"), "{}");
            }

            var dialogs = new SilentDialogs { DiscardUnseen = true };
            var model = new MainWindowViewModel(
                new DocumentFileService(), dialogs, new AppSettings { RestoreSession = enabled });
            await model.InitializeAsync([]);
            Assert.Equal(enabled, model.Documents.Any(document => document.Text == "later"));
            Assert.DoesNotContain("回復用", model.StatusMessage);

            var confirmation = new MainWindowViewModel.CloseConfirmation();
            Assert.True(await model.CanCloseAsync(confirmation));
            Assert.True(await model.PersistSessionStateAsync(false, [], confirmation));

            Assert.False(Directory.Exists(root));
            Assert.Equal(enabled ? 0 : 1, dialogs.UnseenQuestions);
            var again = new MainWindowViewModel.CloseConfirmation();
            Assert.True(await model.CanCloseAsync(again));
            Assert.Equal(enabled ? 0 : 1, dialogs.UnseenQuestions);
        }
    }));

    [Theory]
    [InlineData("delete shared")]
    [InlineData("read shared")]
    [InlineData("working folder")]
    public void ABodyHeldByAnotherProgramDoesNotDuplicateOrComeBack(string held) => fixture.Run(() =>
    {
        using var storage = new TemporaryStorage();
        Assert.True(SessionStateService.SaveRecovery(Unsaved("kept"), replaceExisting: false));
        var snapshot = Directory.GetDirectories(Path.Combine(storage.Path, "session-recovery")).Single();
        var body = Directory.GetFiles(snapshot, "*.txt").Single();
        var working = Environment.CurrentDirectory;
        FileStream? stream = null;
        try
        {
            if (held == "working folder")
            {
                Environment.CurrentDirectory = snapshot;
            }
            else
            {
                stream = Hold(body, held == "delete shared" ? FileShare.Read | FileShare.Delete : FileShare.Read);
            }

            for (var run = 0; run < 4; run++)
            {
                var session = SessionStateService.Load();
                Assert.Equal(["kept"], session.Tabs.Select(tab => tab.Text));
                Assert.True(SessionStateService.Save(session));
            }

            SessionStateService.Clear();
            Assert.Empty(SessionStateService.Load().Tabs);
        }
        finally
        {
            Environment.CurrentDirectory = working;
            stream?.Dispose();
        }
    });

    [Fact]
    public void ASnapshotWhoseListIsHeldStaysReadableAfterAPromotion() => fixture.Run(() =>
    {
        using var storage = new TemporaryStorage();
        Assert.True(SessionStateService.SaveRecovery(Unsaved("kept"), replaceExisting: false));
        var root = Path.Combine(storage.Path, "session-recovery");
        var snapshot = Directory.GetDirectories(root).Single();
        using (Hold(Path.Combine(snapshot, "session.json"), FileShare.Read))
        {
            Assert.True(SessionStateService.Save(new SessionState()));
        }

        Assert.Equal(["kept"], SessionStateService.Load().Tabs.Select(tab => tab.Text));
        SessionStateService.Clear();
        Assert.False(Directory.Exists(root));
    });

    [Fact]
    public void DeletionLeavesNothingReadableAndPromotionLosesNothing()
    {
        var failures = new List<string>();
        foreach (var target in new[] { "primary list", "primary body", "recovery list", "recovery body" })
        foreach (var discarding in new[] { true, false })
        foreach (var readOnly in new[] { false, true })
        foreach (var held in new[] { false, true })
        foreach (var redirected in new[] { false, true })
        {
            if (DeleteOnce(target, discarding, readOnly, held, redirected) is { } problem)
            {
                failures.Add($"{target} discarding={discarding} readOnly={readOnly} held={held} redirected={redirected}: {problem}");
            }
        }

        Assert.True(failures.Count == 0, $"{failures.Count}\n{string.Join('\n', failures.Take(25))}");
    }

    [Theory]
    [InlineData("0901020155000000000")]
    [InlineData("11601020155000000000")]
    [InlineData("202701020155000000000")]
    [InlineData("תשפז01020155000000000")]
    public void ARecoveryNamedInAnyCalendarIsReadPromotedAndDiscarded(string stamp) => fixture.Run(() =>
    {
        foreach (var discarding in new[] { true, false })
        {
            using var storage = new TemporaryStorage();
            var root = Path.Combine(storage.Path, "session-recovery");
            Assert.True(SessionStateService.SaveRecovery(Unsaved("older"), replaceExisting: false));
            Directory.Move(Directory.GetDirectories(root).Single(),
                Path.Combine(root, $"snapshot-{stamp}-{Guid.NewGuid():N}"));
            Assert.Equal(["older"], SessionStateService.Load().Tabs.Select(tab => tab.Text));

            if (discarding) SessionStateService.Clear();
            else Assert.True(SessionStateService.Save(SessionStateService.Load()));

            Assert.False(Directory.Exists(root));
            Assert.Equal(discarding ? 0 : 1, SessionStateService.Load().Tabs.Count);
        }
    });

    [Fact]
    public void AReadOnlyListIsReplacedWithoutPilingUpBodies() => fixture.Run(() =>
    {
        using var storage = new TemporaryStorage();
        Assert.True(SessionStateService.Save(Unsaved("older")));
        File.SetAttributes(Path.Combine(storage.Path, "session.json"), FileAttributes.ReadOnly);

        Assert.True(SessionStateService.Save(Unsaved("newest")));

        Assert.Equal(["newest"], SessionStateService.Load().Tabs.Select(tab => tab.Text));
        Assert.Single(Directory.GetFiles(Path.Combine(storage.Path, "session")));
    });

    private string? DeleteOnce(string target, bool discarding, bool readOnly, bool held, bool redirected)
    {
        string? problem = null;
        fixture.Run(() =>
        {
            using var storage = new TemporaryStorage();
            var primary = target.StartsWith("primary", StringComparison.Ordinal);
            var folder = Path.Combine(storage.Path, primary ? "session" : "session-recovery");
            var moved = Directory.CreateDirectory(Path.Combine(storage.Path, "moved")).FullName;
            var elsewhere = Directory.CreateDirectory(Path.Combine(storage.Path, "elsewhere")).FullName;
            var unrelated = new List<string> { Path.Combine(elsewhere, "theirs.txt") };
            var childLink = Path.Combine(folder, "child");
            if (redirected)
            {
                TestLinks.CreateDirectoryLink(folder, moved);
            }
            else
            {
                Directory.CreateDirectory(folder);
            }

            unrelated.AddRange(new[]
            {
                "theirs.txt", "read-only.md", "tab-notes.txt", "session.json", ".fumilume-notes.tmp",
                Path.Combine("sub", "tab-0-00000000000000000000000000000001.txt"),
                Path.Combine("snapshot-mine", "session.json"),
            }.Select(name => Path.Combine(folder, name)));
            foreach (var file in unrelated)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                File.WriteAllText(file, "theirs");
            }

            File.SetAttributes(Path.Combine(folder, "read-only.md"), FileAttributes.ReadOnly);

            Assert.True(SessionStateService.Save(Unsaved("primary")));
            Assert.True(SessionStateService.SaveRecovery(Unsaved("recovered"), replaceExisting: false));
            TestLinks.CreateDirectoryLink(childLink, elsewhere);
            var snapshot = Directory.GetDirectories(Path.Combine(storage.Path, "session-recovery"), "snapshot-2*").Single();
            var file1 = target switch
            {
                "primary list" => Path.Combine(storage.Path, "session.json"),
                "primary body" => Directory.GetFiles(Path.Combine(storage.Path, "session"), "tab-0-*.txt").Single(),
                "recovery list" => Path.Combine(snapshot, "session.json"),
                _ => Directory.GetFiles(snapshot, "*.txt").Single(),
            };
            if (readOnly)
            {
                File.SetAttributes(file1, FileAttributes.ReadOnly);
            }

            try
            {
                using (held ? Hold(file1, FileShare.Read) : null)
                {
                    if (discarding)
                    {
                        SessionStateService.Clear();
                    }
                    else
                    {
                        SessionStateService.Save(SessionStateService.Load());
                    }
                }

                var remaining = SessionStateService.Load().Tabs.Select(tab => tab.Text).ToArray();
                if (!discarding)
                {
                    if (!remaining.Contains("primary") || !remaining.Contains("recovered"))
                    {
                        problem = $"lost, left [{string.Join(',', remaining)}]";
                    }
                    else if (!held && remaining.Length != 2)
                    {
                        problem = $"duplicated, left [{string.Join(',', remaining)}]";
                    }
                }
                else
                {
                    var allowed = new List<string>();
                    if (held && target.EndsWith("body", StringComparison.Ordinal))
                    {
                        allowed.Add(primary ? "primary" : "recovered");
                    }

                    var bodies = Directory.EnumerateFiles(storage.Path, "*", new EnumerationOptions
                    {
                        RecurseSubdirectories = true,
                        AttributesToSkip = FileAttributes.ReparsePoint,
                    }).Where(path => Path.GetExtension(path) is ".txt" or ".utf16").Select(File.ReadAllText);
                    var extra = remaining.Concat(bodies).Where(text => text is "primary" or "recovered" && !allowed.Contains(text)).ToArray();
                    if (extra.Length > 0)
                    {
                        problem = $"still readable [{string.Join(',', extra)}]";
                    }
                }

                if (!unrelated.All(File.Exists))
                {
                    problem = "an unrelated file was removed";
                }
            }
            finally
            {
                foreach (var file in Directory.EnumerateFiles(storage.Path, "*", new EnumerationOptions
                {
                    RecurseSubdirectories = true,
                    AttributesToSkip = FileAttributes.ReparsePoint,
                }))
                {
                    File.SetAttributes(file, FileAttributes.Normal);
                }

                if (Directory.Exists(childLink))
                {
                    Directory.Delete(childLink);
                }

                if (redirected && Directory.Exists(folder))
                {
                    Directory.Delete(folder);
                }
            }
        });
        return problem;
    }

    [Fact]
    public void ARedirectedRecoveryFolderKeepsWhatWasJustSaved() => fixture.Run(() =>
    {
        using var storage = new TemporaryStorage();
        var root = Path.Combine(storage.Path, "session-recovery");
        var moved = Directory.CreateDirectory(Path.Combine(storage.Path, "moved")).FullName;
        TestLinks.CreateDirectoryLink(root, moved);
        try
        {
            Assert.True(SessionStateService.SaveRecovery(Unsaved("older"), replaceExisting: false));
            Assert.True(SessionStateService.SaveRecovery(Unsaved("newest"), replaceExisting: true));

            Assert.Equal(["newest"], SessionStateService.Load().Tabs.Select(tab => tab.Text));
            SessionStateService.Clear();
            Assert.NotNull(new DirectoryInfo(root).LinkTarget);
            Assert.Empty(Directory.GetFileSystemEntries(moved));
        }
        finally
        {
            Directory.Delete(root);
        }
    });

    [Fact]
    public void ARedirectedSnapshotIsUnlinkedWithoutTouchingItsTarget() => fixture.Run(() =>
    {
        using var storage = new TemporaryStorage();
        var root = Directory.CreateDirectory(Path.Combine(storage.Path, "session-recovery")).FullName;
        var target = Directory.CreateDirectory(Path.Combine(storage.Path, "target")).FullName;
        File.WriteAllText(Path.Combine(target, "session.json"), "{}");
        var link = Path.Combine(root, "snapshot-202701010000000000000-00000000000000000000000000000001");
        TestLinks.CreateDirectoryLink(link, target);
        if (OperatingSystem.IsWindows()) File.SetAttributes(link, File.GetAttributes(link) | FileAttributes.ReadOnly);

        SessionStateService.Clear();

        Assert.False(Directory.Exists(link));
        Assert.True(File.Exists(Path.Combine(target, "session.json")));
    });

    [Fact]
    public void ABodyFolderThatCannotBeRemovedDoesNotKeepTheRecovery() => fixture.Run(() =>
    {
        using var storage = new TemporaryStorage();
        Assert.True(SessionStateService.Save(Unsaved("primary")));
        Assert.True(SessionStateService.SaveRecovery(Unsaved("recovered"), replaceExisting: false));
        var body = Directory.GetFiles(Path.Combine(storage.Path, "session")).Single();
        using (Hold(body, FileShare.Read))
        {
            SessionStateService.Clear();
        }

        Assert.False(Directory.Exists(Path.Combine(storage.Path, "session-recovery")));
        Assert.False(File.Exists(Path.Combine(storage.Path, "session.json")));
    });

    [Fact]
    public void ARecoveryListThatExistsButCannotBeReadStillDefers() => fixture.Run(() =>
    {
        using var storage = new TemporaryStorage();
        var root = Path.Combine(storage.Path, "session-recovery");
        Directory.CreateDirectory(Path.Combine(root, "snapshot-202701010000000000000-00000000000000000000000000000001", "session.json"));
        Assert.True(SessionStateService.SaveRecovery(Unsaved("later"), replaceExisting: false));

        Assert.Empty(SessionStateService.Load().Tabs);
        Assert.Equal(2, Directory.GetDirectories(root).Length);
    });

    private static SessionState Unsaved(string text) => new()
    {
        Tabs = [new SessionTabState { UntitledName = "無題 3", IsModified = true, Text = text }],
    };

    [Theory]
    [InlineData(3)]
    [InlineData(null)]
    public void TheGuidanceNamesTheSettingAndPromisesNothing(int? count) => fixture.Run(() =>
    {
        using var storage = new TemporaryStorage();
        var window = new Window();
        window.Show();
        var asking = new EditorDialogService(window).ConfirmDiscardUnseenAsync(count);
        Dispatcher.UIThread.RunJobs();
        var dialog = window.OwnedWindows.Single();
        var message = string.Concat(dialog.GetVisualDescendants().OfType<TextBlock>().Select(block => block.Text));
        dialog.Close();
        PumpUntil(() => asking.IsCompleted);

        Assert.Contains(count is null ? "件数は確認できません" : "3 件残っています。", message);
        Assert.Contains(Guidance(), message);
        Assert.DoesNotContain("確認できます", message);
        window.Close();
    });

    private static string Guidance()
        => $"「設定」→「ファイル」の「{RestoreSettingLabel()}」をオンにして起動し直すと表示を試みますが、読み込めない場合があります。";

    [Fact]
    public void AnExactBufferThatCannotBeReadIsKeptInsteadOfTheLossyText() => fixture.Run(() => SingleThreadedAsync.Run(async () =>
    {
        using var storage = new TemporaryStorage();
        const string text = "x\uD800y";
        Assert.True(SessionStateService.Save(new SessionState
        {
            Tabs = [new SessionTabState { UntitledName = "無題 7", IsModified = true, Text = text }],
        }));
        var exact = Directory.GetFiles(Path.Combine(storage.Path, "session"), "*.utf16").Single();
        using (Hold(exact, FileShare.None))
        {
            var model = new MainWindowViewModel(
                new DocumentFileService(), new SilentDialogs(), new AppSettings { RestoreSession = true });
            await model.InitializeAsync([]);
            Assert.DoesNotContain(model.Documents, document => document.IsModified);
            Assert.True(await model.PersistSessionStateAsync());
        }

        Assert.Equal([text], await Restart(enabled: true));
    }));

    private static void PumpUntil(Func<bool> done)
    {
        for (var attempt = 0; attempt < 500 && !done(); attempt++)
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(10);
        }

        Assert.True(done());
    }

    private sealed class SilentDialogs : IEditorDialogService
    {
        public bool DiscardUnseen { get; set; }

        public int UnseenQuestions { get; private set; }

        public Func<Task> Asking { get; set; } = () => Task.CompletedTask;

        public HashSet<string> Asked { get; } = [];

        public async Task<bool> ConfirmDiscardUnseenAsync(int? count)
        {
            UnseenQuestions++;
            await Asking();
            return DiscardUnseen;
        }

        public Task<IReadOnlyList<string>> PickOpenPathsAsync() => Task.FromResult<IReadOnlyList<string>>([]);

        public Task<string?> PickSavePathAsync(string suggestedFileName) => Task.FromResult<string?>(null);

        public Task<UnsavedDocumentDecision> ConfirmUnsavedAsync(string documentName)
        {
            Asked.Add(documentName);
            return Task.FromResult(UnsavedDocumentDecision.Discard);
        }

        public Task ShowErrorAsync(string title, string message) => Task.CompletedTask;

        public Task<string?> PromptTextAsync(string title, string message, string initialText)
            => Task.FromResult<string?>(null);

        public Task<bool> ConfirmAsync(string title, string message) => Task.FromResult(true);

        public Task<int?> PickLineNumberAsync(int currentLine, int maximumLine) => Task.FromResult<int?>(null);

        public Task<GrepQuery?> PickGrepQueryAsync(GrepQuery initial) => Task.FromResult<GrepQuery?>(null);

        public Task CheckForUpdatesAsync(bool manually) => Task.CompletedTask;

        public Task CopyTextAsync(string text) => Task.CompletedTask;
    }
}
