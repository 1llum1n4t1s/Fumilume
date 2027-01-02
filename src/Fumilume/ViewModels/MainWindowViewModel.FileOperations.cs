using Fumilume.Models;
using Fumilume.Services;

namespace Fumilume.ViewModels;

public sealed partial class MainWindowViewModel
{
    private sealed record ClosedPdfState(
        string Path,
        int Index,
        bool IsPinned,
        bool IsPreview,
        PdfZoomMode ZoomMode,
        double Zoom,
        int PageIndex,
        double Fraction)
    {
        public string Target { get; set; } = Path;

        public bool Reopening { get; set; }
    }

    private sealed record ShellClosedPdfs(
        List<ClosedPdfState> States,
        DocumentViewModel? Filler,
        WorkspaceTabViewModel? StandIn,
        WorkspaceTabViewModel? SelectedBefore);

    private ShellClosedPdfs? _closedForShell;

    private readonly HashSet<string> _pendingPathOperations = new(StringComparer.Ordinal);

    private sealed class TrackedPath(string path, bool guardsContent = false, bool follows = false)
    {
        public string Path { get; private set; } = path;

        public bool Moved { get; private set; }

        private bool Deleted { get; set; }

        public string? Current => Moved || Deleted ? null : Path;

        public void Mark(ShellChange change)
        {
            if (Current is null)
            {
                return;
            }

            if (follows && change.Remap.TryFollow(Path, out var rebased))
            {
                Deleted = rebased.Length == 0;
                Path = Deleted ? Path : rebased;
            }
            else if (change.Remap.TryRebase(Path, out rebased))
            {
                Deleted = rebased.Length == 0;
                Moved = !Deleted;
            }
            else if (guardsContent && change.ArrivesUnder(Path))
            {
                Moved = true;
            }
        }
    }

    private sealed class ShellChange
    {
        private readonly Dictionary<string, HashSet<(string Level, string? SourceLevel)>> _arrivedFromOutside =
            new(StringComparer.OrdinalIgnoreCase);

        public ShellChange(PathRemap remap, IEnumerable<ShellTransfer> arrivals)
        {
            Remap = remap;
            foreach (var arrival in arrivals)
            {
                Index(
                    FileNameRules.NormalizePath(arrival.Source),
                    FileNameRules.NormalizePath(arrival.Destination));
            }
        }

        public PathRemap Remap { get; }

        public bool ArrivesUnder(string path)
        {
            var normalized = FileNameRules.NormalizePath(path);
            return _arrivedFromOutside.TryGetValue(normalized, out var spellings)
                && spellings.Any(item => Remap.Cases?.Separates(item.Level, normalized) != true
                    && (item.SourceLevel is null || Remap.Cases?.Separates(item.SourceLevel, normalized) == true));
        }

        private void Index(string source, string destination)
        {
            for (var level = destination; level is { Length: > 0 }; level = Path.GetDirectoryName(level))
            {
                var sourceLevel = IsAtOrUnder(source, level) ? source[..level.Length] : null;
                if (string.Equals(level, sourceLevel, StringComparison.Ordinal))
                {
                    return;
                }

                if (!_arrivedFromOutside.TryGetValue(level, out var spellings))
                {
                    _arrivedFromOutside[level] = spellings = [];
                }

                spellings.Add((level, sourceLevel));
            }
        }

        private static bool IsAtOrUnder(string path, string level)
            => path.StartsWith(level, StringComparison.OrdinalIgnoreCase)
                && (path.Length == level.Length
                    || Path.EndsInDirectorySeparator(level)
                    || path[level.Length] == Path.DirectorySeparatorChar);
    }

    private readonly HashSet<TrackedPath> _trackedPaths = [];

    private readonly List<List<ShellChange>> _changesDuringReads = [];

    private readonly CancellationTokenSource _shellClosing = new();

    private Task _clipboardTurn = Task.CompletedTask;

    private sealed record CopyResult(FileClipboardContent? Content, bool Superseded);

    private sealed record CopyRequest(string Path, Task<CopyResult> Completion);

    private CopyRequest? _latestCopy;

    private int _copyNumber;

    private long _expectedSequence;

    private long? _ownWriteBase;

    private bool IsClipboardLeftToUs
        => ShellFiles.ClipboardSequence == _expectedSequence || _ownWriteBase == _expectedSequence;

    private async Task RunInShellOrderAsync(
        string key,
        string label,
        string description,
        string path,
        bool takesTarget,
        bool promptsFirst,
        Func<string?, Work, Task<Func<Task>?>> body)
    {
        if (!_pendingPathOperations.Add(key))
        {
            StatusMessage = $"{label}は実行中です";
            return;
        }

        var tracked = Track(path, guardsContent: takesTarget);
        await QueueShellAsync(
            description,
            tracked,
            takesTarget ? () => Current([tracked]) : () => [],
            promptsFirst,
            () => _pendingPathOperations.Remove(key),
            body);
    }

    private async Task QueueShellAsync(
        string description,
        TrackedPath tracked,
        Func<IEnumerable<string>> targets,
        bool promptsFirst,
        Action release,
        Func<string?, Work, Task<Func<Task>?>> body)
    {
        Func<Task>? after = null;
        try
        {
            await WaitForInitializationAsync();
            using var work = AcceptShell(description, targets);
            if (!_shellClosing.IsCancellationRequested
                && await (promptsFirst ? work.ShellTurnAsync() : work.TurnAsync()))
            {
                _trackedPaths.Remove(tracked);
                after = tracked.Moved
                    ? () => ShowMovedAsync(tracked.Path)
                    : await body(tracked.Current, work);
            }
        }
        finally
        {
            _trackedPaths.Remove(tracked);
            release();
        }

        if (after is not null)
        {
            await after();
        }
    }

    private Work AcceptShell(string description, Func<IEnumerable<string>> targets)
        => Order.Accept(
            WorkKind.Shell,
            description,
            null,
            targets,
            notice: earlier => $"{description}は、{earlier.Description}の完了を待っています");

