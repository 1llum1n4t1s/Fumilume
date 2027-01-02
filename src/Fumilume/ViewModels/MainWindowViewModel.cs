using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Fumilume.Models;
using Fumilume.Services;

namespace Fumilume.ViewModels;

public sealed partial class MainWindowViewModel : ObservableObject
{
    private const string UntitledPrefix = "無題 ";

    private readonly IDocumentFileService _files;
    private readonly IEditorDialogService _dialogs;
    private readonly IGrepService _grep;
    private readonly IExternalFileChangeMonitor? _fileChangeMonitor;
    private readonly HashSet<string> _reportedExternalReloadErrors = new(StringComparer.OrdinalIgnoreCase);
    private int _untitledSequence;
    private int _openSequence;

    private readonly record struct DocumentEditState(object Version, DocumentEncoding Encoding, string NewLine)
    {
        public static DocumentEditState Capture(DocumentViewModel document)
            => new(document.EditorDocument.Version, document.Encoding, document.NewLine);

        public bool Matches(DocumentViewModel document)
            => ReferenceEquals(Version, document.EditorDocument.Version)
                && Encoding == document.Encoding
                && string.Equals(NewLine, document.NewLine, StringComparison.Ordinal);
    }

    private Task? _initialization;

    public MainWindowViewModel(
        IDocumentFileService files,
        IEditorDialogService dialogs,
        AppSettings? settings = null,
        IGrepService? grep = null,
        IExternalFileChangeMonitor? fileChangeMonitor = null,
        IShellFileService? shellFiles = null)
    {
        _files = files;
        _dialogs = dialogs;
        ShellFiles = shellFiles ?? new UnavailableShellFileService();
        _grep = grep ?? new GrepService(files);
        _fileChangeMonitor = fileChangeMonitor;
        Options = new AppOptionsViewModel(settings ?? new AppSettings());
        Order.Announce = Announce;

        SidePanel = new SidePanelViewModel(Options.SidePanel, Options.SidePanelOpen);
        SidePanel.KindChanged += Options.RememberSidePanel;
        SidePanel.OpenChanged += Options.RememberSidePanelOpen;
        _folderTreeVisibleCache = SidePanel.IsExplorerPanel;
        SidePanel.PropertyChanged += OnSidePanelPropertyChanged;
        if (SidePanel.IsFolderTreePanel) OnComputerTreeKindChanged(true);
        SidePanel.StatusChanged += message => StatusMessage = message;
        NewDocument();
    }

    internal IShellFileService ShellFiles { get; }

    public ObservableCollection<WorkspaceTabViewModel> Tabs { get; } = [];

    public AppOptionsViewModel Options { get; }

