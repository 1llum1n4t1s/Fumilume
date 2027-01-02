using System.Buffers;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Fumilume.Services;

public sealed class SessionState
{
    [JsonRequired]
    public List<SessionTabState> Tabs { get; set; } = [];

    public int SelectedTabIndex { get; set; } = -1;

    public bool SettingsTabOpen { get; set; }

    public string? FolderPath { get; set; }

    public bool FolderTreeVisible { get; set; } = true;

    public double FolderTreeWidth { get; set; } = 240;

    public double SidebarSplitRatio { get; set; } = 0.5;
}

public static class SessionTabKinds
{
    public const string Document = "Document";
    public const string Pdf = "Pdf";
}

public sealed class SessionTabState
{
    public string Kind { get; set; } = SessionTabKinds.Document;

    public string? FilePath { get; set; }

    public string? UntitledName { get; set; }

    public bool IsModified { get; set; }

    public string? BufferFile { get; set; }

    public string Encoding { get; set; } = "Utf8";

    public string NewLine { get; set; } = "\r\n";

    public int CaretIndex { get; set; }

    public int SelectionStart { get; set; }

    public int SelectionLength { get; set; }

    public bool IsMarkdownPreview { get; set; }

    public bool IsCsvPreview { get; set; }

    public List<int> Bookmarks { get; set; } = [];

    public int PdfPage { get; set; } = 1;

    public double PdfPageOffset { get; set; }

    public double PdfZoom { get; set; }

    public string? PdfZoomMode { get; set; }

    public bool IsPinned { get; set; }

    public long? DiskLastWriteUtcTicks { get; set; }

    public long? DiskLength { get; set; }

    public string? DiskHash { get; set; }

    public string? ExactBufferFile { get; set; }

    [JsonIgnore]
    public string? Text { get; set; }

    [JsonIgnore]
    internal SessionBufferReadStatus BufferReadStatus { get; set; }

    internal SessionTabState Clone()
    {
        var clone = (SessionTabState)MemberwiseClone();
        clone.Bookmarks = Bookmarks is null ? [] : [.. Bookmarks];
        return clone;
    }
}

internal enum SessionBufferReadStatus
{
    None,
    Loaded,
    Missing,
    Unavailable,
}

internal readonly record struct SessionLoadResult(
    SessionState State,
    bool Failed,
    bool RecoveryDeferred = false);

internal readonly record struct RecoverySessionLoadResult(
    IReadOnlyList<SessionState> States,
    bool Deferred);

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(SessionState))]
internal sealed partial class SessionJsonContext : JsonSerializerContext;

public static partial class SessionStateService
{
    private static string SessionPath => Path.Combine(AppStoragePaths.Directory, "session.json");

    private static string RecoveryDirectory => Path.Combine(AppStoragePaths.Directory, "session-recovery");

    private static string BufferDirectory => Path.Combine(AppStoragePaths.Directory, "session");

    public static SessionState Load() => LoadWithStatus().State;

    internal static SessionLoadResult LoadWithStatus()
    {
        SessionState primary;
        var primaryFailed = false;
        try
        {
            primary = ReadSession(SessionPath, BufferDirectory);
        }
        catch (FileNotFoundException)
        {
            primary = new SessionState();
        }
        catch (DirectoryNotFoundException)
        {
            primary = new SessionState();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            AppLogger.For("Fumilume.SessionStateService").Warn("前回のセッションを読み込めませんでした。", ex);
            primary = new SessionState();
            primaryFailed = true;
        }

        var recovery = LoadRecoverySessions();
        if (recovery.Deferred)
        {
            return new SessionLoadResult(primary, primaryFailed, RecoveryDeferred: true);
        }

        return new SessionLoadResult(
            MergeSessions(primary, recovery.States),
            primaryFailed,
            RecoveryDeferred: false);
    }

    public static bool Save(SessionState state)
        => Save(state, clearRecovery: true);

    internal static bool Save(SessionState state, bool clearRecovery)
    {
        if (!SaveCore(state, SessionPath, BufferDirectory, "セッション"))
        {
            return false;
        }

        if (clearRecovery)
        {
            DeleteRecoveryDirectory(discarding: false);
        }

        RemoveUnusedBuffers(state, BufferDirectory);
        return true;
    }

