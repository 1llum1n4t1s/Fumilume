using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Fumilume.Models;

namespace Fumilume.Services;

public sealed class DocumentFileService : IDocumentFileService
{
    private const int DecodeRetryDelayMilliseconds = 40;
    private const int ReadRetryCount = 2;
    private const UnixFileMode AnyWriteMode =
        UnixFileMode.UserWrite | UnixFileMode.GroupWrite | UnixFileMode.OtherWrite;

    private readonly Action<string, string, string?> _replaceFile;
    private readonly Action<string, string> _moveFile;

    public DocumentFileService()
        : this(
            static (source, destination, backup) => File.Replace(source, destination, backup, ignoreMetadataErrors: true),
            static (source, destination) => File.Move(source, destination, overwrite: true))
    {
    }

    internal DocumentFileService(Action<string, string, string?> replaceFile, Action<string, string> moveFile)
    {
        _replaceFile = replaceFile;
        _moveFile = moveFile;
    }

    public Task<TextDocumentContent> ReadAsync(
        string path,
        CancellationToken cancellationToken = default)
        => Task.Run(() => ReadWithLinkStampAsync(path, preferred: null, cancellationToken), cancellationToken);

    public Task<TextDocumentContent> ReadPreferringAsync(
        string path,
        DocumentEncoding preferred,
        CancellationToken cancellationToken = default)
        => Task.Run(() => ReadWithLinkStampAsync(path, preferred, cancellationToken), cancellationToken);

    public Task<bool> DiskDiffersAsync(
        string path,
        string? diskHash,
        DiskStamp? recorded,
        CancellationToken cancellationToken = default)
        => CompareWithDiskAsync(path, diskHash, recorded, cancellationToken);

    internal static Task<bool> CompareWithDiskAsync(
        string path,
        string? diskHash,
        DiskStamp? recorded,
        CancellationToken cancellationToken)
        => Task.Run(
            async () =>
            {
                try
                {
                    if (diskHash is null)
                    {
                        return recorded is { } stamp
                            && DiskStamp.TryRead(path) is var current
                            && current != stamp
                            && ReadLinkStamp(path) != stamp
                            && File.GetAttributes(path) >= 0;
                    }

                    var stream = OpenShared(path, 65536);
                    await using var streamScope = stream.ConfigureAwait(false);
                    if (!diskHash.StartsWith(string.Create(CultureInfo.InvariantCulture, $"{stream.Length}:"), StringComparison.Ordinal))
                    {
                        return true;
                    }

                    var hash = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
                    return !diskHash.EndsWith(Convert.ToHexString(hash), StringComparison.Ordinal);
                }
                catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
                {
                    return false;
                }
            },
            cancellationToken);