    private async Task<bool> WaitUnlessClosingAsync(Task earlier, string notice)
    {
        if (!earlier.IsCompleted)
        {
            StatusMessage = notice;
            try
            {
                await earlier.WaitAsync(_shellClosing.Token);
            }
            catch (OperationCanceledException)
            {
                return false;
            }

            if (string.Equals(StatusMessage, notice, StringComparison.Ordinal))
            {
                StatusMessage = string.Empty;
            }
        }

        return !_shellClosing.IsCancellationRequested;
    }

    private static string DescribeShellOperation(string path, string label)
        => $"{Path.GetFileName(Path.TrimEndingDirectorySeparator(path))}{label}";

    internal void AbandonWaitingShellOperations()
    {
        _shellClosing.Cancel();
        Order.WithdrawWaiting(WorkKind.Shell);
    }

    private TrackedPath Track(string path, bool guardsContent = false, bool follows = false)
    {
        var tracked = new TrackedPath(path, guardsContent, follows);
        _trackedPaths.Add(tracked);
        return tracked;
    }

    private async Task<T> InClipboardOrderAsync<T>(Func<Task<T>> action)
    {
        var previous = _clipboardTurn;
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _clipboardTurn = done.Task;
        try
        {
            if (!previous.IsCompleted)
            {
                await previous;
            }

            return await action();
        }
        finally
        {
            done.SetResult();
        }
    }

    private async Task<bool> ExistsOnDiskAsync(string path)
        => await _files.FileExistsAsync(path) || await _files.DirectoryExistsAsync(path);

    private async Task<string> ResolvedPathAsync(string path)
        => (await _files.ResolvePathAsync(path)).FullPath;

    private async Task<bool> RequireExistingAsync(string path)
    {
        if (await ExistsOnDiskAsync(path))
        {
            return true;
        }

        await ShowMissingAsync(path);
        return false;
    }

    private Task ShowMissingAsync(string path)
        => _dialogs.ShowErrorAsync("見つかりません", $"{Path.GetFileName(path)} が見つかりません。");

    private Task ShowMovedAsync(string path)
        => _dialogs.ShowErrorAsync("中止しました", $"{Path.GetFileName(path)} は先の操作で場所か中身が変わったため中止しました。");

    private Task ShowMissingFolderAsync(string folder)
        => _dialogs.ShowErrorAsync("見つかりません", $"フォルダ {Path.GetFileName(folder)} が見つかりません。");

    public bool CanOperateOnTabFile(WorkspaceTabViewModel tab)
        => GetTabFilePath(tab) is not null;

    public bool CanShowTabProperties(WorkspaceTabViewModel tab)
        => ShellFiles.CanShowProperties && CanOperateOnTabFile(tab);

    public bool CanRenameNode(FolderTreeNode node) => CanModifyNode(node);

    public bool CanCutNode(FolderTreeNode node) => CanModifyNode(node);

    public bool CanDeleteNode(FolderTreeNode node) => CanModifyNode(node);

    public bool CanCopyNode(FolderTreeNode node)
        => !node.IsPlaceholder && !FileNameRules.IsFileSystemRoot(node.FullPath);

    public bool CanUseNodePath(FolderTreeNode node) => !node.IsPlaceholder;

    public bool CanShowNodeProperties(FolderTreeNode node)
        => ShellFiles.CanShowProperties && !node.IsPlaceholder;

    public bool CanPasteIntoNode(FolderTreeNode node, bool clipboardHasFiles)
        => clipboardHasFiles && !node.IsPlaceholder && node.IsDirectory;

    private bool CanModifyNode(FolderTreeNode node)
        => !node.IsPlaceholder
            && !FolderRoots.Contains(node)
            && !ComputerRoots.Contains(node)
            && !FileNameRules.IsFileSystemRoot(node.FullPath);

    public Task RenameTabFileAsync(WorkspaceTabViewModel tab)
        => OnTabFileAsync(tab, RenamePathAsync);

    public Task DeleteTabFileAsync(WorkspaceTabViewModel tab)
        => OnTabFileAsync(tab, DeletePathAsync);

    public Task CutTabFileAsync(WorkspaceTabViewModel tab)
        => OnTabFileAsync(tab, path => SetClipboardAsync(path, isCut: true));

    public Task CopyTabFileAsync(WorkspaceTabViewModel tab)
        => OnTabFileAsync(tab, path => SetClipboardAsync(path, isCut: false));

    public Task CopyTabFilePathAsync(WorkspaceTabViewModel tab)
        => GetTabFilePath(tab) is { } path ? CopyPathTextAsync(path) : Task.CompletedTask;

    public Task RevealTabFileAsync(WorkspaceTabViewModel tab)
        => OnTabFileAsync(tab, RevealPathAsync);

    public Task OpenTerminalForTabAsync(WorkspaceTabViewModel tab)
        => GetTabFilePath(tab) is { } path ? OpenTerminalAtAsync(path) : Task.CompletedTask;

    public Task ShowTabPropertiesAsync(WorkspaceTabViewModel tab)
        => CanShowTabProperties(tab) ? ShowPropertiesOfAsync(GetTabFilePath(tab)!) : Task.CompletedTask;

    public Task RenameNodeAsync(FolderTreeNode node)
        => CanRenameNode(node) ? RenamePathAsync(node.FullPath) : Task.CompletedTask;

    public Task DeleteNodeAsync(FolderTreeNode node)
        => CanDeleteNode(node) ? DeletePathAsync(node.FullPath) : Task.CompletedTask;

    public Task CutNodeAsync(FolderTreeNode node)
        => CanCutNode(node) ? SetClipboardAsync(node.FullPath, isCut: true) : Task.CompletedTask;

    public Task CopyNodeAsync(FolderTreeNode node)
        => CanCopyNode(node) ? SetClipboardAsync(node.FullPath, isCut: false) : Task.CompletedTask;

    public Task CopyNodePathAsync(FolderTreeNode node)
        => CanUseNodePath(node) ? CopyPathTextAsync(node.FullPath) : Task.CompletedTask;

