using System.Runtime.InteropServices;

namespace Fumilume.Services;

public sealed class WindowsShellFileService : IShellFileService
{
    private readonly Func<nint>? _ownerWindow;
    private readonly bool _suppressShellUi;

    public WindowsShellFileService(Func<nint>? ownerWindow = null) => _ownerWindow = ownerWindow;

    internal WindowsShellFileService(Func<nint>? ownerWindow, bool suppressShellUi)
    {
        _ownerWindow = ownerWindow;
        _suppressShellUi = suppressShellUi;
    }

    public bool CanShowProperties => true;

    internal Func<string, bool> PathExists { get; init; } = Exists;

    internal Func<string, bool> FolderExists { get; init; } = Directory.Exists;

    public async Task<ShellOperationResult> RenameAsync(string path, string newName)
    {
        try
        {
            var trimmed = Path.TrimEndingDirectorySeparator(path);
            var parent = Path.GetDirectoryName(trimmed);
            var owner = Owner();
            if (parent is null || !await Task.Run(() => PathExists(trimmed)))
            {
                return ShellOperationResult.Failed($"「{path}」が見つかりません。");
            }

            var leaf = Path.GetFileName(trimmed);
            if (string.Equals(leaf, newName, StringComparison.Ordinal))
            {
                return ShellOperationResult.Success([new ShellTransfer(path, path)]);
            }

            var target = Path.Combine(parent, newName);
            var caseOnly = string.Equals(leaf, newName, StringComparison.OrdinalIgnoreCase);
            if (!caseOnly && await Task.Run(() => PathExists(target)))
            {
                return ShellOperationResult.Failed(FileNameRules.ExistsMessage(newName));
            }

            var sink = new WindowsFileOperationSink();
            var result = await WindowsFileOperation.RenameAsync(trimmed, newName, sink, owner, _suppressShellUi);
            return ToResult(result, RenameCompleted(sink, result.Outcome, new ShellTransfer(path, target, MovedWhole: true)));
        }
        catch (Exception ex)
        {
            return ShellOperationResult.Failed(ex.Message);
        }
    }

    internal static IReadOnlyList<ShellTransfer> RenameCompleted(
        WindowsFileOperationSink sink, ShellOperationOutcome outcome, ShellTransfer requested)
    {
        List<ShellTransfer> completed = [.. sink.Renamed, .. sink.Moved];
        return outcome == ShellOperationOutcome.Success && completed.Count == 0 ? [requested] : completed;
    }

    public async Task<ShellOperationResult> MoveToTrashAsync(IReadOnlyList<string> paths)
    {
        try
        {
            if (paths.Count == 0)
            {
                return ShellOperationResult.Success();
            }

            if (_suppressShellUi)
            {
                return ShellOperationResult.Failed("テスト用の抑止モードでは削除しない。");
            }

            var owner = Owner();
            var completed = new List<ShellTransfer>();
            var sink = new WindowsFileOperationSink();
            var result = await WindowsFileOperation.DeleteAsync(paths, false, sink, owner);
            await Task.Run(() => CollectDeleted(sink, completed));

            if (result.IsFailed)
            {
                var remaining = await Task.Run(() => paths.Where(Exists).ToList());
                if (remaining.Count > 0)
                {
                    var retrySink = new WindowsFileOperationSink();
                    result = await WindowsFileOperation.DeleteAsync(remaining, true, retrySink, owner);
                    await Task.Run(() => CollectDeleted(retrySink, completed));
                }
            }

            return ToResult(result, completed, paths);
        }
        catch (Exception ex)
        {
            return ShellOperationResult.Failed(ex.Message);
        }
    }

    public async Task<ShellOperationResult> TransferAsync(
        IReadOnlyList<string> sources, string destinationFolder, bool move, bool renameOnCollision)
    {
        try
        {
            if (sources.Count == 0)
            {
                return ShellOperationResult.Success();
            }

            var owner = Owner();
            if (!await Task.Run(() => FolderExists(destinationFolder)))
            {
                return ShellOperationResult.Failed($"「{destinationFolder}」が見つかりません。");
            }

            if (await Task.Run(() => sources.Any(source
                    => FolderExists(source) && IsInsideItself(destinationFolder, source))))
            {
                return ShellOperationResult.Failed("フォルダを自分自身またはその中へ移動・コピーすることはできません。");
            }

            var sink = new WindowsFileOperationSink();
            var result = await WindowsFileOperation.TransferAsync(
                sources, destinationFolder, move, renameOnCollision, sink, owner, _suppressShellUi);
            return ToResult(result, move ? sink.Moved : sink.Copied, sources);
        }
        catch (Exception ex)
        {
            return ShellOperationResult.Failed(ex.Message);
        }
    }

