using Fumilume.Services;

namespace Fumilume.Tests;

public sealed class ExternalFileChangeMonitorTests
{
    [Fact]
    public async Task FileChangesAreReportedOnceAfterTheWriteSettles()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var directory = Path.Combine(
            Path.GetTempPath(),
            "Fumilume.Tests",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "watched.txt");
        var otherPath = Path.Combine(directory, "other.txt");
        await File.WriteAllTextAsync(path, "before", cancellationToken);
        await File.WriteAllTextAsync(otherPath, "other", cancellationToken);

        try
        {
            using var monitor = new ExternalFileChangeMonitor();
            var changed = new TaskCompletionSource<ExternalFileChangedEventArgs>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            var notifications = 0;
            monitor.FileChanged += (_, args) =>
            {
                if (string.Equals(args.FullPath, path, StringComparison.OrdinalIgnoreCase))
                {
                    Interlocked.Increment(ref notifications);
                    changed.TrySetResult(args);
                }
            };
            monitor.SetPaths([path]);

            await File.WriteAllTextAsync(path, "after one", cancellationToken);
            await File.WriteAllTextAsync(path, "after two", cancellationToken);
            // 対象更新で、既存ファイルに届く途中のデバウンス通知を取り消してはいけない。
            monitor.SetPaths([path, otherPath]);
            monitor.CheckForChanges();

            var args = await changed.Task.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken);
            await Task.Delay(400, cancellationToken);

            Assert.Equal(Path.GetFullPath(path), args.FullPath, StringComparer.OrdinalIgnoreCase);
            Assert.Equal(1, Volatile.Read(ref notifications));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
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
            using var monitor = new ExternalFileChangeMonitor();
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

    /// <summary>通知の静止時間（200 ms）は本体の固定値で、時計を差し替える口が無い。そのため通知を待つテストは実時間がかかる。</summary>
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
            using var monitor = new ExternalFileChangeMonitor();
            var reported = new System.Collections.Concurrent.ConcurrentQueue<string>();
            using var signal = new SemaphoreSlim(0);
            monitor.FileChanged += (_, args) =>
            {
                reported.Enqueue(args.FullPath);
                signal.Release();
            };
            monitor.SetPaths([removed]);
            monitor.SetPaths([kept]);

            // 残した側の通知が届いた時点で、外した側の通知はもう届いているはずの順序になる。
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
            using var monitor = new ExternalFileChangeMonitor();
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