    public Task PasteIntoNodeAsync(FolderTreeNode node)
        => !node.IsPlaceholder && node.IsDirectory ? PasteIntoFolderAsync(node.FullPath) : Task.CompletedTask;

    public Task CreateFileForNodeAsync(FolderTreeNode node)
        => !node.IsPlaceholder && FolderOf(node) is { } folder ? CreateItemAsync(folder, isFolder: false) : Task.CompletedTask;

    public Task CreateFolderForNodeAsync(FolderTreeNode node)
        => !node.IsPlaceholder && FolderOf(node) is { } folder ? CreateItemAsync(folder, isFolder: true) : Task.CompletedTask;

    private static string? FolderOf(FolderTreeNode node)
        => node.IsDirectory ? node.FullPath : Path.GetDirectoryName(node.FullPath);

    public Task RevealNodeAsync(FolderTreeNode node)
        => CanUseNodePath(node)
            ? node.IsDirectory ? OpenFolderInShellAsync(node.FullPath) : RevealPathAsync(node.FullPath)
            : Task.CompletedTask;

    public Task OpenTerminalForNodeAsync(FolderTreeNode node)
        => CanUseNodePath(node) ? OpenTerminalAtAsync(node.FullPath) : Task.CompletedTask;

    public Task ShowNodePropertiesAsync(FolderTreeNode node)
        => CanShowNodeProperties(node) ? ShowPropertiesOfAsync(node.FullPath) : Task.CompletedTask;

    private Task OnTabFileAsync(WorkspaceTabViewModel tab, Func<string, Task> action)
        => CanOperateOnTabFile(tab) ? action(GetTabFilePath(tab)!) : Task.CompletedTask;

    internal async Task RenamePathAsync(string path)
    {
        if (await RefuseKnownPathAsync(path))
        {
            return;
        }

        await RunInShellOrderAsync(
            "rename:" + path,
            "名前の変更",
            DescribeShellOperation(path, " の名前の変更"),
            path,
            takesTarget: true,
            promptsFirst: true,
            (current, work) => current is null
                ? Task.FromResult<Func<Task>?>(() => ShowMissingAsync(path))
                : RenameInTurnAsync(current, work));
    }

    private async Task<Func<Task>?> RenameInTurnAsync(string path, Work work)
    {
        var parent = Path.GetDirectoryName(path);
        if (parent is null || FileNameRules.IsFileSystemRoot(path))
        {
            return null;
        }

        if (!await ExistsOnDiskAsync(path))
        {
            return () => ShowMissingAsync(path);
        }

        var current = Path.GetFileName(path);
        var input = await _dialogs.PromptTextAsync("名前の変更", $"{current} の新しい名前を入力してください。", current);
        if (input is null || string.Equals(input, current, StringComparison.Ordinal))
        {
            return null;
        }

        var name = FileNameRules.Normalize(input);
        if (string.Equals(name, current, StringComparison.Ordinal))
        {
            return null;
        }

        var target = Path.Combine(parent, name);
        var error = FileNameRules.Validate(name) ?? await FindNameConflictAsync(target, name, path);
        if (error is not null)
        {
            return () => _dialogs.ShowErrorAsync("名前を変更できません", error);
        }

        var selection = CaptureTreeSelection();
        var wasSelected = string.Equals(selection.Selected, path, StringComparison.Ordinal);
        var result = await RunShellStepAsync(
            work, [path], [target], () => ShellFiles.RenameAsync(path, name), detachPdfs: true, remapTabs: true,
            refuse: () => IsAnotherTabOpenUnder(target, path) ? FileNameRules.ExistsMessage(name) : null);
        var renamed = result.IsSuccess ? Track(target, follows: true) : null;
        return async () =>
        {
            try
            {
                await ReportAsync("名前を変更できません", result, $"{name} に名前を変更しました");
                var reselect = wasSelected && IsUndisturbed(selection);
                await RefreshFolderAsync();
                if (reselect && renamed?.Current is { } current)
                {
                    await SelectCreatedNodeAsync(selection, current);
                }
            }
            finally
            {
                if (renamed is not null)
                {
                    _trackedPaths.Remove(renamed);
                }
            }
        };
    }

    internal async Task DeletePathAsync(string path)
    {
        if (await RefuseKnownPathAsync(path))
        {
            return;
        }

        await RunInShellOrderAsync(
            "delete:" + path,
            "削除",
            DescribeShellOperation(path, " の削除"),
            path,
            takesTarget: true,
            promptsFirst: false,
            (current, work) => current is null
                ? Task.FromResult<Func<Task>?>(() => ShowMissingAsync(path))
                : DeleteInTurnAsync(current, work));
    }

    private async Task<Func<Task>?> DeleteInTurnAsync(string path, Work work)
    {
        if (FileNameRules.IsFileSystemRoot(path))
        {
            return null;
        }

        if (!await ExistsOnDiskAsync(path))
        {
            return () => ShowMissingAsync(path);
        }

        var result = await RunShellStepAsync(
            work, [path], [], () => ShellFiles.MoveToTrashAsync([path]), detachPdfs: true, remapTabs: true);
        return async () =>
        {
            var keptEdits = Documents.Any(document => document.IsModified && document.FilePath is { } tabPath
                && FileNameRules.IsSameOrDescendant(tabPath, path));
            await ReportAsync("削除できません", result, keptEdits ? null : $"{Path.GetFileName(path)} を削除しました");
            await RefreshFolderAsync();
        };
    }

    internal async Task SetClipboardAsync(string path, bool isCut)
    {
        if (await RefuseKnownPathAsync(path) || FileNameRules.IsFileSystemRoot(path) && isCut)
        {
            return;
        }

        if (_ownWriteBase is not null)
        {
            _copiedDuringOwnWrite = ShellFiles.ClipboardSequence;
        }

        _expectedSequence = _ownWriteBase ?? ShellFiles.ClipboardSequence;
        var completion = StoreCopyAsync(++_copyNumber, path, isCut);
        _latestCopy = new CopyRequest(path, completion);
        var result = await completion;
        if (result.Superseded)
        {
            return;
        }

        if (result.Content is not null)
        {
            StatusMessage = isCut
                ? $"{Path.GetFileName(path)} を切り取りました"
                : $"{Path.GetFileName(path)} をコピーしました";
        }
        else
        {
            await _dialogs.ShowErrorAsync("クリップボードへ入れられません", "ファイルをクリップボードへ入れられませんでした。");
        }
    }

