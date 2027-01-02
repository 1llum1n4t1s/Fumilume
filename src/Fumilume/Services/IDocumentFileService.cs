using Fumilume.Models;

namespace Fumilume.Services;

public interface IDocumentFileService
{
    Task<TextDocumentContent> ReadAsync(string path, CancellationToken cancellationToken = default);

    Task WriteAsync(
        string path,
        TextDocumentContent content,
        bool createBackup = false,
        CancellationToken cancellationToken = default);

    Task<TextDocumentContent> ReadPreferringAsync(
        string path,
        DocumentEncoding preferred,
        CancellationToken cancellationToken = default)
        => ReadAsync(path, cancellationToken);

    Task<bool> DiskDiffersAsync(
        string path,
        string? diskHash,
        DiskStamp? recorded,
        CancellationToken cancellationToken = default)
        => Task.FromResult(false);

    Task<bool> IsSameItemAsync(string left, string right)
        => Task.FromResult(FileIdentity.IsSameItem(left, right));

    Task<PathResolution> ResolvePathAsync(string path)
        => path.Contains('~')
            ? Task.Run(() => FileNameRules.Resolve(path))
            : Task.FromResult(FileNameRules.Resolve(path));

    Task<ShellPathCheck> CheckShellPathsAsync(IReadOnlyList<string> paths)
        => Task.Run(() => ShellPathCheck.Of(paths));

    Task<string?> FindContainingAsync(string path, IReadOnlyList<string> folders)
        => Task.Run(() => folders.FirstOrDefault(
            folder => Directory.Exists(folder) && FileIdentity.IsSameOrInside(path, folder)));

    Task<IReadOnlyList<string>> BackupPathsAsync(string path)
        => Task.Run<IReadOnlyList<string>>(() => DocumentFileService.BackupPathsOf(path));

    Task<bool> FileExistsAsync(string path, CancellationToken cancellationToken = default)
        => Task.FromResult(File.Exists(path));

    Task<bool> DirectoryExistsAsync(string path, CancellationToken cancellationToken = default)
        => Task.FromResult(Directory.Exists(path));

    Task<long?> GetLengthAsync(string path, CancellationToken cancellationToken = default)
    {
        var info = new FileInfo(path);
        return Task.FromResult<long?>(info.Exists ? info.Length : null);
    }

    async Task<TextDocumentContent> WriteStampedAsync(
        string path,
        TextDocumentContent content,
        bool createBackup = false,
        CancellationToken cancellationToken = default)
    {
        await WriteAsync(path, content, createBackup, cancellationToken);
        return content with { DiskHash = null, DiskStamp = null, LinkStamp = null };
    }
}