    public SidePanelViewModel SidePanel { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WindowTitle))]
    [NotifyPropertyChangedFor(nameof(CurrentPath))]
    [NotifyPropertyChangedFor(nameof(SelectedDocument))]
    [NotifyPropertyChangedFor(nameof(IsDocumentSelected))]
    [NotifyPropertyChangedFor(nameof(IsSettingsSelected))]
    [NotifyPropertyChangedFor(nameof(SelectedPdf))]
    [NotifyPropertyChangedFor(nameof(IsPdfSelected))]
    [NotifyPropertyChangedFor(nameof(SelectedGrep))]
    [NotifyPropertyChangedFor(nameof(IsGrepSelected))]
    private WorkspaceTabViewModel? _selectedTab;

    [ObservableProperty]
    private string _statusMessage = "準備完了";

    [ObservableProperty]
    private SettingsTabViewModel? _settingsTab;

    public DocumentViewModel? SelectedDocument => SelectedTab as DocumentViewModel;

    public bool IsDocumentSelected => SelectedTab is DocumentViewModel;

    public bool IsSettingsSelected => SelectedTab is SettingsTabViewModel;

    public PdfDocumentViewModel? SelectedPdf => SelectedTab as PdfDocumentViewModel;

    public bool IsPdfSelected => SelectedTab is PdfDocumentViewModel;

    public GrepResultTabViewModel? SelectedGrep => SelectedTab as GrepResultTabViewModel;

    public bool IsGrepSelected => SelectedTab is GrepResultTabViewModel;

    public IEnumerable<DocumentViewModel> Documents => Tabs.OfType<DocumentViewModel>();

    public bool CanUndo => SelectedDocument?.CanUndo == true;

    public bool CanRedo => SelectedDocument?.CanRedo == true;

    public string WindowTitle => $"{SelectedTab?.TabTitle ?? "Fumilume"} - Fumilume";

    public string CurrentPath => SelectedDocument?.PathDisplay
        ?? SelectedPdf?.FilePath
        ?? SelectedGrep?.Query.Describe()
        ?? "新しいテキスト文書";

    public Task InitializeAsync(IEnumerable<string> startupArgs)
        => _initialization = InitializeCoreAsync(startupArgs, ++_openSequence);

    public async Task OpenForwardedPathsAsync(IEnumerable<string> startupArgs)
    {
        var request = ++_openSequence;
        await WaitForInitializationAsync();
        await OpenPassedPathsAsync(startupArgs, request);
    }

    private async Task OpenPassedPathsAsync(IEnumerable<string> arguments, int request)
    {
        var missing = new List<string>();
        await OpenRequestedPathsAsync(arguments.ToArray(), request, missing);
        if (missing.Count > 0)
        {
            await _dialogs.ShowErrorAsync(
                "ファイルが見つかりません",
                $"次のファイルは見つかりませんでした。\n\n{string.Join('\n', missing)}");
        }
    }

    private async Task InitializeCoreAsync(IEnumerable<string> startupArgs, int request)
    {
        _sessionHeld = Options.RestoreSession;
        var sessionLoad = Options.RestoreSession
            ? SessionStateService.LoadWithStatus()
            : new SessionLoadResult(new SessionState(), Failed: false);
        var session = sessionLoad.State;
        _sessionLoadFailed = sessionLoad.Failed;
        _sessionRecoveryDeferred = sessionLoad.RecoveryDeferred;
        _pendingSettingsTabOpen = session.SettingsTabOpen;
        await RestoreSessionAsync(session);
        _folderTreeWidth = double.IsFinite(session.FolderTreeWidth)
            ? Math.Clamp(session.FolderTreeWidth, 140, 400) : 240;
        SidebarSplitRatio = double.IsFinite(session.SidebarSplitRatio)
            ? Math.Clamp(session.SidebarSplitRatio, 0.1, 0.9) : 0.5;
        if (!string.IsNullOrWhiteSpace(session.FolderPath))
        {
            var savedKind = SidePanel.Kind;
            await OpenFolderPathCoreAsync(session.FolderPath, openSidePanel: false);
            if (!(session.FolderTreeVisible && HasFolder))
            {
                SidePanel.Kind = savedKind is SidePanelKind.Explorer ? SidePanel.LastContentKind : savedKind;
            }
        }

        await OpenPassedPathsAsync(startupArgs, request);

        if (session.SettingsTabOpen)
        {
            EnsureSettingsTab(select: false);
        }

        _pendingSettingsTabOpen = false;
        if (_sessionLoadFailed)
        {
            StatusMessage = "前回のセッション一覧を読み込めませんでした（既存の控えは保護しています）";
        }
        else if (_sessionRecoveryDeferred)
        {
            StatusMessage = "回復用セッションを一時的に読み込めませんでした（既存の控えは保護しています）";
        }
    }

    private readonly record struct CloseState(
        object Version, DocumentEncoding Encoding, string NewLine, bool Missing, bool Conflicts, bool Modified)
    {
        public static CloseState Capture(DocumentViewModel document)
            => new(
                document.EditorDocument.Version,
                document.Encoding,
                document.NewLine,
                document.IsMissingOnDisk,
                document.ConflictsWithDisk,
                document.IsModified);
    }

    internal sealed class CloseConfirmation
    {
        internal Dictionary<DocumentViewModel, object> Discarded { get; } = [];

        internal UnseenSession AcceptedUnseen { get; set; }
    }

    private readonly Dictionary<DocumentViewModel, CloseState> _storedInSession = [];

    internal bool LosesContentWithoutConfirmation => !Options.RestoreSession && !IsCovered(new CloseConfirmation());

    internal bool HoldsUnstoredContent => Documents.Any(HasContentToLose);

    private static bool IsUnsaved(DocumentViewModel document)
        => document.IsModified || document.IsMissingOnDisk || document.ConflictsWithDisk;

    private bool HasContentToLose(DocumentViewModel document)
        => IsUnsaved(document) || Order.HasPendingWrite(document);

    internal bool IsCovered(CloseConfirmation confirmation)
        => Documents.All(document => IsCovered(confirmation, document))
            && (Options.RestoreSession || FindUnseenSession().IsWithin(confirmation.AcceptedUnseen));

    private bool IsCovered(CloseConfirmation confirmation, DocumentViewModel document)
    {
        if (!HasContentToLose(document) || Options.RestoreSession && _initialization is null)
        {
            return true;
        }

        var current = CloseState.Capture(document);
        return Options.RestoreSession && _storedInSession.TryGetValue(document, out var stored) && stored == current
            || confirmation.Discarded.TryGetValue(document, out var discarded) && (CloseState)discarded == current;
    }

    internal TimeSpan SaveSettleLimit { get; set; } = TimeSpan.FromSeconds(3);

    public Task<bool> CanCloseAsync() => CanCloseAsync(new CloseConfirmation());

    internal async Task<bool> CanCloseAsync(CloseConfirmation confirmation)
    {
        if (Options.RestoreSession)
        {
            return true;
        }

        var awaited = new HashSet<Task>();
        while (true)
        {
            if (Documents.FirstOrDefault(item => !IsCovered(confirmation, item)) is { } document)
            {
                Task? saving = null;
                var answered = await ResolveUnsavedAsync(
                    document,
                    () =>
                    {
                        if (!Tabs.Contains(document) || IsCovered(confirmation, document))
                        {
                            return false;
                        }

                        saving = Order.LatestSave(document) is { } save && awaited.Add(save) ? save : null;
                        return saving is null;
                    },
                    shown => confirmation.Discarded[document] = shown);
                if (answered == false && Tabs.Contains(document))
                {
                    return false;
                }

                if (saving is not null)
                {
                    await Task.WhenAny(saving, Task.Delay(SaveSettleLimit));
                }

                continue;
            }

            var unseen = FindUnseenSession();
            if (unseen.IsWithin(confirmation.AcceptedUnseen))
            {
                return true;
            }

            var accepted = await _dialogs.ConfirmDiscardUnseenAsync(
                () => unseen.Unknown ? null : unseen.Count,
                () =>
                {
                    unseen = FindUnseenSession();
                    return !unseen.IsWithin(confirmation.AcceptedUnseen);
                });
            if (accepted == false)
            {
                return false;
            }

            if (accepted == true)
            {
                confirmation.AcceptedUnseen = unseen;
            }
        }
    }

    public Task<bool> PersistSessionStateAsync(
        bool requireSuccessfulSave = false, IReadOnlyList<string>? unopenedPaths = null)
        => PersistSessionStateAsync(requireSuccessfulSave, unopenedPaths, confirmation: null);

    internal async Task<bool> PersistSessionStateAsync(
        bool requireSuccessfulSave, IReadOnlyList<string>? unopenedPaths, CloseConfirmation? confirmation)
    {
        if (_initialization is null)
        {
            return !requireSuccessfulSave;
        }

        if (unopenedPaths is null)
        {
            await WaitForInitializationAsync();
        }

        if (Options.RestoreSession)
        {
            var limit = Task.Delay(SaveSettleLimit);
            while (Order.RunningSave is { } save && !limit.IsCompleted)
            {
                await Task.WhenAny(save.Done, limit);
            }
        }

        if (PersistSessionStateForShutdown(unopenedPaths, confirmation))
        {
            return true;
        }

        if (!requireSuccessfulSave && !HoldsUnstoredContent)
        {
            return true;
        }

        await _dialogs.ShowErrorAsync(
            requireSuccessfulSave ? "セッションを保存できません" : "未保存の内容を引き継げません",
            $"作業中の内容を {AppStoragePaths.Directory} へ控えられませんでした。\n\n"
            + "空き容量とアクセス権を確認するか、必要な文書を保存してから終了してください。");
        return false;
    }

    internal bool PersistSessionStateForShutdown(
        IReadOnlyList<string>? unopenedPaths = null, CloseConfirmation? confirmation = null)
    {
        _unopenedPaths = unopenedPaths ?? [];
        try
        {
            return _initialization is null || TryPersistSessionState(confirmation);
        }
        finally
        {
            _unopenedPaths = [];
        }
    }

    private bool TryPersistSessionState(CloseConfirmation? confirmation)
    {
        _storedInSession.Clear();

        foreach (var document in Documents)
        {
            RecordCaretPosition(document);
        }

        Options.Persist();

        if (!Options.RestoreSession)
        {
            if (confirmation is null ? !FindUnseenSession().Any : IsCovered(confirmation))
            {
                DiscardStoredSession();
            }

            return true;
        }

        AdoptStoredSession();

        var stored = _sessionLoadFailed
            ? SessionStateService.SaveRecovery(CaptureSession(), replaceExisting: !_sessionRecoveryDeferred)
            : SessionStateService.Save(CaptureSession(), clearRecovery: !_sessionRecoveryDeferred);
        if (stored)
        {
            foreach (var document in Documents)
            {
                _storedInSession[document] = CloseState.Capture(document);
            }
        }

        return stored;
    }

    internal async Task WaitForInitializationAsync()
    {
        if (_initialization is not { } initialization)
        {
            return;
        }

        try
        {
            await initialization;
        }
        catch (Exception ex)
        {
            AppLogger.For<MainWindowViewModel>().Error("起動時の復元が失敗したまま終了処理へ入りました。", ex);
        }
    }

    [RelayCommand]
    private void NewDocument()
    {
        _untitledSequence++;
        var document = new DocumentViewModel(UntitledNameFor(_untitledSequence), CloseTabCoreAsync);
        document.PropertyChanged += OnDocumentPropertyChanged;
        InsertContentTab(document);
        SelectedTab = document;
        StatusMessage = "新しい文書を作成しました";
    }

    [RelayCommand]
    private void OpenSettings() => EnsureSettingsTab(select: true);

    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task OpenAsync()
    {
        if (_pickingOpenPaths)
        {
            StatusMessage = "開くファイルは選択中です";
            return;
        }

        IReadOnlyList<string> paths;
        _pickingOpenPaths = true;
        try
        {
            paths = await _dialogs.PickOpenPathsAsync();
        }
        finally
        {
            _pickingOpenPaths = false;
        }

        await OpenPathsAsync(paths);
    }

    private bool _pickingOpenPaths;

    private readonly HashSet<DocumentViewModel> _pickingSavePaths = [];

    [RelayCommand]
    private async Task GrepAsync()
    {
        var query = await _dialogs.PickGrepQueryAsync(await CreateInitialGrepQueryAsync());
        if (query is null)
        {
            return;
        }

        Options.RememberGrepQuery(query);

        var tab = new GrepResultTabViewModel(query, _grep, OpenGrepMatchAsync, CloseTabCoreAsync);
        InsertContentTab(tab);
        SelectedTab = tab;
        await tab.RunAsync();
        StatusMessage = tab.Status;
    }

    private async Task<GrepQuery> CreateInitialGrepQueryAsync()
    {
        var settings = Options.Settings;
        var pattern = SelectedDocument?.SelectedText is { Length: > 0 } selected && !selected.Contains('\n')
            ? selected
            : settings.GrepPattern;
        var folder = FolderPath ?? (SelectedDocument?.FilePath is { } path
            ? Path.GetDirectoryName(path) ?? settings.GrepFolder
            : settings.GrepFolder);
        if (string.IsNullOrWhiteSpace(folder) || !await _files.DirectoryExistsAsync(folder))
        {
            folder = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        }

        return new GrepQuery(
            pattern,
            folder,
            settings.GrepFileMask,
            settings.GrepIncludeSubfolders,
            Options.SearchMatchCase,
            Options.SearchUseRegex);
    }

    private async Task OpenGrepMatchAsync(GrepMatch match)
    {
        await OpenPathsAsync([match.FilePath]);
        if (await UsablePathAsync(match.FilePath) is not { } opened
            || FindOpenFileTab(opened) is not DocumentViewModel document)
        {
            return;
        }

        var editorDocument = document.EditorDocument;
        var lineNumber = Math.Clamp(match.LineNumber, 1, editorDocument.LineCount);
        var line = editorDocument.GetLineByNumber(lineNumber);

        document.CaretIndex = Math.Clamp(line.Offset + match.Column - 1, line.Offset, line.EndOffset);
        document.SelectionStart = line.Offset;
        document.SelectionLength = line.Length;
        document.RequestReveal();
        StatusMessage = $"{Path.GetFileName(match.FilePath)} の {lineNumber:N0} 行目へ移動しました";
    }

    public Task OpenPathsAsync(IEnumerable<string> paths)
        => OpenRequestedPathsAsync(paths.ToArray(), ++_openSequence, missing: null);

    private sealed class OpenBatch(int request)
    {
        public int Request { get; } = request;
        public bool SkipLargeFileConfirm { get; init; }
        public bool RecordRecent { get; init; } = true;
        public bool Selected { get; set; }
        public bool Recorded { get; set; }
        public List<string> Visited { get; } = [];
    }

    private static readonly TimeSpan SlowDiskThreshold = TimeSpan.FromMilliseconds(200);

    private sealed record LoadedFile(TextDocumentContent? Content, PdfDocumentViewModel? Pdf);

    private static bool IsPdfPath(string path)
        => string.Equals(Path.GetExtension(path), ".pdf", StringComparison.OrdinalIgnoreCase);

    private async Task OpenRequestedPathsAsync(IReadOnlyList<string> paths, int request, List<string>? missing)
    {
        var batch = new OpenBatch(request);
        var deferred = false;
        async Task FlushBefore(Task pending)
        {
            if (!pending.IsCompleted && deferred
                && await Task.WhenAny(pending, Task.Delay(SlowDiskThreshold)) != pending)
            {
                deferred = false;
                EndDeferMonitoredFilesRefresh();
            }

            await pending;
        }

        async Task<T> FlushingWhileWaiting<T>(Task<T> pending)
        {
            await FlushBefore(pending);
            return await pending;
        }

        foreach (var path in paths)
        {
            if (missing is not null && path.StartsWith('-') && !await FlushingWhileWaiting(_files.FileExistsAsync(path)))
            {
                AppLogger.For<MainWindowViewModel>().Warn($"起動引数を無視しました: {path}");
                continue;
            }

            if (await FlushingWhileWaiting(UsablePathAsync(path)) is not { } fullPath
                || await WasVisitedAsync(batch.Visited, fullPath))
            {
                continue;
            }

            batch.Visited.Add(fullPath);
            if (missing is not null && !await FlushingWhileWaiting(_files.FileExistsAsync(fullPath)))
            {
                missing.Add(Path.GetFileName(fullPath));
                continue;
            }

            var (responded, loaded) = await FlushingWhileWaiting(ProbeAsync(fullPath));
            if (!responded)
            {
                continue;
            }

            using var work = AcceptRead(() => fullPath);
            await FlushBefore(work.StartAsync());
            if (!deferred)
            {
                deferred = true;
                BeginDeferMonitoredFilesRefresh();
            }

            await OpenResolvedAsync(fullPath, batch, loaded);
        }

        if (deferred)
        {
            EndDeferMonitoredFilesRefresh();
        }

        FinishOpening(batch);
    }

    private async Task<(bool Responded, LoadedFile? Loaded)> ProbeAsync(string fullPath)
    {
        if (FindOpenFileTab(fullPath) is not null)
        {
            return (true, null);
        }

        try
        {
            if (await _files.GetLengthAsync(fullPath) is not null)
            {
                return (true, null);
            }

            return (true, IsPdfPath(fullPath)
                ? new LoadedFile(null, await PdfDocumentViewModel.OpenAsync(fullPath, CloseTabCoreAsync))
                : new LoadedFile(await _files.ReadAsync(fullPath), null));
        }
        catch (Exception ex)
        {
            await ReportOpenFailureAsync(fullPath, ex);
            return (false, null);
        }
    }

    private async Task ReportOpenFailureAsync(string fullPath, Exception ex)
    {
        AppLogger.For<MainWindowViewModel>().Error($"ファイルを開けませんでした: {fullPath}", ex);
        await _dialogs.ShowErrorAsync("ファイルを開けません", $"{fullPath}\n\n{ex.Message}");
    }

    private async Task ReopenInGateAsync(string fullPath)
    {
        var batch = new OpenBatch(_openSequence) { SkipLargeFileConfirm = true, RecordRecent = false };
        await OpenResolvedAsync(fullPath, batch, loaded: null);
    }

    private void FinishOpening(OpenBatch batch)
    {
        if (batch.Selected)
        {
            RemovePristineInitialDocument();
        }

        if (batch.Recorded && batch.RecordRecent)
        {
            Options.Persist();
        }
    }

    private void SelectOpened(WorkspaceTabViewModel tab, OpenBatch batch)
    {
        if (batch.Request == _openSequence)
        {
            SelectedTab = tab;
            batch.Selected = true;
        }
    }

    private async Task OpenResolvedAsync(string fullPath, OpenBatch batch, LoadedFile? loaded)
    {
        if (FindOpenFileTab(fullPath) is { } existing)
        {
            if (await RefuseOtherItemAsync(existing, fullPath))
            {
                return;
            }

            existing.IsPreview = false;
            SelectOpened(existing, batch);
            RecordRecentFile(fullPath, batch.RecordRecent);
            batch.Recorded = true;
            StatusMessage = $"{Path.GetFileName(fullPath)} は既に開かれています";
            return;
        }

        var isPdf = IsPdfPath(fullPath);
        if (!batch.SkipLargeFileConfirm && !await ConfirmLargeFileAsync(fullPath, requireTextReader: !isPdf))
        {
            return;
        }

        try
        {
            if (isPdf)
            {
                var pdf = loaded?.Pdf ?? await PdfDocumentViewModel.OpenAsync(fullPath, CloseTabCoreAsync);
                InsertContentTab(pdf);
                SelectOpened(pdf, batch);
                RecordRecentFile(fullPath, batch.RecordRecent);
                batch.Recorded = true;
                StatusMessage = $"{Path.GetFileName(fullPath)} を開きました（{pdf.PageCount:N0} ページ）";
                return;
            }

            var content = loaded?.Content ?? await _files.ReadAsync(fullPath);
            var document = new DocumentViewModel(Path.GetFileName(fullPath), CloseTabCoreAsync);
            document.Load(fullPath, content);
            RestoreCaretPosition(document, fullPath);
            document.PropertyChanged += OnDocumentPropertyChanged;
            InsertContentTab(document);
            SelectOpened(document, batch);
            RecordRecentFile(fullPath, batch.RecordRecent);
            batch.Recorded = true;
            StatusMessage = $"{Path.GetFileName(fullPath)} を開きました";
        }
        catch (Exception ex)
        {
            await ReportOpenFailureAsync(fullPath, ex);
        }
    }

    [RelayCommand(CanExecute = nameof(IsDocumentSelected), AllowConcurrentExecutions = true)]
    private Task SaveAsync()
        => SelectedDocument is null
            ? Task.CompletedTask
            : SaveDocumentAsync(SelectedDocument, saveAs: false, revealConflict: true);

    [RelayCommand(CanExecute = nameof(IsDocumentSelected), AllowConcurrentExecutions = true)]
    private Task SaveAsAsync()
        => SelectedDocument is null
            ? Task.CompletedTask
            : SaveDocumentAsync(SelectedDocument, saveAs: true, revealConflict: true);

    private bool CanSaveAll() => Documents.Any(document => document.IsModified);

    [RelayCommand(CanExecute = nameof(CanSaveAll), AllowConcurrentExecutions = true)]
    private async Task SaveAllAsync()
    {
        var targets = new List<DocumentViewModel>();
        foreach (var document in Documents.Where(document => document.IsModified))
        {
            if (Order.JoinableSave(document) is { } earlier)
            {
                earlier.Joined = true;
            }
            else
            {
                targets.Add(document);
            }
        }

        if (targets.Count == 0)
        {
            return;
        }

        var (saved, stopped) = await RunInTurnsAsync(
            targets,
            document => AcceptSave(document, saveAs: false),
            (document, work) => SaveDocumentAsync(document, saveAs: false, onlyIfUnsaved: true, accepted: work));
        StatusMessage = stopped ? $"{saved:N0} 件を保存し、残りを中止しました" : $"{saved:N0} 件の文書を保存しました";
    }

    private bool CanReload() => SelectedDocument?.FilePath is not null;

    [RelayCommand(CanExecute = nameof(CanReload), AllowConcurrentExecutions = true)]
    private async Task ReloadAsync()
    {
        if (SelectedDocument is { } document && !Order.JoinsPending(document, WorkKind.Reload))
        {
            await ReloadDocumentAsync(document);
        }
    }

    private async Task<SaveOutcome> ReloadDocumentAsync(DocumentViewModel document, Work? accepted = null)
    {
        using var own = accepted is null ? AcceptReload(document) : null;
        var work = accepted ?? own!;
        if (!await work.StartAsync())
        {
            return SaveOutcome.Stopped;
        }

        if (!Tabs.Contains(document) || document.FilePath is not { } path)
        {
            return SaveOutcome.Gone;
        }

        var reloadState = DocumentEditState.Capture(document);
        if (document.IsModified && await _dialogs.ConfirmAsync(
                "ファイルを開き直す",
                $"{document.DisplayName} の未保存の変更を破棄して、ディスクから開き直しますか？",
                () =>
                {
                    reloadState = DocumentEditState.Capture(document);
                    return Tabs.Contains(document) && document.IsModified;
                }) == false)
        {
            return SaveOutcome.Stopped;
        }

        if (!Tabs.Contains(document))
        {
            return SaveOutcome.Gone;
        }

        try
        {
            var content = await _files.ReadPreferringAsync(path, document.Encoding);
            if (!Tabs.Contains(document) || document.FilePath != path
                || !reloadState.Matches(document))
            {
                StatusMessage = $"{document.DisplayName} の開き直しを中止しました（処理中の編集を保持しています）";
                return SaveOutcome.Gone;
            }
            document.Load(path, content);
            StatusMessage = $"{document.DisplayName} を開き直しました";
            return SaveOutcome.Saved;
        }
        catch (Exception ex)
        {
            if (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                MarkDocumentMissing(document);
            }

            AppLogger.For<MainWindowViewModel>().Error($"ファイルを開き直せませんでした: {path}", ex);
            await _dialogs.ShowErrorAsync("ファイルを開き直せません", $"{path}\n\n{ex.Message}");
        }

        return SaveOutcome.Gone;
    }

    private void MarkDocumentMissing(DocumentViewModel document)
    {
        document.MarkMissingOnDisk();
        StatusMessage = $"{document.DisplayName} はディスク上から削除されました（編集中の内容は保持しています）";
    }

    private bool CanTogglePreview() => SelectedDocument?.CanShowPreview == true;

    [RelayCommand(CanExecute = nameof(CanTogglePreview))]
    private void TogglePreview()
    {
        SelectedDocument?.TogglePreview();
        StatusMessage = SelectedDocument?.IsEditorVisible == false
            ? "プレビューを表示しました"
            : "編集表示へ戻しました";
    }

    [RelayCommand]
    private void SetDocumentEncoding(DocumentEncoding encoding)
    {
        if (SelectedDocument is not { } document || document.Encoding == encoding)
        {
            return;
        }

        document.Encoding = encoding;
        StatusMessage = $"文字コードを {document.EncodingLabel} に変更しました";
    }

    [RelayCommand]
    private void SetDocumentNewLine(string newLine)
    {
        if (SelectedDocument is not { } document
            || !DocumentNewLines.IsSupported(newLine)
            || string.Equals(document.NewLine, newLine, StringComparison.Ordinal))
        {
            return;
        }

        document.NewLine = newLine;
        StatusMessage = $"改行コードを {document.NewLineLabel} に変更しました";
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task CloseTabAsync(WorkspaceTabViewModel? tab)
    {
        return tab is null ? Task.CompletedTask : CloseTabCoreAsync(tab);
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task CheckForUpdatesAsync()
        => _dialogs.CheckForUpdatesAsync(manually: true);

    [RelayCommand(CanExecute = nameof(CanUndo))]
    private void Undo()
    {
        if (SelectedDocument is not { } document)
        {
            return;
        }

        document.EditorDocument.UndoStack.Undo();
        ShowHistoryResult(document);
        ReportNotRecorded("元に戻す・やり直すは再生できません");
    }

    [RelayCommand(CanExecute = nameof(CanRedo))]
    private void Redo()
    {
        if (SelectedDocument is not { } document)
        {
            return;
        }

        document.EditorDocument.UndoStack.Redo();
        ShowHistoryResult(document);
        ReportNotRecorded("元に戻す・やり直すは再生できません");
    }

    private static void ShowHistoryResult(DocumentViewModel document)
    {
        if (document.IsEditorVisible)
        {
            document.RequestReveal();
        }
    }

    [RelayCommand(CanExecute = nameof(IsDocumentSelected))]
    private async Task GoToLineAsync()
    {
        var document = SelectedDocument;
        if (document is null)
        {
            return;
        }

        var line = await _dialogs.PickLineNumberAsync(document.CurrentLine, document.LineCount);
        if (line is null)
        {
            return;
        }

        document.CaretIndex = document.GetLineStartOffset(line.Value);
        document.RequestReveal();
        StatusMessage = $"行 {line.Value:N0} へ移動しました";
        ReportNotRecorded("行番号の入力が必要です");
    }

    private void InsertContentTab(WorkspaceTabViewModel tab)
    {
        tab.PinStateChanged += OnTabPinStateChanged;

        if (tab.IsPinned)
        {
            Tabs.Insert(PinnedCount(), tab);
            RefreshMonitoredFiles();
            return;
        }

        var settingsIndex = IndexOfSettingsTab();
        if (settingsIndex < 0)
        {
            Tabs.Add(tab);
        }
        else
        {
            Tabs.Insert(settingsIndex, tab);
        }

        RefreshMonitoredFiles();
    }

    internal async Task<bool> ProcessExternalFileChangeAsync(string changedPath)
    {
        var fullPath = changedPath;
        using var work = AcceptRead(() => fullPath, FindOpenFileTab(fullPath) as DocumentViewModel);
        await work.StartAsync();
        try
        {
            if (FindOpenFileTab(fullPath) is not DocumentViewModel document
                || await IsOtherItemAsync(document, fullPath))
            {
                return CompleteExternalFileChange(fullPath);
            }

            TextDocumentContent content;
            try
            {
                content = await _files.ReadPreferringAsync(fullPath, document.DiskEncoding);
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                MarkDocumentMissing(document);
                return CompleteExternalFileChange(fullPath);
            }

            var closedWhileChanged = false;
            if (!document.HasSavedContentBaseline)
            {
                if (document.TryMatchUnsavedWithDisk(content) is { } alreadySaved)
                {
                    document.Load(document.FilePath!, alreadySaved);
                    return CompleteExternalFileChange(fullPath);
                }

                if (!document.ChangedSinceRestore(content))
                {
                    document.RememberSavedContentBaseline(content);
                    return CompleteExternalFileChange(fullPath);
                }

                closedWhileChanged = true;
            }

            if (document.MatchesDiskBytes(content) || document.MatchesSavedContent(content))
            {
                document.MarkSavedContentPresent(content);
                return CompleteExternalFileChange(fullPath);
            }

            if (document.ConflictsWithDisk && document.RefusedDiskStamp is { } refused && content.DiskStamp == refused)
            {
                return CompleteExternalFileChange(fullPath);
            }

            var reloadState = DocumentEditState.Capture(document);
            var asks = document.IsModified;
            var answer = !asks ? null : await _dialogs.ConfirmAsync(
                "ファイルが外部で変更されました",
                closedWhileChanged
                    ? $"{document.DisplayName} は前回の終了後に別のプログラムで変更されました。\n\n"
                        + "復元した未保存の編集を破棄して、ディスクの内容を読み込みますか？\n"
                        + "「いいえ」を選ぶと復元した編集を維持し、保存するとディスクの内容を上書きします。"
                    : $"{document.DisplayName} は別のプログラムで変更されました。\n\n"
                        + "未保存の編集を破棄して、ディスクの内容を読み込みますか？\n"
                        + "「いいえ」を選ぶと編集を維持し、保存するとディスクの内容を上書きします。",
                () =>
                {
                    reloadState = DocumentEditState.Capture(document);
                    return Tabs.Contains(document) && IsDocumentAt(document, fullPath) && document.IsModified;
                });
            if (answer is null && (!Tabs.Contains(document) || !IsDocumentAt(document, fullPath)))
            {
                return CompleteExternalFileChange(fullPath);
            }

            if (asks && answer is null)
            {
                content = await _files.ReadPreferringAsync(fullPath, document.DiskEncoding);
                if (document.MatchesDiskBytes(content) || document.MatchesSavedContent(content))
                {
                    document.MarkSavedContentPresent(content);
                    return CompleteExternalFileChange(fullPath);
                }
            }

            if (answer == false)
            {
                if (Tabs.Contains(document) && IsDocumentAt(document, fullPath))
                {
                    document.KeepOverDiskContent(content);
                }

                StatusMessage = $"{document.DisplayName} の外部変更は保留しました（編集中の内容を保持しています）";
                return CompleteExternalFileChange(fullPath);
            }

            if (!Tabs.Contains(document) || !IsDocumentAt(document, fullPath)
                || !reloadState.Matches(document))
            {
                document.MarkConflictingWithDisk();
                StatusMessage = $"{document.DisplayName} の外部変更は保留しました（確認中の編集を保持しています）";
                return CompleteExternalFileChange(fullPath);
            }

            document.Load(document.FilePath!, content);
            StatusMessage = $"{document.DisplayName} の外部変更を読み込みました";
            return CompleteExternalFileChange(fullPath);
        }
        catch (Exception ex)
        {
            AppLogger.For<MainWindowViewModel>().Error($"外部変更を読み込めませんでした: {fullPath}", ex);
            if (_reportedExternalReloadErrors.Add(fullPath))
            {
                await _dialogs.ShowErrorAsync("外部変更を読み込めません", $"{fullPath}\n\n{ex.Message}");
            }
            else
            {
                StatusMessage = $"{Path.GetFileName(fullPath)} の外部変更をまだ読み込めません";
            }

            return false;
        }
    }

    private static bool IsDocumentAt(DocumentViewModel document, string fullPath)
        => document.FilePath is { } path && FileNameRules.ArePathsEqual(path, fullPath);

    private bool CompleteExternalFileChange(string fullPath)
    {
        _reportedExternalReloadErrors.Remove(fullPath);
        return true;
    }

    private void OnTabPinStateChanged(object? sender, EventArgs args)
    {
        if (sender is not WorkspaceTabViewModel tab || tab.IsSettingsTab)
        {
            return;
        }

        if (tab.IsPinned)
        {
            tab.IsPreview = false;
        }

        var oldIndex = Tabs.IndexOf(tab);
        if (oldIndex < 0)
        {
            return;
        }

        var targetIndex = Tabs
            .Where(item => !ReferenceEquals(item, tab))
            .TakeWhile(item => item.IsPinned && !item.IsSettingsTab)
            .Count();
        if (targetIndex != oldIndex)
        {
            MoveTab(tab, targetIndex);
        }

        StatusMessage = tab.IsPinned
            ? $"{tab.TabTitle} をピン留めしました"
            : $"{tab.TabTitle} のピン留めを解除しました";
    }

    private int IndexOfSettingsTab()
    {
        for (var index = 0; index < Tabs.Count; index++)
        {
            if (Tabs[index].IsSettingsTab)
            {
                return index;
            }
        }

        return -1;
    }

    private void EnsureSettingsTab(bool select)
    {
        if (SettingsTab is null)
        {
            SettingsTab = new SettingsTabViewModel(
                Options,
                CheckForUpdatesCommand,
                _dialogs.ShowErrorAsync,
                CloseTabCoreAsync);
            Tabs.Add(SettingsTab);
        }

        if (select)
        {
            SelectedTab = SettingsTab;
        }
    }

    private Task CloseTabCoreAsync(WorkspaceTabViewModel tab) => CloseTabCoreAsync(tab, recordClosed: true);

    private async Task CloseTabCoreAsync(WorkspaceTabViewModel tab, bool recordClosed)
    {
        StopMacro();
        if (!_closingTabs.Add(tab))
        {
            return;
        }

        try
        {
            await CloseClaimedTabAsync(tab, recordClosed);
        }
        finally
        {
            _closingTabs.Remove(tab);
        }
    }

    private readonly HashSet<WorkspaceTabViewModel> _closingTabs = [];

    private bool IsAwaitingWrite(DocumentViewModel document)
        => document.IsModified || Order.HasPendingWrite(document);

    private async Task CloseClaimedTabAsync(WorkspaceTabViewModel tab, bool recordClosed)
    {
        if (tab is DocumentViewModel modified && IsAwaitingWrite(modified)
            && (await ResolveUnsavedAsync(modified, () => Tabs.Contains(modified) && IsAwaitingWrite(modified)) == false
                || !Tabs.Contains(modified)))
        {
            return;
        }

        if (recordClosed && Tabs.Contains(tab) && GetTabFilePath(tab) is { } closedPath)
        {
            RecordClosedTab(closedPath);
        }

        var wasLastContentTab = IsContentTab(tab)
            && !Tabs.Any(item => !ReferenceEquals(item, tab) && IsContentTab(item));
        var wasSelected = ReferenceEquals(SelectedTab, tab);
        RemoveTabCore(tab);
        if (!wasLastContentTab || Tabs.Contains(tab))
        {
            return;
        }

        if (SettingsTab is { } settings && Tabs.Contains(settings))
        {
            if (wasSelected)
            {
                SelectedTab = settings;
            }
            return;
        }

        LastTabClosed?.Invoke();
    }

    internal event Action? LastTabClosed;

    private static bool IsContentTab(WorkspaceTabViewModel tab)
        => tab is DocumentViewModel or PdfDocumentViewModel or GrepResultTabViewModel;

    internal void RemoveTabCore(WorkspaceTabViewModel tab)
    {
        if (!Tabs.Contains(tab))
        {
            return;
        }

        if (tab is DocumentViewModel document)
        {
            RememberCaretPosition(document);
            document.PropertyChanged -= OnDocumentPropertyChanged;
        }
        else if (tab is PdfDocumentViewModel pdf)
        {
            pdf.Dispose();
        }
        else if (tab is GrepResultTabViewModel grep)
        {
            grep.Dispose();
        }
        else if (tab is SettingsTabViewModel)
        {
            SettingsTab = null;
        }

        var closingIndex = Tabs.IndexOf(tab);
        tab.PinStateChanged -= OnTabPinStateChanged;
        Tabs.Remove(tab);
        RefreshMonitoredFiles();

        if (!Tabs.Any(IsContentTab))
        {
            NewDocument();
            return;
        }

        if (ReferenceEquals(SelectedTab, tab) || SelectedTab is null)
        {
            var nextIndex = Math.Clamp(closingIndex, 0, Tabs.Count - 1);
            SelectedTab = Tabs[nextIndex];
        }
    }

    private async Task<bool?> ResolveUnsavedAsync(
        DocumentViewModel document, Func<bool> stillNeeded, Action<CloseState>? discarded = null)
    {
        DocumentEditState confirmedState = default;
        CloseState shown = default;
        var answer = await _dialogs.ConfirmUnsavedAsync(
            () => document.DisplayName,
            () =>
            {
                if (!stillNeeded())
                {
                    return false;
                }

                confirmedState = DocumentEditState.Capture(document);
                shown = CloseState.Capture(document);
                return true;
            });
        if (answer is not { } decision)
        {
            return null;
        }

        if (decision == UnsavedDocumentDecision.Discard)
        {
            discarded?.Invoke(shown);
        }

        return decision switch
        {
            UnsavedDocumentDecision.Save => await SaveBeforeClosingAsync(document),
            UnsavedDocumentDecision.Discard => confirmedState.Matches(document),
            _ => false,
        };
    }

    private async Task<bool> SaveBeforeClosingAsync(DocumentViewModel document)
    {
        StatusMessage = $"{document.DisplayName} の保存を待っています";
        var outcome = await SaveDocumentAsync(document, saveAs: false, onlyIfUnsaved: true);
        return outcome is SaveOutcome.Saved or SaveOutcome.Unneeded && !document.IsModified;
    }

    private async Task<SaveOutcome> SaveDocumentAsync(
        DocumentViewModel document,
        bool saveAs,
        bool revealConflict = false,
        bool onlyIfUnsaved = false,
        Work? accepted = null)
    {
        if (!saveAs && accepted is null && (document.FilePath is not null || !_pickingSavePaths.Contains(document))
            && Order.JoinableSave(document) is { } earlier)
        {
            earlier.Joined = true;
            await earlier.Done;
            return !Tabs.Contains(document) ? SaveOutcome.Gone
                : document.IsModified ? SaveOutcome.Stopped
                : SaveOutcome.Saved;
        }

        using var own = accepted is null ? AcceptSave(document, saveAs) : null;
        var work = accepted ?? own!;
        if (!Tabs.Contains(document))
        {
            return SaveOutcome.Gone;
        }

        var revealFrom = revealConflict && ReferenceEquals(SelectedTab, document) ? document : null;
        if ((saveAs || document.FilePath is null) && _pickingSavePaths.Contains(document))
        {
            StatusMessage = $"{document.DisplayName} の保存先は選択中です";
            return SaveOutcome.Stopped;
        }

        if (!saveAs && document.FilePath is null)
        {
            if (!await work.TurnAsync() || !Tabs.Contains(document))
            {
                return NotStarted(document, work);
            }

            if (onlyIfUnsaved && !IsUnsaved(document))
            {
                return SaveOutcome.Unneeded;
            }
        }

        var path = saveAs ? null : document.FilePath;
        var freeWhenPicked = false;
        if (path is null)
        {
            _pickingSavePaths.Add(document);
            try
            {
                path = await _dialogs.PickSavePathAsync(document.DisplayName);
            }
            finally
            {
                _pickingSavePaths.Remove(document);
            }

            if (path is null)
            {
                StatusMessage = "保存をキャンセルしました";
                return SaveOutcome.Stopped;
            }

            work.Add(path);
            freeWhenPicked = !await _files.FileExistsAsync(path);
            var picked = await _files.ResolvePathAsync(path);
            if (picked.UnusableName is { } unusable)
            {
                await _dialogs.ShowErrorAsync("この名前は扱えません", FileNameRules.UnusableNameMessage(unusable));
                return SaveOutcome.Stopped;
            }

            path = picked.FullPath;
            work.Add(path);
        }

        if (!await work.StartAsync() || !Tabs.Contains(document))
        {
            return NotStarted(document, work);
        }

        if (onlyIfUnsaved && !IsUnsaved(document))
        {
            return SaveOutcome.Unneeded;
        }

        if (!saveAs && document.FilePath is { } currentPath)
        {
            path = currentPath;
        }

        try
        {
            if (FindOpenFileTab(path, document) is { } existing)
            {
                if (revealFrom is not null && ReferenceEquals(SelectedTab, revealFrom))
                {
                    SelectedTab = existing;
                }

                StatusMessage = $"{Path.GetFileName(path)} は別のタブで開かれているため保存できません";
                await _dialogs.ShowErrorAsync("保存先は既に開かれています",
                    "別の保存先を選ぶか、保存先のタブを閉じてからもう一度保存してください。編集内容は保持しています。");
                return SaveOutcome.Stopped;
            }

            if (document.FilePath is { } ownPath && FileNameRules.ArePathsEqual(ownPath, path))
            {
                if (!await ConfirmOverwritingExternalChangeAsync(document))
                {
                    return SaveOutcome.Stopped;
                }
            }
            else if (freeWhenPicked && await _files.FileExistsAsync(path)
                && !await ConfirmOverwritingAppearedFileAsync(document, path))
            {
                return SaveOutcome.Stopped;
            }

            if (!Tabs.Contains(document))
            {
                return SaveOutcome.Gone;
            }

            var savedContent = document.CreateSaveContent();
            var savedVersion = document.EditorDocument.Version;
            var writing = DocumentEditState.Capture(document);
            work.HasNewerText = () => !writing.Matches(document);
            var written = await _files.WriteStampedAsync(path, savedContent, Options.CreateBackupOnSave);
            document.MarkSaved(path, written, savedVersion);
            RememberCaretPosition(document);
            StatusMessage = document.IsModified
                ? $"{document.DisplayName} を保存しました（保存中の変更は未保存です）"
                : $"{document.DisplayName} を保存しました";
            if (saveAs)
            {
                Order.Supersede(work);
            }

            return SaveOutcome.Saved;
        }
        catch (Exception ex)
        {
            AppLogger.For<MainWindowViewModel>().Error($"ファイルを保存できませんでした: {path}", ex);
            await _dialogs.ShowErrorAsync(
                "ファイルを保存できません",
                $"{path}\n\n{ex.Message}");
            return SaveOutcome.Stopped;
        }
    }

    private SaveOutcome NotStarted(DocumentViewModel document, Work work)
        => !Tabs.Contains(document) ? SaveOutcome.Gone
            : work.Superseded ? SaveOutcome.Saved
            : SaveOutcome.Stopped;

    private async Task<bool> ConfirmOverwritingExternalChangeAsync(DocumentViewModel document)
    {
        string problem;
        try
        {
            if (!await document.DiffersFromDiskAsync(_files))
            {
                return true;
            }

            problem = "最後に確認した後に、別のプログラムで変更されています。";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLogger.For<MainWindowViewModel>().Warn($"保存先の内容を確認できませんでした: {document.FilePath}", ex);
            problem = "ディスクの内容を確認できません。";
        }

        var checkedPath = document.FilePath;
        var seen = checkedPath is null ? null : await Task.Run(() => DiskStamp.TryRead(checkedPath));

        if (await _dialogs.ConfirmAsync(
                "ファイルが外部で変更されました",
                $"{document.DisplayName} は{problem}\n\n上書きして保存しますか？\n"
                + "「いいえ」を選ぶと保存せず、編集中の内容を保持します（ディスクの内容は「開き直し」で読み込めます）。",
                () => Tabs.Contains(document)) != false)
        {
            return true;
        }

        document.MarkConflictingWithDisk(seen);
        StatusMessage = $"{document.DisplayName} は保存しませんでした（ディスクの内容を保持しています）";
        return false;
    }

    private async Task<bool> ConfirmOverwritingAppearedFileAsync(DocumentViewModel document, string path)
    {
        var name = Path.GetFileName(path);
        if (await _dialogs.ConfirmAsync(
                "同じ名前のファイルがあります",
                $"保存先を選んだ後に {name} が作られました。\n\n上書きして保存しますか？\n"
                + "「いいえ」を選ぶと保存せず、編集中の内容を保持します。",
                () => Tabs.Contains(document)) != false)
        {
            return true;
        }

        StatusMessage = $"{document.DisplayName} は保存しませんでした（{name} は変えていません）";
        return false;
    }

    private WorkspaceTabViewModel? FindOpenFileTab(string fullPath, WorkspaceTabViewModel? except = null)
        => Tabs.FirstOrDefault(tab => !ReferenceEquals(tab, except)
            && GetTabFilePath(tab) is { } tabPath
            && FileNameRules.ArePathsEqual(tabPath, fullPath));

    private async Task<bool> IsOtherItemAsync(WorkspaceTabViewModel tab, string fullPath)
        => GetTabFilePath(tab) is { } tabPath
            && !string.Equals(tabPath, fullPath, StringComparison.Ordinal)
            && !await _files.IsSameItemAsync(tabPath, fullPath);

    private async Task<bool> RefuseOtherItemAsync(WorkspaceTabViewModel tab, string fullPath)
    {
        if (!await IsOtherItemAsync(tab, fullPath))
        {
            return false;
        }

        await _dialogs.ShowErrorAsync(
            "ファイルを開けません",
            $"{fullPath}\n\n大文字と小文字だけが違う別のファイルが開いています。そのタブを閉じてから開いてください。");
        return true;
    }

    private async Task<bool> WasVisitedAsync(List<string> visited, string fullPath)
    {
        foreach (var other in visited)
        {
            if (await _files.IsSameItemAsync(other, fullPath))
            {
                return true;
            }
        }

        return false;
    }

    public Task<bool> ConfirmExitAsync()
        => _dialogs.ConfirmAsync("Fumilume の終了", "Fumilume を終了しますか？");

    private async Task<bool> ConfirmLargeFileAsync(string fullPath, bool requireTextReader = false)
    {
        if (await _files.GetLengthAsync(fullPath) is not { } length)
        {
            return true;
        }

        if (requireTextReader && length > Array.MaxLength)
        {
            StatusMessage = $"{Path.GetFileName(fullPath)} は読み込める上限を超えています";
            await _dialogs.ShowErrorAsync(
                "ファイルを開けません",
                $"{fullPath}\n\nテキストとして読み込める上限 "
                + $"({Array.MaxLength / 1024.0 / 1024.0:N1} MB) を超えています。");
            return false;
        }

        if (!Options.WarnOnLargeFile)
        {
            return true;
        }

        var thresholdBytes = (long)Options.LargeFileThresholdMegabytes * 1024 * 1024;
        if (length <= thresholdBytes)
        {
            return true;
        }

        return await _dialogs.ConfirmAsync(
            "大きなファイルを開きます",
            $"{Path.GetFileName(fullPath)} は {length / 1024.0 / 1024.0:N1} MB あります。\n開くまで時間がかかることがあります。続けますか？");
    }

    private void RestoreCaretPosition(DocumentViewModel document, string fullPath)
    {
        if (!Options.RestoreCaretPosition ||
            !Options.Settings.TryGetCaretPosition(fullPath, out var offset))
        {
            return;
        }

        document.CaretIndex = Math.Clamp(offset, 0, document.EditorDocument.TextLength);
        document.RequestReveal();
    }

    private void RememberCaretPosition(DocumentViewModel document)
    {
        if (RecordCaretPosition(document))
        {
            Options.Persist();
        }
    }

    private bool RecordCaretPosition(DocumentViewModel document)
    {
        if (!Options.RestoreCaretPosition || document.FilePath is not { } path)
        {
            return false;
        }

        Options.Settings.RememberCaretPosition(path, document.CaretIndex);
        return true;
    }

    partial void OnSelectedTabChanged(WorkspaceTabViewModel? oldValue, WorkspaceTabViewModel? newValue)
    {
        if (oldValue is PdfDocumentViewModel oldPdf) oldPdf.PropertyChanged -= OnPdfSelectionPropertyChanged;
        if (newValue is PdfDocumentViewModel newPdf)
        {
            newPdf.PropertyChanged += OnPdfSelectionPropertyChanged;
            newPdf.CopyCommand = CopyPdfSelectionCommand;
            newPdf.Activate();
        }
        CopyPdfSelectionCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanUndo));
        OnPropertyChanged(nameof(CanRedo));
        NotifyDocumentCommandsChanged();
        SidePanel.ConnectDocument(SelectedDocument);
        OnFolderSelectedTabChanged();
        StopMacroWaitingForAnotherDocument(newValue);
    }

    private void OnDocumentPropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(DocumentViewModel.FilePath))
        {
            RefreshMonitoredFiles();
        }

        if (args.PropertyName == nameof(DocumentViewModel.IsModified))
        {
            if (sender is DocumentViewModel { IsModified: true } modified)
            {
                modified.IsPreview = false;
            }
            SaveAllCommand.NotifyCanExecuteChanged();
        }

        if (!ReferenceEquals(sender, SelectedDocument))
        {
            return;
        }

        if (args.PropertyName is nameof(DocumentViewModel.DisplayTitle)
            or nameof(DocumentViewModel.TabTitle)
            or nameof(DocumentViewModel.FilePath))
        {
            OnPropertyChanged(nameof(WindowTitle));
            OnPropertyChanged(nameof(CurrentPath));
            ReloadCommand.NotifyCanExecuteChanged();
            TogglePreviewCommand.NotifyCanExecuteChanged();
            RunEditorCommandCommand.NotifyCanExecuteChanged();
        }

        if (args.PropertyName == nameof(DocumentViewModel.IsCsvPreview))
        {
            RunEditorCommandCommand.NotifyCanExecuteChanged();
            if (IsCommandPaletteOpen)
            {
                RefreshCommandPaletteResults();
            }
        }

        if (args.PropertyName == nameof(DocumentViewModel.CanUndo))
        {
            OnPropertyChanged(nameof(CanUndo));
            UndoCommand.NotifyCanExecuteChanged();
        }

        if (args.PropertyName == nameof(DocumentViewModel.CanRedo))
        {
            OnPropertyChanged(nameof(CanRedo));
            RedoCommand.NotifyCanExecuteChanged();
        }
    }

    private int _monitoredFilesRefreshDeferrals;

    private bool _monitoredFilesRefreshPending;

    private void BeginDeferMonitoredFilesRefresh() => _monitoredFilesRefreshDeferrals++;

    private void EndDeferMonitoredFilesRefresh()
    {
        if (--_monitoredFilesRefreshDeferrals == 0 && _monitoredFilesRefreshPending)
        {
            _monitoredFilesRefreshPending = false;
            RefreshMonitoredFiles();
        }
    }

    private void RefreshMonitoredFiles()
    {
        if (_monitoredFilesRefreshDeferrals > 0)
        {
            _monitoredFilesRefreshPending = true;
            return;
        }

        var paths = Documents
            .Select(document => document.FilePath)
            .OfType<string>()
            .ToArray();
        _reportedExternalReloadErrors.RemoveWhere(path =>
            !paths.Contains(path, StringComparer.OrdinalIgnoreCase));
        try
        {
            _fileChangeMonitor?.SetPaths(paths);
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private void NotifyDocumentCommandsChanged()
    {
        UndoCommand.NotifyCanExecuteChanged();
        RedoCommand.NotifyCanExecuteChanged();
        SaveCommand.NotifyCanExecuteChanged();
        SaveAsCommand.NotifyCanExecuteChanged();
        SaveAllCommand.NotifyCanExecuteChanged();
        ReloadCommand.NotifyCanExecuteChanged();
        TogglePreviewCommand.NotifyCanExecuteChanged();
        RunEditorCommandCommand.NotifyCanExecuteChanged();
        GoToLineCommand.NotifyCanExecuteChanged();
    }

    private void RemovePristineInitialDocument()
    {
        if (Tabs.Count(IsContentTab) <= 1)
        {
            return;
        }

        var pristine = Documents.FirstOrDefault(IsPristine);
        if (pristine is null)
        {
            return;
        }

        RemovePristineDocument(pristine);
    }

    private void RemovePristineDocument(DocumentViewModel pristine)
    {
        DetachDocument(pristine);
        pristine.PinStateChanged -= OnTabPinStateChanged;
        Tabs.Remove(pristine);
    }

    private bool IsPristine(DocumentViewModel document)
        => IsBlankUntitled(document)
            && Order.LatestSave(document) is null
            && !document.CanUndo
            && !document.CanRedo;

    private static bool IsBlankUntitled(DocumentViewModel document)
        => document.FilePath is null
            && !document.IsModified
            && !document.IsPinned
            && document.EditorDocument.TextLength == 0;

    private void DetachDocument(DocumentViewModel document)
        => document.PropertyChanged -= OnDocumentPropertyChanged;

    private static string UntitledNameFor(int sequence)
        => sequence <= 1 ? "無題" : UntitledPrefix + sequence.ToString();
}