    private async Task<CopyResult> StoreCopyAsync(int number, string path, bool isCut)
    {
        var wanted = new FileClipboardContent([path], isCut, 0);
        try
        {
            using var prepared = await ShellFiles.PrepareFileClipboardAsync([path], isCut);
            return await InClipboardOrderAsync(async () =>
            {
                if (number == _copyNumber
                    && !IsClipboardLeftToUs
                    && ShellFiles.ClipboardSequence == _sequenceAfterFailedWrite)
                {
                    return new CopyResult(null, Superseded: false);
                }

                if (number != _copyNumber || !IsClipboardLeftToUs)
                {
                    return new CopyResult(wanted with { Token = -number }, Superseded: true);
                }

                if (!await WriteOwnClipboardAsync(prepared.CommitAsync))
                {
                    return new CopyResult(null, Superseded: false);
                }

                var stored = await ShellFiles.GetFileClipboardAsync();
                var token = stored is { Paths: [var only] } && FileNameRules.ArePathsEqual(only, path)
                    ? stored.Token
                    : 0;
                return new CopyResult(wanted with { Token = token }, Superseded: false);
            });
        }
        catch (Exception ex)
        {
            AppLogger.For<MainWindowViewModel>().Warn("ファイルをクリップボードへ入れられませんでした。", ex);
            return new CopyResult(null, Superseded: false);
        }
    }

    private async Task<bool> WriteOwnClipboardAsync(Func<Task<bool>> write)
    {
        var before = ShellFiles.ClipboardSequence;
        _ownWriteBase = before;
        _copiedDuringOwnWrite = null;
        var written = false;
        try
        {
            written = await write();
            return written;
        }
        finally
        {
            _ownWriteBase = null;
            if (_expectedSequence == before)
            {
                _expectedSequence = written ? ShellFiles.ClipboardSequence : _copiedDuringOwnWrite ?? before;
            }

            if (!written && ShellFiles.ClipboardSequence != before)
            {
                _sequenceAfterFailedWrite = ShellFiles.ClipboardSequence;
            }
        }
    }

    private long? _copiedDuringOwnWrite;

    private long? _sequenceAfterFailedWrite;

    private sealed record PasteInput(FileClipboardContent? Content, IReadOnlyList<TrackedPath> Sources);

    private async Task<PasteInput> TakePasteInputAsync(CopyRequest? pending)
    {
        if (pending is not null)
        {
            var source = Track(pending.Path, guardsContent: true);
            return new PasteInput((await pending.Completion).Content, [source]);
        }

        var missed = new List<ShellChange>();
        _changesDuringReads.Add(missed);
        FileClipboardContent? content;
        try
        {
            content = await InClipboardOrderAsync(() => ShellFiles.GetFileClipboardAsync());
        }
        finally
        {
            _changesDuringReads.Remove(missed);
        }

        var sources = content?.Paths.Select(path => new TrackedPath(path, guardsContent: true)).ToArray() ?? [];
        missed.ForEach(change => Mark(sources, change));
        _trackedPaths.UnionWith(sources);

        return new PasteInput(content, sources);
    }

    private static IEnumerable<string> Current(IEnumerable<TrackedPath> paths)
        => paths.Select(tracked => tracked.Current).OfType<string>();

    private static void Mark(IEnumerable<TrackedPath> paths, ShellChange change)
    {
        foreach (var tracked in paths)
        {
            tracked.Mark(change);
        }
    }

    internal async Task PasteIntoFolderAsync(string folder)
    {
        if (await RefuseKnownPathAsync(folder))
        {
            return;
        }

        var pending = _latestCopy is { Completion.IsCompleted: false } copying
            && IsClipboardLeftToUs
            ? copying
            : null;
        var input = TakePasteInputAsync(pending);
        string? claimed = null;

        async Task<bool> ClaimAsync()
        {
            if ((await input).Content is not { Paths.Count: > 0 } content)
            {
                return true;
            }

            var key = $"paste:{folder}\n{content.Token}:{content.IsCut}\n{string.Join('\n', content.Paths)}";
            if (!_pendingPathOperations.Add(key))
            {
                StatusMessage = "貼り付けは実行中です";
                return false;
            }

            claimed = key;
            return true;
        }

        var claim = ClaimAsync();
        var description = DescribeShellOperation(folder, " への貼り付け");
        try
        {
            if (claim.IsCompletedSuccessfully
                && (!claim.Result || pending is null && input.Result.Content is not { Paths.Count: > 0 }))
            {
                return;
            }

            _ = AdvanceOrderWhenReadAsync(input);
            await QueueShellAsync(description, Track(folder), SourcesOfInput, promptsFirst: false, ReleaseClaim, async (current, work) =>
            {
                var awaited = pending is null
                    ? "クリップボードの読み取り"
                    : $"{Path.GetFileName(pending.Path)} のクリップボードへの登録";
                if (!await WaitUnlessClosingAsync(input, $"{description}は、{awaited}を待っています"))
                {
                    return null;
                }

                var taken = await input;
                if (!await claim)
                {
                    return null;
                }

                if (taken.Content is not { Paths.Count: > 0 } clipboard)
                {
                    return pending is null
                        ? null
                        : () => _dialogs.ShowErrorAsync(
                            "貼り付けできません",
                            $"{Path.GetFileName(pending.Path)} をクリップボードへ入れられなかったため、貼り付けをやめました。");
                }

                if (current is not null && taken.Sources.FirstOrDefault(item => item.Moved) is { } moved)
                {
                    return () => ShowMovedAsync(moved.Path);
                }

                var sources = taken.Sources.Select(item => item.Current).ToArray();
                return current is null
                    ? () => ShowMissingFolderAsync(folder)
                    : await PasteInTurnAsync(current, clipboard, sources, work);
            });
        }
        finally
        {
            ReleaseClaim();
            if (input.IsCompletedSuccessfully)
            {
                _trackedPaths.ExceptWith(input.Result.Sources);
            }
        }

        IEnumerable<string> SourcesOfInput()
            => input.IsCompletedSuccessfully ? Current(input.Result.Sources) : [];

        void ReleaseClaim()
        {
            if (claimed is not null)
            {
                _pendingPathOperations.Remove(claimed);
                claimed = null;
            }
        }
    }

