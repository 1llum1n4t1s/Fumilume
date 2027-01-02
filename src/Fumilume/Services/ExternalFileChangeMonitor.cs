namespace Fumilume.Services;

public sealed class ExternalFileChangedEventArgs : EventArgs
{
    internal ExternalFileChangedEventArgs(string fullPath, long changeId)
    {
        FullPath = fullPath;
        ChangeId = changeId;
    }

    public string FullPath { get; }

    internal long ChangeId { get; }
}

public interface IExternalFileChangeMonitor : IDisposable
{
    event EventHandler<ExternalFileChangedEventArgs>? FileChanged;

    void SetPaths(IEnumerable<string> paths);

    void Acknowledge(ExternalFileChangedEventArgs change);

    void CheckForChanges();
}

internal sealed class ExternalFileChangeMonitor : IExternalFileChangeMonitor
{
    private const int MaximumIoThreads = 16;
    private static readonly TimeSpan DefaultQuietPeriod = TimeSpan.FromMilliseconds(200);
    private static readonly TimeSpan RepeatedFailureWindow = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan MaximumRetryDelay = TimeSpan.FromSeconds(30);

    private readonly TimeSpan _quietPeriod;
    private readonly Func<string, FileStamp> _readStamp;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly Func<TimeSpan, CancellationToken, Task> _quietDelay;
    private readonly Action<string>? _beforeProbe;
    private readonly IoLanes _lanes = new(MaximumIoThreads);
    private readonly object _gate = new();
    private readonly HashSet<string> _broken = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _unwatchable = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, WatchedFolder> _watchers =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, WatchedFolder> _parents =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, long> _failures = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, FileStamp> _stamps =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _targets =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, CancellationTokenSource> _pending =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _due = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _checks = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<long, DeliveredChange> _delivered = [];
    private HashSet<string> _paths = new(StringComparer.OrdinalIgnoreCase);
    private CancellationTokenSource? _retryWait;
    private long _nextChangeId;
    private int _retryCount;
    private bool _disposed;

    public event EventHandler<ExternalFileChangedEventArgs>? FileChanged;

    internal ExternalFileChangeMonitor(
        TimeSpan? quietPeriod = null,
        Func<string, FileStamp>? readStamp = null,
        Func<string, string>? resolveLink = null,
        Func<TimeSpan, CancellationToken, Task>? retryDelay = null,
        Action<string>? beforeProbe = null,
        Func<TimeSpan, CancellationToken, Task>? quietDelay = null)
    {
        _quietDelay = quietDelay ?? Task.Delay;
        _quietPeriod = quietPeriod ?? DefaultQuietPeriod;
        _readStamp = readStamp ?? (path => FileStamp.Read(path, resolveLink ?? DiskStamp.FinalTarget));
        _delay = retryDelay ?? Task.Delay;
        _beforeProbe = beforeProbe;
    }

    internal Task Settled => _lanes.Settled;

    internal object? WatcherFor(string directory)
    {
        lock (_gate)
        {
            return _watchers.GetValueOrDefault(directory)?.Watcher;
        }
    }

