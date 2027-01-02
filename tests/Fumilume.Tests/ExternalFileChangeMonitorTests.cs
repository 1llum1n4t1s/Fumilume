using Fumilume.Services;

namespace Fumilume.Tests;

public sealed class ExternalFileChangeMonitorTests
{
    private static readonly TimeSpan ShortQuietPeriod = TimeSpan.FromMilliseconds(100);

    [Fact]
    public async Task AFolderThatCouldNotBeWatchedIsRetriedAndOthersAreKept()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var storage = new TemporaryStorage();
        var present = Directory.CreateDirectory(Path.Combine(storage.Path, "present")).FullName;
        var later = Path.Combine(storage.Path, "later");
        var first = Path.Combine(present, "a.txt");
        var second = Path.Combine(later, "b.txt");
        using var monitor = new ExternalFileChangeMonitor(ShortQuietPeriod);
        monitor.SetPaths([first, second]);
        await monitor.Settled.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);
        var watcher = monitor.WatcherFor(present);
        Assert.NotNull(watcher);
        Assert.Null(monitor.WatcherFor(later));

        Directory.CreateDirectory(later);
        await File.WriteAllTextAsync(second, "x", cancellationToken);
        monitor.SetPaths([first, second]);
        await monitor.Settled.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);

        Assert.NotNull(monitor.WatcherFor(later));
        Assert.Same(watcher, monitor.WatcherFor(present));
    }

    [Fact]
    public async Task ADocumentIsReportedWhenItsFolderDisappearsAndStaysGone()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var storage = new TemporaryStorage();
        var folder = Directory.CreateDirectory(Path.Combine(storage.Path, "folder")).FullName;
        var path = Path.Combine(folder, "a.txt");
        await File.WriteAllTextAsync(path, "before", cancellationToken);
        using var monitor = new ExternalFileChangeMonitor(ShortQuietPeriod);
        using var missing = new SemaphoreSlim(0);
        monitor.FileChanged += (_, args) =>
        {
            monitor.Acknowledge(args);
            if (!File.Exists(args.FullPath))
            {
                missing.Release();
            }
        };
        monitor.SetPaths([path]);
        await monitor.Settled.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);

        Directory.Move(folder, folder + "-gone");

        Assert.True(await missing.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken));
    }

    [Fact]
    public async Task CheckingForChangesReadsTheDiskWithoutHoldingUpTheCaller()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var release = new ManualResetEventSlim(true);
        using var monitor = new ExternalFileChangeMonitor(ShortQuietPeriod, path =>
        {
            release.Wait(TimeSpan.FromSeconds(30));
            return default;
        });
        var notified = 0;
        monitor.FileChanged += (_, _) => Interlocked.Increment(ref notified);
        monitor.SetPaths([Path.Combine(Path.GetTempPath(), "fumilume-monitor", "a.txt")]);
        release.Reset();

        var checking = monitor.CheckForChangesAsync();

        Assert.False(checking.IsCompleted);
        monitor.Dispose();
        release.Set();
        await checking.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);
        await Task.Delay(300, cancellationToken);
        Assert.Equal(0, notified);
    }

    [Fact]
    public async Task AFolderReplacedUnderTheSameNameIsWatchedAgain()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var storage = new TemporaryStorage();
        var folder = Directory.CreateDirectory(Path.Combine(storage.Path, "folder")).FullName;
        var path = Path.Combine(folder, "a.txt");
        await File.WriteAllTextAsync(path, "before", cancellationToken);
        using var monitor = new ExternalFileChangeMonitor(ShortQuietPeriod);
        using var signal = new SemaphoreSlim(0);
        monitor.FileChanged += (_, args) =>
        {
            monitor.Acknowledge(args);
            signal.Release();
        };
        monitor.SetPaths([path]);
        Assert.True(await signal.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken));
        var watcher = monitor.WatcherFor(folder);

        Directory.Move(folder, folder + "-old");
        Directory.CreateDirectory(folder);
        await File.WriteAllTextAsync(path, "replaced content", cancellationToken);
        await monitor.CheckForChangesAsync();

        Assert.True(await signal.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken));
        Assert.NotSame(watcher, monitor.WatcherFor(folder));
        await Task.Delay(500, cancellationToken);
        while (signal.Wait(0, cancellationToken))
        {
        }

        await File.WriteAllTextAsync(path, "written after the folder was replaced", cancellationToken);
        Assert.True(await signal.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken));
    }

    [Fact]
    public async Task ErrorsInQuickSuccessionAreRetriedWithGrowingDelaysOneAtATime()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var storage = new TemporaryStorage();
        var folder = Directory.CreateDirectory(Path.Combine(storage.Path, "folder")).FullName;
        var path = Path.Combine(folder, "a.txt");
        await File.WriteAllTextAsync(path, "content", cancellationToken);
        var waits = new System.Collections.Concurrent.ConcurrentQueue<(TimeSpan Delay, TaskCompletionSource Release, CancellationToken Token)>();
        var monitor = new ExternalFileChangeMonitor(ShortQuietPeriod, retryDelay: (delay, token) =>
        {
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            token.Register(() => release.TrySetResult());
            waits.Enqueue((delay, release, token));
            return release.Task;
        });
        using var owned = monitor;
        monitor.SetPaths([path]);
        await monitor.Settled;

        Fail(monitor, folder);
        await monitor.Settled;
        Assert.Empty(waits);
        Assert.NotNull(monitor.WatcherFor(folder));

        Fail(monitor, folder);
        var first = await NextAsync();
        Assert.Null(monitor.WatcherFor(folder));
        Directory.Move(folder, folder + "-away");
        first.Release.TrySetResult();

        var second = await NextAsync();
        Assert.True(second.Delay > first.Delay);
        Assert.Empty(waits);
        Directory.Move(folder + "-away", folder);
        second.Release.TrySetResult();
        await UntilAsync(() => monitor.WatcherFor(folder) is not null);

        await FailUntilRetryingAsync();
        var third = await NextAsync();
        Assert.True(third.Delay > second.Delay);

        monitor.SetPaths([path]);
        Assert.True(third.Token.IsCancellationRequested);
        await UntilAsync(() => monitor.WatcherFor(folder) is not null);

        await FailUntilRetryingAsync();
        Directory.Move(folder, folder + "-gone");
        var fourth = await NextAsync();
        monitor.Dispose();
        Assert.True(fourth.Token.IsCancellationRequested);
        await Task.Delay(200, cancellationToken);
        Assert.Empty(waits);

        async Task FailUntilRetryingAsync()
        {
            for (var attempt = 0; attempt < 50 && waits.IsEmpty; attempt++)
            {
                Fail(monitor, folder);
                await Task.Delay(20, cancellationToken);
            }
        }

        async Task<(TimeSpan Delay, TaskCompletionSource Release, CancellationToken Token)> NextAsync()
        {
            await UntilAsync(() => !waits.IsEmpty);
            Assert.True(waits.TryDequeue(out var wait));
            return wait;
        }

        async Task UntilAsync(Func<bool> condition)
        {
            for (var attempt = 0; attempt < 1000 && !condition(); attempt++)
            {
                await Task.Delay(10, cancellationToken);
            }

            Assert.True(condition());
        }

        static void Fail(ExternalFileChangeMonitor monitor, string folder)
        {
            if (monitor.WatcherFor(folder) is not FileSystemWatcher watcher)
            {
                return;
            }

            typeof(FileSystemWatcher)
                .GetMethod("OnError", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .Invoke(watcher, [new ErrorEventArgs(new IOException("監視が切れた"))]);
        }
    }

    [Fact]
    public async Task AFolderRenamedAwayAndRecreatedLaterIsReportedWithoutAnyCall()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var storage = new TemporaryStorage();
        var folder = Directory.CreateDirectory(Path.Combine(storage.Path, "folder")).FullName;
        var path = Path.Combine(folder, "a.txt");
        await File.WriteAllTextAsync(path, "before", cancellationToken);
        using var monitor = new ExternalFileChangeMonitor(ShortQuietPeriod);
        using var signal = new SemaphoreSlim(0);
        monitor.FileChanged += (_, args) =>
        {
            monitor.Acknowledge(args);
            signal.Release();
        };
        monitor.SetPaths([path]);
        Assert.True(await signal.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken));

        Directory.Move(folder, folder + "-old");
        await Task.Delay(500, cancellationToken);
        Directory.CreateDirectory(folder);
        await File.WriteAllTextAsync(path, "replaced content", cancellationToken);
        Assert.True(await signal.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken));
        await Task.Delay(1000, cancellationToken);
        while (signal.Wait(0, cancellationToken))
        {
        }

        await File.WriteAllTextAsync(path, "written after the folder was replaced", cancellationToken);
        Assert.True(await signal.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken));
    }

    [Fact]
    public async Task UnresponsiveSharesDoNotHoldUpOtherDocumentsOrTheThreadPool()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var storage = new TemporaryStorage();
        var local = Enumerable.Range(0, 20).Select(index => Path.Combine(
            Directory.CreateDirectory(Path.Combine(storage.Path, "local" + index)).FullName, "a.txt")).ToArray();
        foreach (var path in local)
        {
            await File.WriteAllTextAsync(path, "before", cancellationToken);
        }

        var remote = Enumerable.Range(0, 20)
            .Select(index => $@"\\unresponsive{index % 4}\share\folder{index}\a.txt")
            .ToArray();
        using var release = new ManualResetEventSlim();
        var blocked = 0;
        var most = 0;

        void Block()
        {
            var now = Interlocked.Increment(ref blocked);
            InterlockedMax(ref most, now);
            release.Wait(CancellationToken.None);
            Interlocked.Decrement(ref blocked);
            throw new IOException("応答しない共有");
        }

        var monitor = new ExternalFileChangeMonitor(
            ShortQuietPeriod,
            path =>
            {
                if (path.StartsWith(@"\\unresponsive", StringComparison.Ordinal))
                {
                    Block();
                }

                var info = new FileInfo(path);
                return new(info.Exists, info.Exists ? info.Length : 0, info.Exists ? info.LastWriteTimeUtc : default, path);
            },
            beforeProbe: directory =>
            {
                if (directory.StartsWith(@"\\unresponsive", StringComparison.Ordinal))
                {
                    Block();
                }
            });
        var reported = new System.Collections.Concurrent.ConcurrentDictionary<string, int>();
        monitor.FileChanged += (_, args) =>
        {
            monitor.Acknowledge(args);
            reported.AddOrUpdate(args.FullPath, 1, (_, count) => count + 1);
        };
        try
        {
            monitor.SetPaths(remote.Concat(local));
            for (var activation = 0; activation < 40; activation++)
            {
                monitor.CheckForChanges();
            }

            Assert.True(await Task.Run(() => true, cancellationToken)
                .WaitAsync(TimeSpan.FromSeconds(5), cancellationToken));
            await UntilAsync(() => local.All(path =>
                monitor.WatcherFor(Path.GetDirectoryName(path)!) is not null && reported.ContainsKey(path)));
            reported.Clear();
            foreach (var path in local)
            {
                await File.WriteAllTextAsync(path, "changed while shares hang", cancellationToken);
            }

            await UntilAsync(() => local.All(reported.ContainsKey));
            Assert.InRange(Volatile.Read(ref most), 1, 4);
        }
        finally
        {
            monitor.Dispose();
            release.Set();
        }

        async Task UntilAsync(Func<bool> condition)
        {
            for (var attempt = 0; attempt < 1000 && !condition(); attempt++)
            {
                await Task.Delay(10, cancellationToken);
            }

            Assert.True(condition());
        }

        static void InterlockedMax(ref int target, int value)
        {
            var seen = Volatile.Read(ref target);
            while (value > seen)
            {
                var previous = Interlocked.CompareExchange(ref target, value, seen);
                if (previous == seen)
                {
                    return;
                }

                seen = previous;
            }
        }
    }

    [Fact]
    public async Task ADeletedAndRecreatedFolderKeepsReportingWithoutAnyCall()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var storage = new TemporaryStorage();
        var folder = Directory.CreateDirectory(Path.Combine(storage.Path, "folder")).FullName;
        var path = Path.Combine(folder, "a.txt");
        await File.WriteAllTextAsync(path, "before", cancellationToken);
        using var monitor = new ExternalFileChangeMonitor(ShortQuietPeriod);
        var contents = new System.Collections.Concurrent.ConcurrentQueue<long>();
        monitor.FileChanged += (_, args) =>
        {
            monitor.Acknowledge(args);
            contents.Enqueue(File.Exists(path) ? new FileInfo(path).Length : -1);
        };
        monitor.SetPaths([path]);
        await monitor.Settled.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);

        Directory.Delete(folder, recursive: true);
        Directory.CreateDirectory(folder);
        await Task.Delay(1500, cancellationToken);
        await File.WriteAllTextAsync(path, "written after recreation", cancellationToken);

        for (var attempt = 0; attempt < 100 && !contents.Contains(24); attempt++)
        {
            await Task.Delay(100, cancellationToken);
        }

        Assert.Contains(24, contents);
    }

    [Fact]
    public async Task CallersAreNotHeldUpWhileTheDiskDoesNotAnswer()
    {
        using var release = new ManualResetEventSlim(false);
        var monitor = new ExternalFileChangeMonitor(ShortQuietPeriod, _ =>
        {
            release.Wait(TimeSpan.FromSeconds(30));
            return default;
        });
        var path = Path.Combine(Path.GetTempPath(), "fumilume-monitor", "a.txt");
        var caller = Task.Run(
            () =>
            {
                monitor.SetPaths([path]);
                monitor.CheckForChanges();
                monitor.SetPaths([path, path + ".other"]);
                monitor.Dispose();
            },
            TestContext.Current.CancellationToken);

        await caller.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        release.Set();
        await monitor.Settled.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        Assert.Null(monitor.WatcherFor(Path.GetDirectoryName(path)!));
    }

    [Fact]
    public async Task ALinkedDocumentIsWatchedWhereItsContentLivesEvenAfterTheLinkMoves()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var storage = new TemporaryStorage();
        var links = Directory.CreateDirectory(Path.Combine(storage.Path, "links")).FullName;
        var first = Directory.CreateDirectory(Path.Combine(storage.Path, "first")).FullName;
        var second = Directory.CreateDirectory(Path.Combine(storage.Path, "second")).FullName;
        var link = Path.Combine(links, "a.txt");
        var target = Path.Combine(first, "a.txt");
        await File.WriteAllTextAsync(target, "one", cancellationToken);
        await File.WriteAllTextAsync(Path.Combine(second, "a.txt"), "second", cancellationToken);
        using var monitor = new ExternalFileChangeMonitor(
            ShortQuietPeriod, resolveLink: path => path == link ? Volatile.Read(ref target) : path);
        using var signal = new SemaphoreSlim(0);
        monitor.FileChanged += (_, args) =>
        {
            Assert.Equal(link, args.FullPath);
            monitor.Acknowledge(args);
            signal.Release();
        };
        monitor.SetPaths([link]);
        Assert.True(await signal.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken));

        await File.WriteAllTextAsync(target, "changed at the real file", cancellationToken);
        Assert.True(await signal.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken));

        Volatile.Write(ref target, Path.Combine(second, "a.txt"));
        await monitor.CheckForChangesAsync();
        Assert.True(await signal.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken));
        await monitor.Settled.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);

        Assert.NotNull(monitor.WatcherFor(second));
        Assert.Null(monitor.WatcherFor(first));
    }

    [Fact]
    public async Task FileChangesAreReportedOnceAfterTheWriteSettles()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var storage = new TemporaryStorage();
        var directory = Directory.CreateDirectory(Path.Combine(storage.Path, "watched")).FullName;
        var path = Path.Combine(directory, "watched.txt");
        var otherPath = Path.Combine(directory, "other.txt");
        await File.WriteAllTextAsync(path, "before", cancellationToken);
        await File.WriteAllTextAsync(otherPath, "other", cancellationToken);
        var quiet = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var waiting = new SemaphoreSlim(0);
        using var monitor = new ExternalFileChangeMonitor(ShortQuietPeriod, quietDelay: (_, token) =>
        {
            var gate = Volatile.Read(ref quiet).Task.WaitAsync(token);
            waiting.Release();
            return gate;
        });
        using var signal = new SemaphoreSlim(0);
        var notifications = 0;
        monitor.FileChanged += (_, args) =>
        {
            monitor.Acknowledge(args);
            if (string.Equals(args.FullPath, path, StringComparison.OrdinalIgnoreCase))
            {
                Interlocked.Increment(ref notifications);
                signal.Release();
            }
        };
        monitor.SetPaths([path]);
        Assert.True(await waiting.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken));
        var watcher = Assert.IsType<FileSystemWatcher>(monitor.WatcherFor(directory));
        watcher.EnableRaisingEvents = false;
        Volatile.Read(ref quiet).SetResult();
        Assert.True(await signal.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken));
        Volatile.Write(ref quiet, new(TaskCreationOptions.RunContinuationsAsynchronously));

        var onChanged = typeof(FileSystemWatcher).GetMethod(
            "OnChanged", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        foreach (var content in new[] { "after one", "after two longer" })
        {
            await File.WriteAllTextAsync(path, content, cancellationToken);
            onChanged.Invoke(watcher, [new FileSystemEventArgs(WatcherChangeTypes.Changed, directory, "watched.txt")]);
        }

        monitor.SetPaths([path, otherPath]);
        await monitor.CheckForChangesAsync().WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);
        Volatile.Read(ref quiet).SetResult();

        Assert.True(await signal.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken));
        await monitor.CheckForChangesAsync().WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);
        Assert.Equal(2, Volatile.Read(ref notifications));
    }

    [Fact]
    public async Task UnacknowledgedExternalChangeIsReportedAgainOnCheck()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var directory = Path.Combine(
            Path.GetTempPath(),
            "Fumilume.Tests",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "retry.txt");
        await File.WriteAllTextAsync(path, "before", cancellationToken);

        try
        {
            using var monitor = new ExternalFileChangeMonitor(ShortQuietPeriod);
            var notifications = new System.Collections.Concurrent.ConcurrentQueue<ExternalFileChangedEventArgs>();
            using var signal = new SemaphoreSlim(0);
            monitor.FileChanged += (_, args) =>
            {
                notifications.Enqueue(args);
                signal.Release();
            };
            monitor.SetPaths([path]);

            Assert.True(await signal.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken));
            Assert.True(notifications.TryDequeue(out var initial));
            monitor.Acknowledge(initial);

            await File.WriteAllTextAsync(path, "external", cancellationToken);
            Assert.True(await signal.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken));
            Assert.True(notifications.TryDequeue(out _));

            monitor.CheckForChanges();

            Assert.True(await signal.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken));
            Assert.True(notifications.TryDequeue(out var retried));
            monitor.Acknowledge(retried);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task APathRemovedBeforeItsNotificationFiresIsNeverReported()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var directory = Path.Combine(
            Path.GetTempPath(),
            "Fumilume.Tests",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var removed = Path.Combine(directory, "removed.txt");
        var kept = Path.Combine(directory, "kept.txt");
        await File.WriteAllTextAsync(removed, "x", cancellationToken);
        await File.WriteAllTextAsync(kept, "x", cancellationToken);

        try
        {
            using var monitor = new ExternalFileChangeMonitor(ShortQuietPeriod);
            var reported = new System.Collections.Concurrent.ConcurrentQueue<string>();
            using var signal = new SemaphoreSlim(0);
            monitor.FileChanged += (_, args) =>
            {
                reported.Enqueue(args.FullPath);
                signal.Release();
            };
            monitor.SetPaths([removed]);
            monitor.SetPaths([kept]);

            Assert.True(await signal.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken));

            Assert.Equal([kept], reported);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void SettingPathsAfterDisposeIsRefused()
    {
        var monitor = new ExternalFileChangeMonitor();
        monitor.Dispose();

        Assert.Throws<ObjectDisposedException>(() => monitor.SetPaths(["a.txt"]));
    }

    [Fact]
    public void CheckingAndAcknowledgingAfterDisposeDoNothing()
    {
        var monitor = new ExternalFileChangeMonitor();
        monitor.Dispose();

        var exception = Record.Exception(() =>
        {
            monitor.CheckForChanges();
            monitor.Acknowledge(new ExternalFileChangedEventArgs("a.txt", 1));
            monitor.Dispose();
        });

        Assert.Null(exception);
    }

    [Fact]
    public async Task UnacknowledgedInitialCheckIsRetriedEvenWhenMetadataDidNotChange()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var directory = Path.Combine(
            Path.GetTempPath(),
            "Fumilume.Tests",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "initial-retry.txt");
        await File.WriteAllTextAsync(path, "unchanged", cancellationToken);

        try
        {
            using var monitor = new ExternalFileChangeMonitor(ShortQuietPeriod);
            using var signal = new SemaphoreSlim(0);
            var notifications = 0;
            monitor.FileChanged += (_, _) =>
            {
                Interlocked.Increment(ref notifications);
                signal.Release();
            };
            monitor.SetPaths([path]);

            Assert.True(await signal.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken));
            monitor.CheckForChanges();
            Assert.True(await signal.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken));

            Assert.Equal(2, Volatile.Read(ref notifications));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