    private async Task AdvanceOrderWhenReadAsync(Task input)
    {
        await Task.WhenAny(input);
        Order.Advance();
    }

    private async Task<Func<Task>?> PasteInTurnAsync(
        string folder, FileClipboardContent clipboard, IReadOnlyList<string?> values, Work work)
    {
        for (var index = 0; index < values.Count; index++)
        {
            if (values[index] is null)
            {
                var gone = clipboard.Paths[index];
                return () => ShowMissingAsync(gone);
            }
        }

        if (!await _files.DirectoryExistsAsync(folder))
        {
            return () => ShowMissingFolderAsync(folder);
        }

        var check = await _files.CheckShellPathsAsync(values.OfType<string>().ToArray());
        if (check.Missing is { } missing)
        {
            return () => ShowMissingAsync(missing);
        }

        if (check.UnusableName is { } unusable)
        {
            return () => _dialogs.ShowErrorAsync("この名前は扱えません", FileNameRules.UnusableNameMessage(unusable));
        }

        var move = clipboard.IsCut;
        var sources = check.Resolved.ToList();

        var inPlace = new HashSet<string>(StringComparer.Ordinal);
        foreach (var source in sources)
        {
            if (await IsDirectChildAsync(source, folder))
            {
                inPlace.Add(source);
            }
        }

        var anyInPlace = inPlace.Count > 0;
        if (move && anyInPlace)
        {
            sources.RemoveAll(inPlace.Contains);
            if (sources.Count == 0)
            {
                StatusMessage = "貼り付け先は移動元と同じフォルダです";
                return null;
            }
        }

        var renameOnCollision = !move && anyInPlace;
        var error = await FindPasteConflictAsync(sources, folder, renameOnCollision);
        if (error is not null)
        {
            return () => _dialogs.ShowErrorAsync("貼り付けできません", error);
        }

        var result = await RunShellStepAsync(
            work,
            sources,
            renameOnCollision ? [] : [.. sources.Select(source => Path.Combine(folder, Path.GetFileName(source)))],
            () => ShellFiles.TransferAsync(sources, folder, move, renameOnCollision),
            detachPdfs: move,
            remapTabs: move,
            refuse: () => renameOnCollision ? null : FindOpenTargetConflict(sources, folder));
        var count = sources.Count;
        return async () =>
        {
            if (move && result.IsSuccess && clipboard.Token > 0)
            {
                await InClipboardOrderAsync(() => WriteOwnClipboardAsync(
                    () => ShellFiles.ClearFileClipboardIfUnchangedAsync(clipboard.Token)));
            }

            await ReportAsync(
                move ? "移動できません" : "コピーできません",
                result,
                move ? $"{count:N0} 件を移動しました" : $"{count:N0} 件を貼り付けました");
            await RefreshFolderAsync();
        };
    }

    internal async Task CreateItemAsync(string folder, bool isFolder)
    {
        if (await RefuseKnownPathAsync(folder))
        {
            return;
        }

        var label = isFolder ? "新しいフォルダの作成" : "新しいファイルの作成";
        await RunInShellOrderAsync(
            (isFolder ? "create-folder:" : "create-file:") + folder,
            label,
            DescribeShellOperation(folder, " への" + label),
            folder,
            takesTarget: false,
            promptsFirst: true,
            (current, work) => current is null
                ? Task.FromResult<Func<Task>?>(() => ShowMissingFolderAsync(folder))
                : CreateInTurnAsync(current, isFolder, work));
    }

    private async Task<Func<Task>?> CreateInTurnAsync(string parent, bool isFolder, Work work)
    {
        if (!await _files.DirectoryExistsAsync(parent))
        {
            return () => ShowMissingFolderAsync(parent);
        }

        var title = isFolder ? "新しいフォルダ" : "新しいファイル";
        var container = Path.GetFileName(Path.TrimEndingDirectorySeparator(parent));
        var input = await _dialogs.PromptTextAsync(
            title,
            $"{(container.Length > 0 ? container : parent)} に作る{(isFolder ? "フォルダ" : "ファイル")}の名前を入力してください。",
            isFolder ? "新しいフォルダ" : "新しいファイル.txt");
        if (input is null)
        {
            return null;
        }

        var name = FileNameRules.Normalize(input);
        var target = Path.Combine(parent, name);
        var error = FileNameRules.Validate(name) ?? await FindNameConflictAsync(target, name, null);
        if (error is not null)
        {
            return () => _dialogs.ShowErrorAsync($"{title}を作れません", error);
        }

        var selection = CaptureTreeSelection();
        var result = await RunShellStepAsync(
            work,
            [],
            [target],
            () => isFolder ? ShellFiles.CreateFolderAsync(target) : ShellFiles.CreateFileAsync(target),
            detachPdfs: false,
            remapTabs: true,
            refuse: () => IsAnyTabOpenUnder(target) ? FileNameRules.ExistsMessage(name) : null);
        var created = result.IsSuccess ? Track(target, follows: true) : null;
        return async () =>
        {
            try
            {
                await ReportAsync($"{title}を作れません", result, $"{name} を作成しました");
                if (created is not null && !isFolder)
                {
                    await OpenCreatedAsync(created);
                }

                await RefreshFolderAsync();
                if (created?.Current is { } current)
                {
                    await SelectCreatedNodeAsync(selection, current);
                }
            }
            finally
            {
                if (created is not null)
                {
                    _trackedPaths.Remove(created);
                }
            }
        };
    }