    public void SetPaths(IEnumerable<string> paths)
    {
        var normalized = paths
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            foreach (var path in _paths.Except(normalized, StringComparer.OrdinalIgnoreCase).ToArray())
            {
                CancelPending(path);
                _checks.Remove(path);
                _stamps.Remove(path);
                _targets.Remove(path);
                RemoveDelivered(path);
            }

            _paths = normalized;
            _retryCount = 0;
            _retryWait?.Cancel();
            _retryWait = null;
            RemoveUnneededWatchers();
            foreach (var directory in NeededDirectories())
            {
                PostFolder(directory);
            }

            foreach (var path in _paths.Where(path => !DirectoriesOf(path, null).Any()))
            {
                PostRead(path);
            }
        }
    }

    public void Acknowledge(ExternalFileChangedEventArgs change)
    {
        lock (_gate)
        {
            if (_disposed
                || !_delivered.Remove(change.ChangeId, out var delivered)
                || !_paths.Contains(delivered.Path))
            {
                return;
            }

            _stamps[delivered.Path] = delivered.Stamp;
        }
    }

    public void CheckForChanges() => _ = CheckForChangesAsync();

    internal Task CheckForChangesAsync()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return Task.CompletedTask;
            }

            foreach (var directory in NeededDirectories())
            {
                PostFolder(directory);
            }

            foreach (var path in _paths)
            {
                _checks.Add(path);
                PostRead(path);
            }

            return _lanes.Settled;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _retryWait?.Cancel();
            _retryWait = null;
            _broken.Clear();
            foreach (var path in _pending.Keys.ToArray())
            {
                CancelPending(path);
            }

            _paths.Clear();
            _checks.Clear();
            RemoveUnneededWatchers();
            _stamps.Clear();
            _targets.Clear();
            _delivered.Clear();
        }
    }

    private static string LaneOf(string path)
    {
        var directory = Path.GetDirectoryName(path) ?? path;
        var root = Path.GetPathRoot(path);
        if (!OperatingSystem.IsWindows() || string.IsNullOrEmpty(root))
        {
            return directory;
        }

        return root.StartsWith(@"\\", StringComparison.Ordinal) || IsNetworkDrive(root) ? root : directory;
    }

    private static bool IsNetworkDrive(string root)
    {
        try
        {
            return new DriveInfo(root).DriveType == DriveType.Network;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private void PostFolder(string directory)
        => _lanes.Post(LaneOf(Path.Join(directory, "_")), "folder:" + directory, () => EnsureWatched(directory));

    private void PostRead(string path)
        => _lanes.Post(LaneOf(path), "read:" + path, () => Read(path));

    private void Read(string path)
    {
        CancellationTokenSource? due;
        FileStamp? previous;
        bool recheck;
        lock (_gate)
        {
            if (_disposed || !_paths.Contains(path))
            {
                return;
            }

            due = _due.Remove(path) ? _pending.GetValueOrDefault(path) : null;
            previous = _stamps.TryGetValue(path, out var recorded) ? recorded : null;
            recheck = _checks.Remove(path) && _delivered.Values.Any(change =>
                string.Equals(change.Path, path, StringComparison.OrdinalIgnoreCase));
        }

        var current = _readStamp(path);

        var notify = false;
        EventHandler<ExternalFileChangedEventArgs>? handler = null;
        ExternalFileChangedEventArgs? change = null;
        lock (_gate)
        {
            if (_disposed || !_paths.Contains(path))
            {
                return;
            }

            var target = current.Target ?? path;
            if (!string.Equals(_targets.GetValueOrDefault(path, path), target, StringComparison.OrdinalIgnoreCase))
            {
                _targets[path] = target;
                RemoveUnneededWatchers();
                foreach (var directory in DirectoriesOf(path, target))
                {
                    PostFolder(directory);
                }
            }

            if (due is not null && _pending.TryGetValue(path, out var pending) && ReferenceEquals(pending, due))
            {
                CancelPending(path);
                var changeId = ++_nextChangeId;
                RemoveDelivered(path);
                _delivered[changeId] = new DeliveredChange(path, current);
                handler = FileChanged;
                change = new ExternalFileChangedEventArgs(path, changeId);
            }
            else if (!_stamps.TryGetValue(path, out var recorded))
            {
                _stamps[path] = current;
                notify = true;
            }
            else
            {
                notify = recorded == previous && (recheck || recorded != current);
            }
        }

        if (change is not null)
        {
            handler?.Invoke(this, change);
        }

        if (notify)
        {
            QueueNotification(path);
        }
    }

    private void EnsureWatched(string directory)
    {
        WatchedFolder? watched;
        WatchedFolder? watchedParent;
        lock (_gate)
        {
            if (_disposed || !NeededDirectories().Contains(directory))
            {
                return;
            }

            watched = _watchers.GetValueOrDefault(directory);
            watchedParent = _parents.GetValueOrDefault(directory);
        }

        _beforeProbe?.Invoke(directory);
        var folder = Probe(directory, watched, WatchFiles);
        var parent = Path.GetDirectoryName(directory) is { Length: > 0 } above
            ? Probe(above, watchedParent, path => WatchName(path, Path.GetFileName(directory)))
            : default;

        var discarded = new List<WatchedFolder>();
        lock (_gate)
        {
            var needed = !_disposed && NeededDirectories().Contains(directory);
            var rewatched = Apply(_watchers, directory, watched, folder, needed, discarded, RemoveWatcher);
            Apply(_parents, directory, watchedParent, parent, needed, discarded, RemoveParentWatcher);
            if (needed)
            {
                if (_watchers.ContainsKey(directory))
                {
                    _broken.Remove(directory);
                    _unwatchable.Remove(directory);
                }
                else
                {
                    if (folder.Failure is { } failure && _unwatchable.Add(directory))
                    {
                        AppLogger.For<ExternalFileChangeMonitor>().Warn(
                            $"フォルダーを監視できませんでした: {directory}", failure);
                    }

                    ScheduleRetry();
                }

                foreach (var path in _paths.Where(path => DirectoriesOf(path, _targets.GetValueOrDefault(path))
                             .Contains(directory, StringComparer.OrdinalIgnoreCase)
                             && (rewatched || watched is not null && !_watchers.ContainsKey(directory)
                                 || !_stamps.ContainsKey(path))))
                {
                    PostRead(path);
                }
            }
        }

        foreach (var item in discarded)
        {
            item.Watcher.Dispose();
        }
    }

    private static Probed Probe(string directory, WatchedFolder? watched, Func<string, FileSystemWatcher> watch)
    {
        if (!Directory.Exists(directory))
        {
            return new(true, null, new DirectoryNotFoundException(directory));
        }

        var identity = FileIdentity.TryRead(directory);
        if (watched is not null && watched.Identity == identity)
        {
            return default;
        }

        try
        {
            return new(true, new WatchedFolder(watch(directory), identity), null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return new(true, null, ex);
        }
    }

    private static bool Apply(
        Dictionary<string, WatchedFolder> watchers,
        string directory,
        WatchedFolder? seen,
        Probed probed,
        bool needed,
        List<WatchedFolder> discarded,
        Action<string> remove)
    {
        if (!probed.Replace)
        {
            return false;
        }

        if (needed && seen is not null && ReferenceEquals(watchers.GetValueOrDefault(directory), seen))
        {
            remove(directory);
        }

        if (probed.Folder is not { } created)
        {
            return false;
        }

        if (needed && watchers.TryAdd(directory, created))
        {
            return true;
        }

        discarded.Add(created);
        return false;
    }

    private FileSystemWatcher WatchFiles(string directory)
        => Start(directory, watcher =>
        {
            watcher.NotifyFilter = NotifyFilters.FileName
                | NotifyFilters.CreationTime
                | NotifyFilters.LastWrite
                | NotifyFilters.Size;
            watcher.Changed += OnFileChanged;
            watcher.Created += OnFileChanged;
            watcher.Deleted += OnFileChanged;
            watcher.Renamed += OnFileRenamed;
            watcher.Error += OnWatcherError;
        });

    private FileSystemWatcher WatchName(string parent, string name)
        => Start(parent, watcher =>
        {
            watcher.Filter = name;
            watcher.NotifyFilter = NotifyFilters.DirectoryName;
            watcher.Created += OnFolderNameChanged;
            watcher.Deleted += OnFolderNameChanged;
            watcher.Renamed += OnFolderNameChanged;
            watcher.Error += OnParentWatcherError;
        });

    private static FileSystemWatcher Start(string directory, Action<FileSystemWatcher> configure)
    {
        var watcher = new FileSystemWatcher(directory) { IncludeSubdirectories = false };
        try
        {
            configure(watcher);
            watcher.EnableRaisingEvents = true;
            return watcher;
        }
        catch
        {
            watcher.Dispose();
            throw;
        }
    }

    private static IEnumerable<string> DirectoriesOf(string path, string? target)
    {
        foreach (var file in new[] { path, target })
        {
            if (file is not null && Path.GetDirectoryName(file) is { Length: > 0 } directory)
            {
                yield return directory;
            }
        }
    }

    private HashSet<string> NeededDirectories()
        => _paths
            .SelectMany(path => DirectoriesOf(path, _targets.GetValueOrDefault(path)))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

    private void RemoveUnneededWatchers()
    {
        var needed = NeededDirectories();
        foreach (var directory in _watchers.Keys.Where(directory => !needed.Contains(directory)).ToArray())
        {
            RemoveWatcher(directory);
        }

        foreach (var directory in _parents.Keys.Where(directory => !needed.Contains(directory)).ToArray())
        {
            RemoveParentWatcher(directory);
        }

        _unwatchable.IntersectWith(needed);
        _broken.IntersectWith(needed);
    }

    private void RemoveWatcher(string directory)
    {
        if (!_watchers.Remove(directory, out var folder))
        {
            return;
        }

        var watcher = folder.Watcher;
        watcher.Changed -= OnFileChanged;
        watcher.Created -= OnFileChanged;
        watcher.Deleted -= OnFileChanged;
        watcher.Renamed -= OnFileRenamed;
        watcher.Error -= OnWatcherError;
        PostDispose(directory, watcher);
    }

    private void RemoveParentWatcher(string directory)
    {
        if (!_parents.Remove(directory, out var folder))
        {
            return;
        }

        var watcher = folder.Watcher;
        watcher.Created -= OnFolderNameChanged;
        watcher.Deleted -= OnFolderNameChanged;
        watcher.Renamed -= OnFolderNameChanged;
        watcher.Error -= OnParentWatcherError;
        PostDispose(directory, watcher);
    }

    private void PostDispose(string directory, FileSystemWatcher watcher)
        => _lanes.Post(LaneOf(Path.Join(directory, "_")), "dispose:" + Guid.NewGuid(), watcher.Dispose);

    private void RemoveDelivered(string path)
    {
        foreach (var changeId in _delivered
                     .Where(item => string.Equals(item.Value.Path, path, StringComparison.OrdinalIgnoreCase))
                     .Select(item => item.Key)
                     .ToArray())
        {
            _delivered.Remove(changeId);
        }
    }

    private void CancelPending(string path)
    {
        _due.Remove(path);
        if (_pending.Remove(path, out var pending))
        {
            pending.Cancel();
            pending.Dispose();
        }
    }

    private void OnFileChanged(object sender, FileSystemEventArgs args)
        => QueueNotification(args.FullPath);

    private void OnFileRenamed(object sender, RenamedEventArgs args)
    {
        QueueNotification(args.OldFullPath);
        QueueNotification(args.FullPath);
    }

    private void OnFolderNameChanged(object sender, FileSystemEventArgs args)
    {
        lock (_gate)
        {
            foreach (var item in _parents.Where(item => ReferenceEquals(item.Value.Watcher, sender)).ToArray())
            {
                PostFolder(item.Key);
            }
        }
    }

    private void OnParentWatcherError(object sender, ErrorEventArgs args)
    {
        lock (_gate)
        {
            foreach (var item in _parents.Where(item => ReferenceEquals(item.Value.Watcher, sender)).ToArray())
            {
                RemoveParentWatcher(item.Key);
            }
        }
    }

    private void OnWatcherError(object sender, ErrorEventArgs args)
    {
        AppLogger.For<ExternalFileChangeMonitor>().Warn(
            "ファイル監視の通知を取りこぼしたため、開いている文書を再確認します。",
            args.GetException());
        string[] paths;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            paths = [.. _paths];
            if (args.GetException() is not InternalBufferOverflowException
                && sender is FileSystemWatcher failed
                && _watchers.TryGetValue(failed.Path, out var current)
                && ReferenceEquals(current.Watcher, failed))
            {
                var directory = failed.Path;
                var now = Environment.TickCount64;
                var repeated = _failures.TryGetValue(directory, out var last)
                    && now - last < (RepeatedFailureWindow + RetryDelay(_retryCount)).TotalMilliseconds;
                _failures[directory] = now;
                RemoveWatcher(directory);
                _broken.Add(directory);
                if (repeated)
                {
                    ScheduleRetry();
                }
                else
                {
                    _retryCount = 0;
                    PostFolder(directory);
                }
            }
        }

        foreach (var path in paths)
        {
            QueueNotification(path);
        }
    }

    private static TimeSpan RetryDelay(int count)
        => TimeSpan.FromTicks(Math.Min(
            RepeatedFailureWindow.Ticks << Math.Min(count, 10), MaximumRetryDelay.Ticks));

    private void ScheduleRetry()
    {
        if (_disposed || _retryWait is not null || _broken.Count == 0)
        {
            return;
        }

        _retryWait = new CancellationTokenSource();
        _ = RetryAsync(RetryDelay(_retryCount++), _retryWait, _retryWait.Token);
    }

    private async Task RetryAsync(TimeSpan delay, CancellationTokenSource wait, CancellationToken token)
    {
        await _delay(delay, token).ConfigureAwait(ConfigureAwaitOptions.ForceYielding | ConfigureAwaitOptions.SuppressThrowing);
        lock (_gate)
        {
            if (!ReferenceEquals(_retryWait, wait))
            {
                return;
            }

            _retryWait = null;
            foreach (var directory in _broken)
            {
                PostFolder(directory);
            }
        }

        wait.Dispose();
    }

    private void QueueNotification(string changedPath)
    {
        var queued = new List<(string Path, CancellationTokenSource Source, CancellationToken Token)>();
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            foreach (var path in _paths.Where(path =>
                         string.Equals(path, changedPath, StringComparison.OrdinalIgnoreCase)
                         || string.Equals(
                             _targets.GetValueOrDefault(path), changedPath, StringComparison.OrdinalIgnoreCase)))
            {
                CancelPending(path);
                var cancellation = new CancellationTokenSource();
                _pending[path] = cancellation;
                queued.Add((path, cancellation, cancellation.Token));
            }
        }

        foreach (var (path, source, token) in queued)
        {
            _ = NotifyAfterQuietPeriodAsync(path, source, token);
        }
    }

    private async Task NotifyAfterQuietPeriodAsync(
        string path, CancellationTokenSource cancellation, CancellationToken token)
    {
        await _quietDelay(_quietPeriod, token).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        lock (_gate)
        {
            if (_disposed
                || !_pending.TryGetValue(path, out var current)
                || !ReferenceEquals(current, cancellation))
            {
                return;
            }

            _due.Add(path);
            PostRead(path);
        }
    }

    private readonly record struct Probed(bool Replace, WatchedFolder? Folder, Exception? Failure);

    internal readonly record struct FileStamp(bool Exists, long Length, DateTime LastWriteUtc, string? Target = null)
    {
        public static FileStamp Read(string path, Func<string, string> resolveLink)
        {
            try
            {
                var target = resolveLink(path);
                var info = new FileInfo(target);
                return info.Exists
                    ? new FileStamp(true, info.Length, info.LastWriteTimeUtc, target)
                    : new FileStamp(false, 0, default, target);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return default;
            }
        }
    }

    private sealed record WatchedFolder(FileSystemWatcher Watcher, FileIdentity? Identity);

    private readonly record struct DeliveredChange(string Path, FileStamp Stamp);
}