    public Task<ShellOperationResult> CreateFileAsync(string path)
        => Task.Run(() => Create(path, isDirectory: false));

    public Task<ShellOperationResult> CreateFolderAsync(string path)
        => Task.Run(() => Create(path, isDirectory: true));

    public Task<bool> SetFileClipboardAsync(IReadOnlyList<string> paths, bool isCut)
    {
        try
        {
            return Task.FromResult(WindowsFileClipboard.SetFiles(paths, isCut));
        }
        catch (Exception ex) when (ex is ExternalException or InvalidOperationException)
        {
            return Task.FromResult(false);
        }
    }

    public Task<FileClipboardContent?> GetFileClipboardAsync()
    {
        try
        {
            return Task.FromResult(WindowsFileClipboard.TryGetFiles());
        }
        catch (Exception ex) when (ex is ExternalException or InvalidOperationException)
        {
            return Task.FromResult<FileClipboardContent?>(null);
        }
    }

    public long ClipboardSequence => WindowsFileClipboard.Sequence();

    public Task<bool> HasFileClipboardAsync() => Task.FromResult(WindowsFileClipboard.HasFiles());

    public Task<bool> ClearFileClipboardIfUnchangedAsync(long token)
        => Task.FromResult(WindowsFileClipboard.ClearIfUnchanged(token));

    public ShellOperationResult Reveal(string path) => WindowsShellLauncher.Reveal(path);

    public ShellOperationResult OpenFolder(string folder) => WindowsShellLauncher.OpenFolder(folder);

    public ShellOperationResult OpenTerminal(string folder) => WindowsShellLauncher.OpenTerminal(folder);

    public ShellOperationResult ShowProperties(string path) => WindowsShellLauncher.ShowProperties(path, Owner());

    private nint Owner() => _ownerWindow?.Invoke() ?? 0;

    private static void CollectDeleted(WindowsFileOperationSink sink, List<ShellTransfer> completed)
    {
        completed.AddRange(sink.Deleted.Where(item => !Exists(item.Source)));
    }

    private static bool Exists(string path) => File.Exists(path) || Directory.Exists(path);

    private static ShellOperationResult ToResult(
        WindowsFileOperationResult result, IReadOnlyList<ShellTransfer> completed, IReadOnlyList<string>? requested = null)
    {
        var snapshot = completed.ToArray();
        return result.Outcome switch
        {
            ShellOperationOutcome.Cancelled => ShellOperationResult.Cancelled(snapshot),
            ShellOperationOutcome.Failed => ShellOperationResult.Failed(
                WindowsFileOperation.DescribeError(result.ErrorCode), snapshot),
            _ when requested is not null && !CoversAll(snapshot, requested) => ShellOperationResult.Cancelled(snapshot),
            _ => ShellOperationResult.Success(snapshot),
        };
    }

    internal static bool CoversAll(IReadOnlyList<ShellTransfer> completed, IReadOnlyList<string> requested)
    {
        var asked = requested.Select(FileNameRules.NormalizePath).ToHashSet(StringComparer.Ordinal);
        var done = completed
            .Select(item => FileNameRules.NormalizePath(item.Source))
            .ToHashSet(StringComparer.Ordinal);
        var respelled = done.Except(asked).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return asked.All(path => done.Contains(path) || respelled.Contains(path));
    }

    private static bool IsInsideItself(string destination, string source)
    {
        if (!FileNameRules.IsSameOrDescendant(destination, source))
        {
            return false;
        }

        var folder = FileNameRules.NormalizePath(source);
        return FileNameRules.NormalizePath(destination).StartsWith(folder, StringComparison.Ordinal)
            || FileIdentity.IsSameOrInside(destination, source);
    }

    private static ShellOperationResult Create(string path, bool isDirectory)
    {
        try
        {
            var parent = Path.GetDirectoryName(path);
            if (parent is null || !Directory.Exists(parent))
            {
                return ShellOperationResult.Failed($"「{parent}」が見つかりません。");
            }

            if (File.Exists(path) || Directory.Exists(path))
            {
                return ShellOperationResult.Failed(FileNameRules.ExistsMessage(Path.GetFileName(path)));
            }

            if (isDirectory)
            {
                Directory.CreateDirectory(path);
            }
            else
            {
                new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None).Dispose();
            }

            return ShellOperationResult.Success([new ShellTransfer(path, path)]);
        }
        catch (Exception ex)
        {
            return ShellOperationResult.Failed(ex.Message);
        }
    }
}