    private sealed record TreeSelection(SidePanelKind Panel, string? Selected, long Selections);

    private TreeSelection CaptureTreeSelection() => new(SidePanel.Kind, SelectedTreeNode?.FullPath, _treeSelections);

    private bool IsUndisturbed(TreeSelection selection)
        => SidePanel.Kind == selection.Panel
            && (SelectedTreeNode is not { } now
                || string.Equals(selection.Selected, now.FullPath, StringComparison.Ordinal)
                || selection.Selections == _treeSelections && ReferenceEquals(now, _followedNode));

    private async Task SelectCreatedNodeAsync(TreeSelection selection, string target)
    {
        var visibleRoots = SidePanel.IsFolderTreePanel ? ComputerRoots : FolderRoots;
        if (!IsUndisturbed(selection)
            || Path.GetDirectoryName(target) is not { } parent
            || FindLoadedNode(visibleRoots, parent) is not { } parentNode)
        {
            return;
        }

        parentNode.IsExpanded = true;
        await RefreshFolderAsync();
        if (IsUndisturbed(selection) && FindLoadedNode(visibleRoots, target) is { } created)
        {
            SelectedTreeNode = created;
        }
    }

    internal async Task CopyPathTextAsync(string path)
    {
        if (!await RefuseKnownPathAsync(path))
        {
            await CopyTabTextAsync(FileNameRules.ToQuotedPath(path));
        }
    }

    internal async Task RevealPathAsync(string path)
    {
        if (await RefuseKnownPathAsync(path))
        {
            return;
        }

        if (await RequireExistingAsync(path))
        {
            await ReportShellAsync("エクスプローラーで表示できません", () => ShellFiles.Reveal(path));
        }
    }

    internal async Task OpenFolderInShellAsync(string folder)
    {
        if (await RefuseKnownPathAsync(folder))
        {
            return;
        }

        if (await RequireDirectoryAsync(folder))
        {
            await ReportShellAsync("フォルダを開けません", () => ShellFiles.OpenFolder(folder));
        }
    }

    internal async Task OpenTerminalAtAsync(string path)
    {
        if (await RefuseKnownPathAsync(path))
        {
            return;
        }

        var folder = await _files.DirectoryExistsAsync(path) ? path : Path.GetDirectoryName(path);
        if (folder is not null && await RequireDirectoryAsync(folder))
        {
            await ReportShellAsync("ターミナルを開けません", () => ShellFiles.OpenTerminal(folder));
        }
    }

    internal async Task ShowPropertiesOfAsync(string path)
    {
        if (!ShellFiles.CanShowProperties || await RefuseKnownPathAsync(path))
        {
            return;
        }

        if (await RequireExistingAsync(path))
        {
            await ReportShellAsync("プロパティを表示できません", () => ShellFiles.ShowProperties(path));
        }
    }

    private async Task<bool> RefuseKnownPathAsync(string path)
    {
        if (FileNameRules.FindUnusableNameInChain(path) is not { } name)
        {
            return false;
        }

        await _dialogs.ShowErrorAsync("この名前は扱えません", FileNameRules.UnusableNameMessage(name));
        return true;
    }

    private async Task<bool> RequireDirectoryAsync(string folder)
    {
        if (await _files.DirectoryExistsAsync(folder))
        {
            return true;
        }

        await _dialogs.ShowErrorAsync("見つかりません", $"フォルダ {Path.GetFileName(folder)} が見つかりません。");
        return false;
    }

    private async Task<string?> UsablePathAsync(string path)
        => await RefuseUnusablePathAsync(path) ? null : await ResolvedPathAsync(path);

    internal async Task<bool> RefuseUnusablePathAsync(params string[] paths)
    {
        string? name = null;
        foreach (var path in paths)
        {
            if (OperatingSystem.IsWindows() && (name = (await _files.ResolvePathAsync(path)).UnusableName) is not null)
            {
                break;
            }
        }

        if (name is null)
        {
            return false;
        }

        await _dialogs.ShowErrorAsync("この名前は扱えません", FileNameRules.UnusableNameMessage(name));
        return true;
    }

    private async Task ReportShellAsync(string title, Func<ShellOperationResult> action)
    {
        var result = action();
        if (result.IsFailed)
        {
            await _dialogs.ShowErrorAsync(title, result.ErrorMessage ?? "操作に失敗しました。");
        }
    }

    private async Task ReportAsync(string failureTitle, ShellOperationResult result, string? successMessage)
    {
        if (result.IsFailed)
        {
            await _dialogs.ShowErrorAsync(failureTitle, result.ErrorMessage ?? "操作に失敗しました。");
        }
        else if (result.IsSuccess && successMessage is not null)
        {
            StatusMessage = successMessage;
        }
    }

    private async Task<bool> IsDirectChildAsync(string path, string folder)
    {
        if (Path.GetDirectoryName(path) is not { } parent || !FileNameRules.ArePathsEqual(parent, folder))
        {
            return false;
        }

        var left = FileNameRules.NormalizePath(parent);
        var right = FileNameRules.NormalizePath(folder);
        return string.Equals(left, right, StringComparison.Ordinal) || await _files.IsSameItemAsync(left, right);
    }

    private async Task<string?> FindNameConflictAsync(string target, string name, string? renaming)
    {
        if (renaming is not null && FileNameRules.ArePathsEqual(target, renaming))
        {
            return await ExistsOnDiskAsync(target) && !await _files.IsSameItemAsync(renaming, target)
                ? FileNameRules.ExistsMessage(name)
                : null;
        }

        return await ExistsOnDiskAsync(target) || IsAnyTabOpenUnder(target)
            ? FileNameRules.ExistsMessage(name)
            : null;
    }

    private async Task<string?> FindPasteConflictAsync(IReadOnlyList<string> sources, string folder, bool renameOnCollision)
    {
        var open = OpenTabPaths();
        var containing = await _files.FindContainingAsync(folder, sources);
        foreach (var source in sources)
        {
            if (string.Equals(source, containing, StringComparison.Ordinal))
            {
                return $"フォルダ「{Path.GetFileName(source)}」は、自分自身またはその中へは貼り付けできません。";
            }

            if (!renameOnCollision && IsOpenTarget(open, source, folder))
            {
                return OpenTargetMessage(source);
            }
        }

        return null;
    }