    public Task<bool> IsSameItemAsync(string left, string right)
        => string.Equals(left, right, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(left, right, StringComparison.Ordinal)
                ? Task.Run(() => FileIdentity.IsSameItem(left, right))
                : Task.FromResult(FileIdentity.IsSameItem(left, right));

    public Task<bool> FileExistsAsync(string path, CancellationToken cancellationToken = default)
        => Task.Run(() => File.Exists(path), cancellationToken);

    public Task<bool> DirectoryExistsAsync(string path, CancellationToken cancellationToken = default)
        => Task.Run(() => Directory.Exists(path), cancellationToken);

    public Task<long?> GetLengthAsync(string path, CancellationToken cancellationToken = default)
        => Task.Run<long?>(
            () =>
            {
                try
                {
                    var info = new FileInfo(path);
                    return info.Exists ? info.Length : null;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
                {
                    return null;
                }
            },
            cancellationToken);

    private static FileStream OpenShared(string path, int bufferSize)
        => new(path, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete, bufferSize,
            FileOptions.Asynchronous | FileOptions.SequentialScan);

    private static DiskStamp ReadStamp(FileStream stream, long length)
        => new(File.GetLastWriteTimeUtc(stream.SafeFileHandle).Ticks, length);

    private static DiskStamp? ReadLinkStamp(string path)
    {
        try
        {
            var info = new FileInfo(path);
            return info.LinkTarget is null ? null : new DiskStamp(info.LastWriteTimeUtc.Ticks, info.Length);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    internal static string? HashOfSavedBytes(TextDocumentContent content)
    {
        try
        {
            var (preamble, body) = SavedBytesOf(content);
            return HashOfParts(preamble, body);
        }
        catch (EncoderFallbackException)
        {
            return null;
        }
    }

    private static (byte[] Preamble, byte[] Body) SavedBytesOf(TextDocumentContent content)
    {
        if (content.OriginalBytes is { } original)
        {
            return ([], original);
        }

        var encoder = DocumentEncodingService.GetEncoding(content.Encoding);
        return (encoder.GetPreamble(), encoder.GetBytes(NormalizeNewLines(content.Text, content.NewLine)));
    }

    private static string HashOfParts(byte[] preamble, byte[] body)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(preamble);
        hash.AppendData(body);
        return FormatDiskHash(preamble.Length + body.Length, hash.GetHashAndReset());
    }

    private static string FormatDiskHash(long length, byte[] hash)
        => string.Create(CultureInfo.InvariantCulture, $"{length}:{Convert.ToHexString(hash)}");

    internal Func<string, DiskStamp?> LinkStampOf { get; init; } = ReadLinkStamp;

    internal Func<CancellationToken, Task> WaitForAppend { get; init; } =
        static token => Task.Delay(DecodeRetryDelayMilliseconds, token);

    private async Task<TextDocumentContent> ReadWithLinkStampAsync(
        string path,
        DocumentEncoding? preferred,
        CancellationToken cancellationToken)
        => await ReadDecodedAsync(path, preferred, cancellationToken).ConfigureAwait(false) with
        {
            LinkStamp = LinkStampOf(path),
        };

    private async Task<TextDocumentContent> ReadDecodedAsync(
        string path,
        DocumentEncoding? preferred,
        CancellationToken cancellationToken)
    {
        var read = await ReadSharedBytesWithRetryAsync(path, cancellationToken).ConfigureAwait(false);
        try
        {
            var content = DecodeWithHash(read, preferred);
            if (content.Encoding is DocumentEncoding.ShiftJis or DocumentEncoding.EucJp
                && DocumentEncodingService.HasIncompleteUtf8Tail(read.Bytes))
            {
                await WaitForAppend(cancellationToken).ConfigureAwait(false);
                var retried = await ReadSharedBytesWithRetryAsync(path, cancellationToken).ConfigureAwait(false);
                return read.Bytes.AsSpan().SequenceEqual(retried.Bytes)
                    ? content
                    : DecodeWithHash(retried, preferred);
            }

            return content;
        }
        catch (InvalidDataException)
        {
            await WaitForAppend(cancellationToken).ConfigureAwait(false);
            var retried = await ReadSharedBytesWithRetryAsync(path, cancellationToken).ConfigureAwait(false);
            if (read.Bytes.AsSpan().SequenceEqual(retried.Bytes))
            {
                throw;
            }

            return DecodeWithHash(retried, preferred);
        }
    }

    private static TextDocumentContent DecodeWithHash((byte[] Bytes, DiskStamp Stamp) read, DocumentEncoding? preferred)
    {
        var content = preferred is { } encoding
            ? DocumentEncodingService.Decode(read.Bytes, encoding)
            : DocumentEncodingService.Decode(read.Bytes);
        return content with
        {
            DiskHash = FormatDiskHash(read.Bytes.Length, SHA256.HashData(read.Bytes)),
            DiskStamp = read.Stamp,
        };
    }

    private static async Task<(byte[] Bytes, DiskStamp Stamp)> ReadSharedBytesWithRetryAsync(
        string path,
        CancellationToken cancellationToken)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return await ReadSharedBytesAsync(path, cancellationToken).ConfigureAwait(false);
            }
            catch (IOException ex) when (attempt < ReadRetryCount && IsSharingViolation(ex))
            {
                await Task.Delay(20 * (attempt + 1), cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private static bool IsSharingViolation(IOException exception)
        => (exception.HResult & 0xFFFF) is 32 or 33;

    private static async Task<(byte[] Bytes, DiskStamp Stamp)> ReadSharedBytesAsync(
        string path,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var stream = OpenShared(path, 4096);
        await using var streamScope = stream.ConfigureAwait(false);
        var length = stream.Length;
        if (length > Array.MaxLength)
        {
            throw new IOException("ファイルが大きすぎるため読み込めませんでした。");
        }

        var stamp = ReadStamp(stream, length);
        var bytes = new byte[(int)length];
        var count = await stream.ReadAtLeastAsync(bytes, bytes.Length,
            throwOnEndOfStream: false, cancellationToken).ConfigureAwait(false);
        if (count < bytes.Length)
        {
            Array.Resize(ref bytes, count);
        }

        return (bytes, stamp);
    }

    public Task WriteAsync(
        string path,
        TextDocumentContent content,
        bool createBackup = false,
        CancellationToken cancellationToken = default)
        => WriteStampedAsync(path, content, createBackup, cancellationToken);

    public Task<TextDocumentContent> WriteStampedAsync(
        string path,
        TextDocumentContent content,
        bool createBackup = false,
        CancellationToken cancellationToken = default)
        => Task.Run(() => WriteCoreAsync(path, content, createBackup, cancellationToken), cancellationToken);

    private async Task<TextDocumentContent> WriteCoreAsync(
        string path,
        TextDocumentContent content,
        bool createBackup,
        CancellationToken cancellationToken)
    {
        var targetPath = ResolveWriteTarget(Path.GetFullPath(path));
        var directory = Path.GetDirectoryName(targetPath)
            ?? throw new InvalidOperationException("保存先のフォルダーを特定できません。");
        Directory.CreateDirectory(directory);

        var (preamble, body) = SavedBytesOf(content);

        var options = new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.Write,
            Share = FileShare.None,
            Options = FileOptions.Asynchronous,
        };
        UnixFileMode? originalMode = null;
        if (!OperatingSystem.IsWindows() && File.Exists(targetPath))
        {
            originalMode = File.GetUnixFileMode(targetPath);
            if ((originalMode.Value & AnyWriteMode) == 0)
            {
                throw new UnauthorizedAccessException($"書き込み権がありません: {targetPath}");
            }

            options.UnixCreateMode = originalMode;
        }

        var temporaryPath = CreateTemporaryPath(directory);
        var keepTemporary = false;
        DiskStamp stamp;
        try
        {
            var stream = new FileStream(temporaryPath, options);
            await using (stream.ConfigureAwait(false))
            {
                if (!OperatingSystem.IsWindows() && originalMode is { } mode)
                {
                    File.SetUnixFileMode(stream.SafeFileHandle, mode);
                }

                if (preamble.Length > 0)
                {
                    await stream.WriteAsync(preamble, cancellationToken).ConfigureAwait(false);
                }
                await stream.WriteAsync(body, cancellationToken).ConfigureAwait(false);

                stream.Flush(flushToDisk: true);
                stamp = ReadStamp(stream, stream.Length);
            }

            var existed = File.Exists(targetPath);
            try
            {
                ReplaceTarget(temporaryPath, targetPath, createBackup && existed ? BackupPathOf(targetPath) : null);
            }
            catch (Exception ex) when (existed && !File.Exists(targetPath) && File.Exists(temporaryPath))
            {
                keepTemporary = true;
                throw new IOException(
                    $"保存先を置き換えられませんでした。保存する内容は次のファイルに残っています: {temporaryPath}", ex);
            }
        }
        finally
        {
            if (!keepTemporary)
            {
                TryDeleteTemporaryFile(temporaryPath);
            }
        }

        return content with
        {
            DiskHash = HashOfParts(preamble, body),
            DiskStamp = stamp,
            LinkStamp = null,
        };
    }

    internal static IReadOnlyList<string> BackupPathsOf(string path)
    {
        try
        {
            var full = Path.GetFullPath(path);
            var target = ResolveWriteTarget(full);
            return string.Equals(target, full, StringComparison.Ordinal)
                ? [BackupPathOf(full)]
                : [target, BackupPathOf(target)];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [BackupPathOf(path)];
        }
    }

    private static string BackupPathOf(string targetPath) => targetPath + ".bak";

    private static string ResolveWriteTarget(string fullPath)
    {
        var info = new FileInfo(fullPath);
        return info.LinkTarget is null
            ? fullPath
            : info.ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? fullPath;
    }

    private static string CreateTemporaryPath(string directory)
        => Path.Combine(directory, $".fumilume-{Guid.NewGuid():N}.tmp");

    private void ReplaceTarget(string temporaryPath, string targetPath, string? backupPath)
    {
        if (TryReplace(temporaryPath, targetPath, backupPath))
        {
            return;
        }

        var stagedBackup = backupPath is null ? null : TryStageBackup(targetPath);
        try
        {
            if (backupPath is null || !TryReplace(temporaryPath, targetPath, backupPath: null))
            {
                _moveFile(temporaryPath, targetPath);
            }

            if (stagedBackup is not null)
            {
                TryPublishBackup(stagedBackup, backupPath!);
            }
        }
        finally
        {
            if (stagedBackup is not null)
            {
                TryDeleteTemporaryFile(stagedBackup);
            }
        }
    }

    private bool TryReplace(string temporaryPath, string targetPath, string? backupPath)
    {
        if (!OperatingSystem.IsWindows() || !File.Exists(targetPath))
        {
            return false;
        }

        try
        {
            _replaceFile(temporaryPath, targetPath, backupPath);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            AppLogger.For<DocumentFileService>().Warn($"ファイルを置換できないため別の手段を試します: {targetPath}", ex);
            return false;
        }
    }

    private static string? TryStageBackup(string targetPath)
    {
        if (!File.Exists(targetPath))
        {
            return null;
        }

        var stagedPath = CreateTemporaryPath(Path.GetDirectoryName(targetPath)!);
        try
        {
            File.Copy(targetPath, stagedPath);
            return stagedPath;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLogger.For<DocumentFileService>().Warn($"バックアップを作成できませんでした: {targetPath}.bak", ex);
            TryDeleteTemporaryFile(stagedPath);
            return null;
        }
    }

    private static void TryPublishBackup(string stagedPath, string backupPath)
    {
        try
        {
            File.Move(stagedPath, backupPath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLogger.For<DocumentFileService>().Warn($"バックアップを作成できませんでした: {backupPath}", ex);
        }
    }

    internal static void TryDeleteTemporaryFile(string temporaryPath)
    {
        try
        {
            if (File.Exists(temporaryPath))
            {
                File.SetAttributes(temporaryPath, FileAttributes.Normal);
                File.Delete(temporaryPath);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLogger.For<DocumentFileService>().Warn($"一時ファイルを削除できませんでした: {temporaryPath}", ex);
        }
    }

    public static string NormalizeNewLines(string text, string newLine)
    {
        if (newLine == "\n")
            return text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        if (newLine == "\r")
            return text.Replace("\r\n", "\r", StringComparison.Ordinal).Replace('\n', '\r');

        var replacement = newLine ?? string.Empty;
        var changed = false;
        long resultLength = text.Length;
        var position = 0;
        while (position < text.Length)
        {
            var relative = text.AsSpan(position).IndexOfAny('\r', '\n');
            if (relative < 0) break;
            var index = position + relative;
            var length = text[index] == '\r' && index + 1 < text.Length && text[index + 1] == '\n' ? 2 : 1;
            position = index + length;
            changed |= !text.AsSpan(index, length).SequenceEqual(replacement.AsSpan());
            resultLength += replacement.Length - length;
        }

        if (!changed) return text;
        if (resultLength > int.MaxValue) throw new OutOfMemoryException();
        return string.Create((int)resultLength, (Text: text, Replacement: replacement), static (destination, state) =>
        {
            var remaining = state.Text.AsSpan();
            var written = 0;
            while (!remaining.IsEmpty)
            {
                var index = remaining.IndexOfAny('\r', '\n');
                if (index < 0) break;
                remaining[..index].CopyTo(destination[written..]);
                written += index;
                state.Replacement.AsSpan().CopyTo(destination[written..]);
                written += state.Replacement.Length;
                var length = remaining[index] == '\r' && index + 1 < remaining.Length && remaining[index + 1] == '\n' ? 2 : 1;
                remaining = remaining[(index + length)..];
            }
            remaining.CopyTo(destination[written..]);
        });
    }
}
