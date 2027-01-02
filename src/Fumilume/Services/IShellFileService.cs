namespace Fumilume.Services;

public enum ShellOperationOutcome
{
    Success,

    Cancelled,

    Failed,
}

public readonly record struct ShellTransfer(string Source, string Destination, bool MovedWhole = false);

public sealed record ShellOperationResult(
    ShellOperationOutcome Outcome,
    IReadOnlyList<ShellTransfer> Completed,
    string? ErrorMessage = null)
{
    public bool IsSuccess => Outcome == ShellOperationOutcome.Success;

    public bool IsCancelled => Outcome == ShellOperationOutcome.Cancelled;

    public bool IsFailed => Outcome == ShellOperationOutcome.Failed;

    public static ShellOperationResult Success(IReadOnlyList<ShellTransfer>? completed = null)
        => new(ShellOperationOutcome.Success, completed ?? []);

    public static ShellOperationResult Cancelled(IReadOnlyList<ShellTransfer>? completed = null)
        => new(ShellOperationOutcome.Cancelled, completed ?? []);

    public static ShellOperationResult Failed(string errorMessage, IReadOnlyList<ShellTransfer>? completed = null)
        => new(ShellOperationOutcome.Failed, completed ?? [], errorMessage);
}

public sealed record FileClipboardContent(IReadOnlyList<string> Paths, bool IsCut, long Token);

public sealed class PreparedClipboard(Func<Task<bool>> commit, Action? discard = null) : IDisposable
{
    private bool _finished;

    public Task<bool> CommitAsync()
    {
        _finished = true;
        return commit();
    }

    public void Dispose()
    {
        if (!_finished)
        {
            _finished = true;
            discard?.Invoke();
        }
    }
}

public interface IShellFileService
{
    bool CanShowProperties { get; }

    Task<ShellOperationResult> RenameAsync(string path, string newName);

    Task<ShellOperationResult> MoveToTrashAsync(IReadOnlyList<string> paths);

    Task<ShellOperationResult> TransferAsync(
        IReadOnlyList<string> sources, string destinationFolder, bool move, bool renameOnCollision);

    Task<ShellOperationResult> CreateFileAsync(string path);

    Task<ShellOperationResult> CreateFolderAsync(string path);

    Task<bool> SetFileClipboardAsync(IReadOnlyList<string> paths, bool isCut);

    Task<PreparedClipboard> PrepareFileClipboardAsync(IReadOnlyList<string> paths, bool isCut)
        => Task.FromResult(new PreparedClipboard(() => SetFileClipboardAsync(paths, isCut)));

    long ClipboardSequence => 0;

    Task<FileClipboardContent?> GetFileClipboardAsync();

    Task<bool> HasFileClipboardAsync();

    Task<bool> ClearFileClipboardIfUnchangedAsync(long token);

    ShellOperationResult Reveal(string path);

    ShellOperationResult OpenFolder(string folder);

    ShellOperationResult OpenTerminal(string folder);

    ShellOperationResult ShowProperties(string path);
}