    private static bool IsOpenTarget(IReadOnlyList<string> open, string source, string folder)
    {
        var target = FileNameRules.NormalizePath(Path.Combine(folder, Path.GetFileName(source)));
        var within = target + Path.DirectorySeparatorChar;
        var spelled = FileNameRules.NormalizePath(source);
        return open.Any(path => (string.Equals(path, target, StringComparison.OrdinalIgnoreCase)
                || path.StartsWith(within, StringComparison.OrdinalIgnoreCase))
            && !string.Equals(path, spelled, StringComparison.Ordinal)
            && !path.StartsWith(spelled + Path.DirectorySeparatorChar, StringComparison.Ordinal));
    }

    private static string OpenTargetMessage(string source)
        => $"「{Path.GetFileName(source)}」と同じ名前のタブが開いています。タブを閉じてからもう一度貼り付けてください。";

    private string? FindOpenTargetConflict(IReadOnlyList<string> sources, string folder)
    {
        var open = OpenTabPaths();
        return sources.FirstOrDefault(source => IsOpenTarget(open, source, folder)) is { } taken
            ? OpenTargetMessage(taken)
            : null;
    }

    private bool IsAnotherTabOpenUnder(string target, string source)
        => Tabs.Select(GetTabFilePath).OfType<string>().Any(path
            => FileNameRules.IsSameOrDescendant(path, target) && !FileNameRules.IsSameOrDescendant(path, source));

    private bool IsAnyTabOpenUnder(string path)
        => Tabs.Any(tab => GetTabFilePath(tab) is { } tabPath && FileNameRules.IsSameOrDescendant(tabPath, path));

    private string[] OpenTabPaths()
        => [.. Tabs.Select(GetTabFilePath).OfType<string>().Select(FileNameRules.NormalizePath)];

    internal async Task<ShellOperationResult> RunShellOperationAsync(
        IReadOnlyList<string> affectedPaths,
        Func<Task<ShellOperationResult>> operation,
        bool detachPdfs,
        bool remapTabs = true,
        IReadOnlyList<string>? destinations = null)
    {
        ShellOperationResult result;
        await WaitForInitializationAsync();
        using (var work = AcceptShell("ファイル操作", () => affectedPaths))
        {
            result = await RunShellStepAsync(
                work, affectedPaths, destinations ?? [], operation, detachPdfs, remapTabs);
        }

        await RefreshFolderAsync();
        return result;
    }

    private static async Task<bool> MayTouchAnyAsync(
        ShellPathScope scope, string path, Func<string, Task<IReadOnlyList<string>>>? companions)
    {
        if (await scope.MayTouchAsync(path))
        {
            return true;
        }

        if (companions is null)
        {
            return false;
        }

        foreach (var companion in await companions(path))
        {
            if (await scope.MayTouchAsync(companion))
            {
                return true;
            }
        }

        return false;
    }

    private IEnumerable<string> KnownPaths()
        => Tabs.Select(GetTabFilePath).OfType<string>()
            .Concat(_closedTabPaths)
            .Concat(Options.Settings.CaretPositions.Keys)
            .Concat(Options.Settings.RecentFiles);

    private async Task<ShellOperationResult> RunShellStepAsync(
        Work work,
        IReadOnlyList<string> affectedPaths,
        IReadOnlyList<string> destinations,
        Func<Task<ShellOperationResult>> operation,
        bool detachPdfs,
        bool remapTabs,
        Func<string?>? refuse = null)
    {
        work.Add([.. affectedPaths, .. destinations]);
        var scope = await ShellPathScope.CaptureAsync(
            [.. affectedPaths, .. destinations], affectedPaths, [.. KnownPaths(), .. Current(_trackedPaths)]);
        work.Inspect = (path, companions) => MayTouchAnyAsync(scope, path, companions);
        if (!await work.StartAsync())
        {
            return ShellOperationResult.Cancelled();
        }

        if (refuse?.Invoke() is { } error)
        {
            return ShellOperationResult.Failed(error);
        }

        ShellOperationResult result;
        try
        {
            var selectedBefore = SelectedTab;
            var before = Tabs.ToHashSet();
            var closedPdfs = detachPdfs ? ClosePdfsUnder(affectedPaths) : [];
            var filler = Documents.FirstOrDefault(document => !before.Contains(document));
            var standIn = SelectedTab;
            _closedForShell = new ShellClosedPdfs(closedPdfs, filler, standIn, selectedBefore);
            work.LeaveSeat();
            try
            {
                result = await operation();
            }
            catch (Exception ex)
            {
                AppLogger.For<MainWindowViewModel>().Error("シェル操作に失敗しました。", ex);
                result = ShellOperationResult.Failed(ex.Message);
            }

            work.Add(result.Completed.Select(item => item.Destination).Where(path => path.Length > 0));

            var changes = remapTabs
                ? result.Completed
                    .Where(item => !string.Equals(item.Source, item.Destination, StringComparison.Ordinal))
                    .ToArray()
                : [];
            var remap = new PathRemap(changes, scope.Cases);
            Publish(new ShellChange(
                remap,
                [.. result.Completed
                    .Where(item => item.Destination.Length > 0
                        && !string.Equals(item.Source, item.Destination, StringComparison.Ordinal))]));
            if (!ReferenceEquals(SelectedTab, standIn))
            {
                selectedBefore = SelectedTab;
            }

            ApplyChangesToTabs(remap);
            var afterApply = SelectedTab;
            foreach (var state in closedPdfs.ToArray())
            {
                if (!remap.TryFollow(state.Path, out var rebased))
                {
                    continue;
                }

                if (rebased.Length == 0)
                {
                    closedPdfs.Remove(state);
                }
                else
                {
                    state.Target = rebased;
                }
            }

            await work.TakeSeatAsync();
            if (!ReferenceEquals(SelectedTab, afterApply))
            {
                selectedBefore = SelectedTab;
            }

            await ReopenPdfsAsync(closedPdfs, selectedBefore);
            if (filler is not null && IsPristine(filler) && Tabs.Count(IsContentTab) > 1)
            {
                RemoveTabCore(filler);
            }
        }
        finally
        {
            _closedForShell = null;
        }

        return result;
    }