    internal static bool SaveRecovery(SessionState state, bool replaceExisting)
    {
        var snapshotName = string.Create(
            CultureInfo.InvariantCulture,
            $"snapshot-{DateTime.UtcNow:yyyyMMddHHmmssfffffff}-{Guid.NewGuid():N}");
        var pending = Path.Combine(RecoveryDirectory, $".pending-{Guid.NewGuid():N}");
        var committed = Path.Combine(RecoveryDirectory, snapshotName);
        try
        {
            Directory.CreateDirectory(pending);
            WriteBuffers(state, pending);
            var json = JsonSerializer.Serialize(state, SessionJsonContext.Default.SessionState);
            AtomicFile.WriteAllText(Path.Combine(pending, "session.json"), json);
            Directory.Move(pending, committed);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            TryDeleteDirectory(pending, "未完成の回復用セッションを片付けられませんでした。");
            AppLogger.For("Fumilume.SessionStateService").Warn("回復用セッションを保存できませんでした。", ex);
            return false;
        }

        if (replaceExisting)
        {
            DeleteRecoverySnapshotsExcept(committed, discarding: false);
        }

        return true;
    }

    private static bool SaveCore(SessionState state, string destination, string bufferDirectory, string target)
    {
        try
        {
            WriteBuffers(state, bufferDirectory);
            var json = JsonSerializer.Serialize(state, SessionJsonContext.Default.SessionState);
            ReleaseReadOnly(destination);
            AtomicFile.WriteAllText(destination, json);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            AppLogger.For("Fumilume.SessionStateService").Warn($"{target}を保存できませんでした。", ex);
            return false;
        }
        return true;
    }

    public static void Clear()
    {
        TryDeleteFile(SessionPath, "セッションを削除できませんでした。");
        DeleteStoredBodies(BufferDirectory, used: [], "セッションの控えを削除できませんでした。");
        TryDeleteEmptyDirectory(BufferDirectory, "セッションの控えを削除できませんでした。");
        DeleteRecoveryDirectory(discarding: true);
    }

    private static SessionState ReadSession(string path, string bufferDirectory)
    {
        var parsed = JsonSerializer.Deserialize(
            File.ReadAllText(path),
            SessionJsonContext.Default.SessionState);
        if (parsed?.Tabs is null)
        {
            throw new JsonException("セッションのタブ一覧がありません。");
        }

        foreach (var tab in parsed.Tabs)
        {
            if (tab is null)
            {
                throw new JsonException("セッションに不正なタブがあります。");
            }

            var buffer = ReadBuffer(bufferDirectory, tab.BufferFile, exact: false);
            if (tab.ExactBufferFile is not null)
            {
                var exact = ReadBuffer(bufferDirectory, tab.ExactBufferFile, exact: true);
                if (exact.Status == SessionBufferReadStatus.Unavailable)
                {
                    buffer = exact;
                }
                else if (exact.Text is not null && (buffer.Text is null || IsLossyFormOf(buffer.Text, exact.Text)))
                {
                    buffer = exact;
                }
            }

            tab.Text = buffer.Text;
            tab.BufferReadStatus = buffer.Status;
        }

        return parsed;
    }