    private List<ClosedPdfState> ClosePdfsUnder(IReadOnlyList<string> paths)
    {
        var states = new List<ClosedPdfState>();
        var affected = PathRemap.Removing(paths);
        var targets = Tabs.OfType<PdfDocumentViewModel>()
            .Where(pdf => affected.TryRebase(pdf.FilePath, out _))
            .ToArray();
        var indexes = targets.Select(pdf => Tabs.IndexOf(pdf)).ToArray();
        for (var i = 0; i < targets.Length; i++)
        {
            var pdf = targets[i];
            var (pageIndex, fraction) = pdf.CaptureTopPosition();
            states.Add(new ClosedPdfState(
                pdf.FilePath,
                indexes[i],
                pdf.IsPinned,
                pdf.IsPreview,
                pdf.ZoomMode,
                pdf.Zoom,
                pageIndex,
                fraction));
            RemoveTabCore(pdf);
        }

        return states;
    }

    private void Publish(ShellChange change)
    {
        _changesDuringReads.ForEach(missed => missed.Add(change));
        Mark(_trackedPaths, change);
    }

    private void ApplyChangesToTabs(PathRemap remap)
    {
        if (remap.IsEmpty)
        {
            return;
        }

        var relocated = new List<DocumentViewModel>();
        foreach (var document in Documents.ToArray())
        {
            if (!Tabs.Contains(document)
                || document.FilePath is not { } path
                || !remap.TryFollow(path, out var rebased))
            {
                continue;
            }

            if (rebased.Length == 0)
            {
                ApplyDeletion(document);
            }
            else if (FindOpenFileTab(rebased, document) is not null)
            {
                ApplyDeletion(document);
            }
            else
            {
                document.Relocate(rebased);
                relocated.Add(document);
            }
        }

        _closedTabPaths.RemoveAll(entry => remap.TryFollow(entry, out var rebased) && rebased.Length == 0);
        RemapClosedTabPaths(remap);

        var persist = RemapCaretPositions(remap);
        persist |= RemapRecentFiles(remap);
        foreach (var document in relocated)
        {
            persist |= RecordCaretPosition(document);
        }

        if (persist)
        {
            Options.Persist();
        }
    }

    private void ApplyDeletion(DocumentViewModel document)
    {
        if (document.IsModified || Order.HasPending(document, WorkKind.SaveAs))
        {
            MarkDocumentMissing(document);
        }
        else
        {
            RemoveTabCore(document);
        }
    }

    private bool RemapCaretPositions(PathRemap remap)
    {
        var positions = Options.Settings.CaretPositions;
        var rebuilt = new Dictionary<string, int>(positions.Comparer);
        var changed = false;
        var moved = new HashSet<string>(positions.Comparer);
        foreach (var path in positions.Keys)
        {
            if (remap.TryFollow(path, out var destination) && destination.Length > 0)
            {
                moved.Add(destination);
            }
        }

        foreach (var (path, offset) in positions)
        {
            if (!remap.TryFollow(path, out var rebased))
            {
                if (moved.Contains(path))
                {
                    changed = true;
                }
                else
                {
                    rebuilt[path] = offset;
                }

                continue;
            }

            changed = true;
            if (rebased.Length > 0)
            {
                rebuilt[rebased] = offset;
            }
        }

        if (changed)
        {
            Options.Settings.CaretPositions = rebuilt;
        }

        return changed;
    }

    private async Task ReopenPdfsAsync(List<ClosedPdfState> closed, WorkspaceTabViewModel? selectedBefore)
    {
        WorkspaceTabViewModel? reselect = null;
        var selectedPdfPath = (selectedBefore as PdfDocumentViewModel)?.FilePath;
        foreach (var state in closed.OrderBy(item => item.Index).ToArray())
        {
            var target = state.Target;
            state.Reopening = true;
            var pdf = await OpenPdfTabAsync(target);
            if (pdf is null && !FileNameRules.ArePathsEqual(target, state.Path))
            {
                state.Target = state.Path;
                pdf = await OpenPdfTabAsync(state.Path);
            }

            if (pdf is null)
            {
                state.Reopening = false;
                continue;
            }

            await pdf.RestoreViewAsync(
                state.ZoomMode, state.Zoom > 0 ? state.Zoom : null, state.PageIndex, state.Fraction);
            pdf.IsPreview = state.IsPreview && !Tabs.Any(tab => !ReferenceEquals(tab, pdf) && tab.IsPreview);
            if (state.IsPinned)
            {
                pdf.IsPinned = true;
            }

            var start = GroupStart(pdf);
            MoveTab(pdf, Math.Clamp(state.Index, start, Math.Max(start, GroupEnd(pdf))));
            closed.Remove(state);
            if (selectedPdfPath is not null && FileNameRules.ArePathsEqual(state.Path, selectedPdfPath))
            {
                reselect = pdf;
            }
        }

        if (reselect is not null)
        {
            SelectedTab = reselect;
        }
        else if (selectedBefore is not null && Tabs.Contains(selectedBefore))
        {
            SelectedTab = selectedBefore;
        }
    }

    private async Task OpenCreatedAsync(TrackedPath created)
    {
        var batch = new OpenBatch(++_openSequence) { RecordRecent = true };
        using var work = AcceptRead(() => created.Current);
        await work.StartAsync();
        if (created.Current is { } current)
        {
            await ShowFolderFileInGateAsync(await ResolvedPathAsync(current), permanent: true, batch, loaded: null);
        }
    }

    private async Task<PdfDocumentViewModel?> OpenPdfTabAsync(string path)
    {
        await ReopenInGateAsync(path);
        return FindOpenFileTab(path) as PdfDocumentViewModel;
    }
}