    private static RecoverySessionLoadResult LoadRecoverySessions()
    {
        string[] snapshots;
        try
        {
            snapshots = Directory.Exists(RecoveryDirectory)
                ? Directory.EnumerateDirectories(RecoveryDirectory, "snapshot-*")
                    .Where(path => SnapshotFolderName().IsMatch(Path.GetFileName(path)))
                    .Order(StringComparer.Ordinal)
                    .ToArray()
                : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLogger.For("Fumilume.SessionStateService").Warn("回復用セッションの一覧を読み込めませんでした。", ex);
            return new RecoverySessionLoadResult([], Deferred: true);
        }

        var states = new List<SessionState>(snapshots.Length);
        foreach (var snapshot in snapshots)
        {
            try
            {
                var list = Path.Combine(snapshot, "session.json");
                if (!Exists(list))
                {
                    continue;
                }

                var state = ReadSession(list, snapshot);
                if (state.Tabs.Any(tab => tab.BufferReadStatus == SessionBufferReadStatus.Unavailable))
                {
                    return new RecoverySessionLoadResult([], Deferred: true);
                }

                states.Add(state);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
            {
                AppLogger.For("Fumilume.SessionStateService").Warn(
                    $"回復用セッションを読み込めませんでした: {snapshot}",
                    ex);
                return new RecoverySessionLoadResult([], Deferred: true);
            }
        }

        return new RecoverySessionLoadResult(states, Deferred: false);
    }

    private static SessionState MergeSessions(SessionState primary, IReadOnlyList<SessionState> recoveries)
    {
        if (recoveries.Count == 0)
        {
            return primary;
        }

        var merged = new SessionState
        {
            Tabs = [.. primary.Tabs],
            SelectedTabIndex = primary.SelectedTabIndex,
            SettingsTabOpen = primary.SettingsTabOpen,
            FolderPath = primary.FolderPath,
            FolderTreeVisible = primary.FolderTreeVisible,
            FolderTreeWidth = primary.FolderTreeWidth,
            SidebarSplitRatio = primary.SidebarSplitRatio,
        };
        foreach (var recovery in recoveries)
        {
            var offset = merged.Tabs.Count;
            merged.Tabs.AddRange(recovery.Tabs);
            if (recovery.SelectedTabIndex >= 0 && recovery.SelectedTabIndex < recovery.Tabs.Count)
            {
                merged.SelectedTabIndex = offset + recovery.SelectedTabIndex;
            }

            merged.SettingsTabOpen |= recovery.SettingsTabOpen;
        }

        return merged;
    }

    private static bool Exists(string path)
    {
        try
        {
            File.GetAttributes(path);
            return true;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return false;
        }
    }

    private static void DeleteRecoveryDirectory(bool discarding)
    {
        if (!Directory.Exists(RecoveryDirectory))
        {
            return;
        }

        DeleteRecoverySnapshotsExcept(committed: null, discarding);
        TryDeleteEmptyDirectory(RecoveryDirectory, "古い回復用セッションを削除できませんでした。");
    }

    private static void DeleteRecoverySnapshotsExcept(string? committed, bool discarding)
    {
        try
        {
            foreach (var path in Directory.EnumerateDirectories(RecoveryDirectory))
            {
                if (SnapshotFolderName().IsMatch(Path.GetFileName(path))
                    && !string.Equals(path, committed, StringComparison.OrdinalIgnoreCase))
                {
                    DeleteRecoverySnapshot(path, discarding);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLogger.For("Fumilume.SessionStateService").Warn("古い回復用セッションを列挙できませんでした。", ex);
        }
    }

    private static void DeleteRecoverySnapshot(string path, bool discarding)
    {
        const string message = "古い回復用セッションを削除できませんでした。";
        try
        {
            var snapshot = new DirectoryInfo(path);
            if (snapshot.LinkTarget is not null)
            {
                ReleaseReadOnly(path);
                snapshot.Delete();
                return;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLogger.For("Fumilume.SessionStateService").Warn(message, ex);
            return;
        }

        if (TryDeleteFile(Path.Combine(path, "session.json"), message) || discarding)
        {
            DeleteStoredBodies(path, used: [], message);
            TryDeleteEmptyDirectory(path, message);
        }
    }

    private static void DeleteStoredBodies(string directory, HashSet<string> used, string message)
    {
        try
        {
            if (!Directory.Exists(directory))
            {
                return;
            }

            foreach (var path in Directory.EnumerateFiles(directory))
            {
                var name = Path.GetFileName(path);
                if (StoredBodyName().IsMatch(name) && !used.Contains(name))
                {
                    TryDeleteFile(path, message);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLogger.For("Fumilume.SessionStateService").Warn(message, ex);
        }
    }

    [GeneratedRegex(@"\A(?:tab-[0-9]+-[0-9a-f]{32}\.(?:txt|utf16)|\.fumilume-[0-9a-f]{32}\.tmp)\z")]
    private static partial Regex StoredBodyName();

    [GeneratedRegex(@"\A(?:snapshot-.+|\.pending)-[0-9a-f]{32}\z")]
    private static partial Regex SnapshotFolderName();

    private static void TryDeleteEmptyDirectory(string path, string message)
    {
        try
        {
            var directory = new DirectoryInfo(path);
            if (!directory.Exists)
            {
                return;
            }

            var linkedRoot = directory.LinkTarget is not null
                && (string.Equals(path, BufferDirectory, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(path, RecoveryDirectory, StringComparison.OrdinalIgnoreCase));
            if (!linkedRoot && (directory.LinkTarget is not null || !directory.EnumerateFileSystemInfos().Any()))
            {
                directory.Delete();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLogger.For("Fumilume.SessionStateService").Warn(message, ex);
        }
    }

    private static bool TryDeleteFile(string path, string message)
    {
        try
        {
            ReleaseReadOnly(path);
            File.Delete(path);
            return true;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLogger.For("Fumilume.SessionStateService").Warn(message, ex);
            return false;
        }
    }

    private static void ReleaseReadOnly(string path)
    {
        try
        {
            var attributes = File.GetAttributes(path);
            var changesTheLinkItself = OperatingSystem.IsWindows() || !attributes.HasFlag(FileAttributes.ReparsePoint);
            if (attributes.HasFlag(FileAttributes.ReadOnly) && changesTheLinkItself)
            {
                File.SetAttributes(path, attributes & ~FileAttributes.ReadOnly);
            }
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLogger.For("Fumilume.SessionStateService").Warn($"読み取り専用を外せませんでした: {path}", ex);
        }
    }

    private static void TryDeleteDirectory(string path, string message)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLogger.For("Fumilume.SessionStateService").Warn(message, ex);
        }
    }

    private static void WriteBuffers(SessionState state, string bufferDirectory)
    {
        for (var index = 0; index < state.Tabs.Count; index++)
        {
            var tab = state.Tabs[index];
            if (tab.Text is null)
            {
                if (!tab.IsModified)
                {
                    tab.BufferFile = null;
                    tab.ExactBufferFile = null;
                }

                continue;
            }

            var name = $"tab-{index}-{Guid.NewGuid():N}.txt";
            AtomicFile.WriteAllText(
                Path.Combine(bufferDirectory, name),
                tab.Text.StartsWith('\uFEFF') ? '\uFEFF' + tab.Text : tab.Text);
            tab.BufferFile = name;
            tab.ExactBufferFile = null;
            if (HasUnpairedSurrogate(tab.Text))
            {
                var exactName = Path.ChangeExtension(name, ".utf16");
                AtomicFile.WriteAllBytes(
                    Path.Combine(bufferDirectory, exactName),
                    MemoryMarshal.AsBytes(tab.Text.AsSpan()).ToArray(),
                    backupPath: null);
                tab.ExactBufferFile = exactName;
            }
        }
    }

    private static bool IsLossyFormOf(string lossy, string exact)
        => string.Equals(lossy, Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(exact)), StringComparison.Ordinal);

    private static string? DecodeExactBuffer(byte[] bytes)
        => bytes.Length % 2 == 0 ? new string(MemoryMarshal.Cast<byte, char>(bytes)) : null;

    private static string DecodeTextBuffer(byte[] bytes)
    {
        var text = Encoding.UTF8.GetString(bytes);
        return text.StartsWith("\uFEFF\uFEFF", StringComparison.Ordinal) ? text[1..] : text;
    }

    private static bool HasUnpairedSurrogate(ReadOnlySpan<char> text)
    {
        while (text.IndexOfAnyInRange('\uD800', '\uDFFF') is >= 0 and var index)
        {
            text = text[index..];
            if (Rune.DecodeFromUtf16(text, out _, out var consumed) != OperationStatus.Done)
            {
                return true;
            }

            text = text[consumed..];
        }

        return false;
    }

    private static (string? Text, SessionBufferReadStatus Status) ReadBuffer(
        string bufferDirectory,
        string? bufferFile,
        bool exact)
    {
        if (string.IsNullOrEmpty(bufferFile))
        {
            return (null, SessionBufferReadStatus.None);
        }

        string fileName;
        try
        {
            fileName = Path.GetFileName(bufferFile);
        }
        catch (ArgumentException ex)
        {
            throw new JsonException("セッションの控えファイル名が不正です。", ex);
        }

        if (!string.Equals(fileName, bufferFile, StringComparison.Ordinal) ||
            fileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            throw new JsonException("セッションの控えファイル名が不正です。");
        }

        var path = Path.Combine(bufferDirectory, fileName);
        try
        {
            var bytes = File.ReadAllBytes(path);
            var text = exact ? DecodeExactBuffer(bytes) : DecodeTextBuffer(bytes);
            return (text, text is null ? SessionBufferReadStatus.Missing : SessionBufferReadStatus.Loaded);
        }
        catch (FileNotFoundException)
        {
            return (null, SessionBufferReadStatus.Missing);
        }
        catch (DirectoryNotFoundException)
        {
            return (null, SessionBufferReadStatus.Missing);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLogger.For("Fumilume.SessionStateService").Warn($"未保存の内容を読み込めませんでした: {path}", ex);
            return (null, SessionBufferReadStatus.Unavailable);
        }
    }

    private static void RemoveUnusedBuffers(SessionState state, string bufferDirectory)
        => DeleteStoredBodies(
            bufferDirectory,
            state.Tabs
                .SelectMany(tab => new[] { tab.BufferFile, tab.ExactBufferFile })
                .OfType<string>()
                .ToHashSet(StringComparer.OrdinalIgnoreCase),
            "古いセッションの控えを片付けられませんでした。");
}
