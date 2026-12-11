using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Fumilume.Models;
using Fumilume.Services;

namespace Fumilume.ViewModels;

public sealed partial class MainWindowViewModel : ObservableObject
{
    /// <summary>2 枚目以降の未保存文書に付く名前の前置き（採番の読み書きで共有する）。</summary>
    private const string UntitledPrefix = "無題 ";

    private readonly IDocumentFileService _files;
    private readonly IEditorDialogService _dialogs;
    private readonly IGrepService _grep;
    private readonly IExternalFileChangeMonitor? _fileChangeMonitor;
    private readonly HashSet<string> _reportedExternalReloadErrors = new(StringComparer.OrdinalIgnoreCase);
    // 開く・復元・保存先の確定を直列化し、同一パスを複数タブへ割り当てない。
    private readonly SemaphoreSlim _openPathsGate = new(1, 1);
    private int _untitledSequence;

    private readonly record struct DocumentEditState(object Version, DocumentEncoding Encoding, string NewLine)
    {
        public static DocumentEditState Capture(DocumentViewModel document)
            => new(document.EditorDocument.Version, document.Encoding, document.NewLine);

        public bool Matches(DocumentViewModel document)
            => ReferenceEquals(Version, document.EditorDocument.Version)
                && Encoding == document.Encoding
                && string.Equals(NewLine, document.NewLine, StringComparison.Ordinal);
    }

    /// <summary>起動時の復元処理。終了時はこれの完了を待ってからセッションを書き直す。</summary>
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
        // 検索は読み込みの経路を文書と揃えたいので、既定では同じファイルサービスの上に組む。
        _grep = grep ?? new GrepService(files);
        _fileChangeMonitor = fileChangeMonitor;
        Options = new AppOptionsViewModel(settings ?? new AppSettings());

        SidePanel = new SidePanelViewModel(Options.SidePanel, Options.SidePanelOpen);
        SidePanel.KindChanged += Options.RememberSidePanel;
        SidePanel.OpenChanged += Options.RememberSidePanelOpen;
        _folderTreeVisibleCache = SidePanel.IsExplorerPanel;
        SidePanel.PropertyChanged += OnSidePanelPropertyChanged;
        if (SidePanel.IsFolderTreePanel) OnComputerTreeKindChanged(true);
        SidePanel.StatusChanged += message => StatusMessage = message;
        NewDocument();
    }

    /// <summary>ファイル・フォルダへのシェル操作（改名・削除・クリップボード・表示・ターミナル）。</summary>
    internal IShellFileService ShellFiles { get; }

    /// <summary>タブ一覧。文書タブと設定タブが同じ並びに入る。</summary>
    public ObservableCollection<WorkspaceTabViewModel> Tabs { get; } = [];

    /// <summary>エディタ本体と設定タブが共有するオプション。</summary>
    public AppOptionsViewModel Options { get; }

    /// <summary>面の選択・解析・選択文書の購読をまとめて所有する。</summary>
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

    /// <summary>開かれている設定タブ（無ければ null）。設定ビューの DataContext をここへ直接
    /// 差し込むことで、文書タブを選んでいる間に設定ビューが文書へバインドされるのを避ける。</summary>
    [ObservableProperty]
    private SettingsTabViewModel? _settingsTab;

    /// <summary>選択中のタブが文書ならそれ。設定タブのときは null。</summary>
    public DocumentViewModel? SelectedDocument => SelectedTab as DocumentViewModel;

    public bool IsDocumentSelected => SelectedTab is DocumentViewModel;

    public bool IsSettingsSelected => SelectedTab is SettingsTabViewModel;

    public PdfDocumentViewModel? SelectedPdf => SelectedTab as PdfDocumentViewModel;

    public bool IsPdfSelected => SelectedTab is PdfDocumentViewModel;

    public GrepResultTabViewModel? SelectedGrep => SelectedTab as GrepResultTabViewModel;

    public bool IsGrepSelected => SelectedTab is GrepResultTabViewModel;

    /// <summary>開いている文書だけを取り出す（未保存確認や重複オープンの判定に使う）。</summary>
    public IEnumerable<DocumentViewModel> Documents => Tabs.OfType<DocumentViewModel>();

    public bool CanUndo => SelectedDocument?.CanUndo == true;

    public bool CanRedo => SelectedDocument?.CanRedo == true;

    public string WindowTitle => $"{SelectedTab?.TabTitle ?? "Fumilume"} - Fumilume";

    public string CurrentPath => SelectedDocument?.PathDisplay
        ?? SelectedPdf?.FilePath
        ?? SelectedGrep?.Query.Describe()
        ?? "新しいテキスト文書";

    /// <summary>起動時の復元と引数のオープン。戻り値は <see cref="PersistSessionStateAsync"/> が待つ。</summary>
    public Task InitializeAsync(IEnumerable<string> startupArgs)
        => _initialization = InitializeCoreAsync(startupArgs);

    /// <summary>別プロセスから転送された起動引数を、初回復元の完了後に開く。</summary>
    public async Task OpenForwardedPathsAsync(IEnumerable<string> startupArgs)
    {
        await WaitForInitializationAsync();
        await OpenPathsAsync(startupArgs.Where(File.Exists));
    }

    private async Task InitializeCoreAsync(IEnumerable<string> startupArgs)
    {
        // 前回終了時のタブを先に戻し、起動引数のファイルはその上へ開く（引数のタブが前面に来る）。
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
            // フォルダを開くとエクスプローラー面へ切り替わるので、前回の選択（設定の SidePanel）を覚えておく。
            var savedKind = SidePanel.Kind;
            await OpenFolderPathCoreAsync(session.FolderPath, openSidePanel: false);
            if (!(session.FolderTreeVisible && HasFolder))
            {
                SidePanel.Kind = savedKind is SidePanelKind.Explorer ? SidePanel.LastContentKind : savedKind;
            }
        }

        var paths = startupArgs.Where(File.Exists).ToArray();
        if (paths.Length > 0)
        {
            await OpenPathsAsync(paths);
        }

        // 前回終了時に設定タブを開いていたなら同じ状態へ戻す（選択は文書のまま）。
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

    public async Task<bool> CanCloseAsync()
    {
        // タブを復元する設定なら、未保存でもそのまま閉じられる（内容は次回起動時に戻る）。
        // 個別のタブを閉じるときは今までどおり確認する（そのタブは復元対象から外れるため）。
        if (Options.RestoreSession)
        {
            return true;
        }

        var closingStates = Documents.ToDictionary(document => document, DocumentEditState.Capture);
        foreach (var document in closingStates.Keys.Where(item => item.IsModified).ToArray())
        {
            if (!await ResolveUnsavedAsync(document))
            {
                return false;
            }
            closingStates[document] = DocumentEditState.Capture(document);
        }

        // 別の文書への確認中に入力された内容にも、終了の許可を流用しない。
        return Documents.All(document => closingStates.TryGetValue(document, out var state)
            && state.Matches(document));
    }

    /// <summary>
    /// 終了時に、次回復元したい状態を書き戻す。
    ///
    /// 未保存の文書は「確認せずに閉じる代わりにセッションへ預ける」約束なので、預け先へ書けなかった
    /// ときは終了させない。書けたか（＝閉じてよいか）を戻り値で返す。
    /// </summary>
    public async Task<bool> PersistSessionStateAsync(bool requireSuccessfulSave = false)
    {
        // OnOpened より前は前回セッションがまだ正本。空の初期タブで上書きしてはいけない。
        if (_initialization is null)
        {
            return !requireSuccessfulSave;
        }

        // 復元の途中で書くと、まだ戻していないタブの控えを「使われていない」と判断して消してしまう。
        await WaitForInitializationAsync();

        if (TryPersistSessionState())
        {
            return true;
        }

        // 失われるものが無ければ、保存できなくても終了は妨げない。
        if (!requireSuccessfulSave && !Documents.Any(document => document.IsModified))
        {
            return true;
        }

        await _dialogs.ShowErrorAsync(
            requireSuccessfulSave ? "セッションを保存できません" : "未保存の内容を引き継げません",
            $"作業中の内容を {AppStoragePaths.Directory} へ控えられませんでした。\n\n"
            + "空き容量とアクセス権を確認するか、必要な文書を保存してから終了してください。");
        return false;
    }

    /// <summary>
    /// OS 終了ではダイアログや非同期待機を挟めないため、現在の状態を同期的に控える。
    /// 初回復元中は、現在の編集内容へ未処理の前回タブを混ぜてどちらも欠落させない。
    /// </summary>
    internal bool PersistSessionStateForShutdown()
        => _initialization is null || TryPersistSessionState();

    private bool TryPersistSessionState()
    {
        // 位置はメモリ上で控え、直後の Persist で 1 回だけ書き出す。
        foreach (var document in Documents)
        {
            RecordCaretPosition(document);
        }

        Options.Persist();

        if (!Options.RestoreSession)
        {
            // 復元しない設定へ切り替えたあとに古い控えが残らないようにする。
            _sessionLoadFailed = false;
            _sessionRecoveryDeferred = false;
            SessionStateService.Clear();
            return true;
        }

        if (_sessionLoadFailed)
        {
            // 読めない主一覧と、それが参照している控えには触れず、今回の編集を別一覧へ退避する。
            return SessionStateService.SaveRecovery(
                CaptureSession(),
                replaceExisting: !_sessionRecoveryDeferred);
        }

        return SessionStateService.Save(CaptureSession(), clearRecovery: !_sessionRecoveryDeferred);
    }

    /// <summary>起動時の復元が終わるのを待つ。失敗していても終了処理は続ける。</summary>
    private async Task WaitForInitializationAsync()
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

    /// <summary>設定タブを開く（既に開いていればそれを選ぶ）。</summary>
    [RelayCommand]
    private void OpenSettings() => EnsureSettingsTab(select: true);

    [RelayCommand]
    private async Task OpenAsync()
    {
        var paths = await _dialogs.PickOpenPathsAsync();
        await OpenPathsAsync(paths);
    }

    /// <summary>フォルダを横断して探す（秀丸の grep 相当）。結果は専用のタブへ並べる。</summary>
    [RelayCommand]
    private async Task GrepAsync()
    {
        var query = await _dialogs.PickGrepQueryAsync(CreateInitialGrepQuery());
        if (query is null)
        {
            return;
        }

        // 次に開くときの初期値として、条件をそのまま覚えておく。
        Options.RememberGrepQuery(query);

        var tab = new GrepResultTabViewModel(query, _grep, OpenGrepMatchAsync, CloseTabCoreAsync);
        InsertContentTab(tab);
        SelectedTab = tab;
        await tab.RunAsync();
        StatusMessage = tab.Status;
    }

    /// <summary>探す文字列は選択中の語、探す場所は今の文書のフォルダを初期値にする。</summary>
    private GrepQuery CreateInitialGrepQuery()
    {
        var settings = Options.Settings;
        var pattern = SelectedDocument?.SelectedText is { Length: > 0 } selected && !selected.Contains('\n')
            ? selected
            : settings.GrepPattern;
        var folder = FolderPath ?? (SelectedDocument?.FilePath is { } path
            ? Path.GetDirectoryName(path) ?? settings.GrepFolder
            : settings.GrepFolder);
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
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

    /// <summary>検索結果の 1 行からファイルを開き、その行を選択して見せる。</summary>
    private async Task OpenGrepMatchAsync(GrepMatch match)
    {
        await OpenPathsAsync([match.FilePath]);
        if (SelectedDocument is not { } document)
        {
            return;
        }

        var editorDocument = document.EditorDocument;
        var lineNumber = Math.Clamp(match.LineNumber, 1, editorDocument.LineCount);
        var line = editorDocument.GetLineByNumber(lineNumber);

        // 一致した桁へカーソルを置き、行全体を選択して目で追えるようにする。
        document.CaretIndex = Math.Clamp(line.Offset + match.Column - 1, line.Offset, line.EndOffset);
        document.SelectionStart = line.Offset;
        document.SelectionLength = line.Length;
        StatusMessage = $"{Path.GetFileName(match.FilePath)} の {lineNumber:N0} 行目へ移動しました";
    }

    public async Task OpenPathsAsync(IEnumerable<string> paths)
    {
        // 起動引数・ファイル選択・grep・別プロセス転送が同時に来ても、
        // 先行する読み込みがタブへ反映されてから重複判定できるよう直列化する。
        await _openPathsGate.WaitAsync();
        try
        {
            await OpenPathsCoreAsync(paths);
        }
        finally
        {
            _openPathsGate.Release();
        }
    }

    /// <param name="recordRecent">開いたファイルの履歴へ記録するか。利用者が開いた経路だけ true にする
    /// （ファイル操作後の開き直し・一時タブは記録しない）。</param>
    private async Task OpenPathsCoreAsync(IEnumerable<string> paths, bool skipLargeFileConfirm = false, bool recordRecent = true)
    {
        BeginDeferMonitoredFilesRefresh();
        try
        {
            await OpenEachPathAsync(paths, skipLargeFileConfirm, recordRecent);
        }
        finally
        {
            EndDeferMonitoredFilesRefresh();
        }
    }

    private async Task OpenEachPathAsync(IEnumerable<string> paths, bool skipLargeFileConfirm, bool recordRecent)
    {
        // 実際にタブを開いた・既存タブを選んだときだけ、空の初期文書を押し出す（取り消し・失敗では利用者の空タブを残す）。
        var selectedOpenedTab = false;
        var recorded = false;
        foreach (var path in paths.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var fullPath = Path.GetFullPath(path);
            var existing = FindOpenFileTab(fullPath);
            if (existing is not null)
            {
                existing.IsPreview = false;
                SelectedTab = existing;
                selectedOpenedTab = true;
                RecordRecentFile(fullPath, recordRecent);
                recorded = true;
                StatusMessage = $"{Path.GetFileName(fullPath)} は既に開かれています";
                continue;
            }

            var isPdf = string.Equals(Path.GetExtension(fullPath), ".pdf", StringComparison.OrdinalIgnoreCase);
            if (!skipLargeFileConfirm && !await ConfirmLargeFileAsync(fullPath, requireTextReader: !isPdf))
            {
                continue;
            }

            try
            {
                if (isPdf)
                {
                    var pdf = await PdfDocumentViewModel.OpenAsync(fullPath, CloseTabCoreAsync);
                    InsertContentTab(pdf);
                    SelectedTab = pdf;
                    selectedOpenedTab = true;
                    RecordRecentFile(fullPath, recordRecent);
                    recorded = true;
                    StatusMessage = $"{Path.GetFileName(fullPath)} を開きました（{pdf.PageCount:N0} ページ）";
                    continue;
                }

                var content = await _files.ReadAsync(fullPath);
                var document = new DocumentViewModel(Path.GetFileName(fullPath), CloseTabCoreAsync);
                document.Load(fullPath, content);
                RestoreCaretPosition(document, fullPath);
                document.PropertyChanged += OnDocumentPropertyChanged;
                InsertContentTab(document);
                SelectedTab = document;
                selectedOpenedTab = true;
                RecordRecentFile(fullPath, recordRecent);
                recorded = true;
                StatusMessage = $"{Path.GetFileName(fullPath)} を開きました";
            }
            catch (Exception ex)
            {
                AppLogger.For<MainWindowViewModel>().Error($"ファイルを開けませんでした: {fullPath}", ex);
                await _dialogs.ShowErrorAsync(
                    "ファイルを開けません",
                    $"{fullPath}\n\n{ex.Message}");
            }
        }

        if (selectedOpenedTab)
        {
            RemovePristineInitialDocument();
        }

        // 複数ファイルをまとめて開いても、履歴の保存は最後に 1 回だけ。
        if (recorded && recordRecent)
        {
            Options.Persist();
        }
    }

    [RelayCommand(CanExecute = nameof(IsDocumentSelected))]
    private Task SaveAsync()
        => SelectedDocument is null ? Task.CompletedTask : SaveDocumentAsync(SelectedDocument, saveAs: false);

    [RelayCommand(CanExecute = nameof(IsDocumentSelected))]
    private Task SaveAsAsync()
        => SelectedDocument is null ? Task.CompletedTask : SaveDocumentAsync(SelectedDocument, saveAs: true);

    private bool CanSaveAll() => Documents.Any(document => document.IsModified);

    /// <summary>sakura の F_FILESAVEALL 相当。未保存文書の保存先選択を含めて順番に保存する。</summary>
    [RelayCommand(CanExecute = nameof(CanSaveAll))]
    private async Task SaveAllAsync()
    {
        var targets = Documents.Where(document => document.IsModified).ToArray();
        var saved = 0;
        foreach (var document in targets)
        {
            if (!Tabs.Contains(document))
            {
                continue;
            }
            if (!await SaveDocumentAsync(document, saveAs: false))
            {
                StatusMessage = $"{saved:N0} 件を保存し、残りを中止しました";
                return;
            }

            saved++;
        }

        StatusMessage = $"{saved:N0} 件の文書を保存しました";
    }

    private bool CanReload() => SelectedDocument?.FilePath is not null;

    /// <summary>sakura の F_FILE_REOPEN 相当。現在と同じ文字コード判定でディスクから読み直す。</summary>
    [RelayCommand(CanExecute = nameof(CanReload))]
    private async Task ReloadAsync()
    {
        if (SelectedDocument is { } document)
        {
            await ReloadDocumentAsync(document);
        }
    }

    /// <summary>
    /// 指定文書をディスクから読み直す。未保存の変更は確認してから破棄する。
    /// 利用者が確認で「いいえ」を選んだときだけ false（読み込みの失敗やタブが無い場合は true）。
    /// </summary>
    private async Task<bool> ReloadDocumentAsync(DocumentViewModel document)
    {
        await _openPathsGate.WaitAsync();
        try
        {
            if (!Tabs.Contains(document) || document.FilePath is not { } path)
            {
                return true;
            }

            var reloadState = DocumentEditState.Capture(document);
            if (document.IsModified && !await _dialogs.ConfirmAsync(
                    "ファイルを開き直す",
                    $"{document.DisplayName} の未保存の変更を破棄して、ディスクから開き直しますか？"))
            {
                return false;
            }

            var caret = document.CaretIndex;
            try
            {
                var content = await _files.ReadAsync(path);
                if (!Tabs.Contains(document) || document.FilePath != path
                    || !reloadState.Matches(document))
                {
                    StatusMessage = $"{document.DisplayName} の開き直しを中止しました（処理中の編集を保持しています）";
                    return true;
                }
                document.Load(path, content);
                document.CaretIndex = Math.Clamp(caret, 0, document.EditorDocument.TextLength);
                StatusMessage = $"{document.DisplayName} を開き直しました";
            }
            catch (Exception ex)
            {
                // 開き直しでは、消えていたときもダイアログで伝える（外部変更の経路は状態の表示だけ）。
                if (ex is FileNotFoundException or DirectoryNotFoundException)
                {
                    MarkDocumentMissing(document);
                }

                AppLogger.For<MainWindowViewModel>().Error($"ファイルを開き直せませんでした: {path}", ex);
                await _dialogs.ShowErrorAsync("ファイルを開き直せません", $"{path}\n\n{ex.Message}");
            }

            return true;
        }
        finally
        {
            _openPathsGate.Release();
        }
    }

    /// <summary>ディスクから消えた文書を「ディスク上から削除」の状態にし、編集中の内容は保持することを伝える。</summary>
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

    [RelayCommand]
    private Task CloseTabAsync(WorkspaceTabViewModel? tab)
        => tab is null ? Task.CompletedTask : CloseTabCoreAsync(tab);

    [RelayCommand]
    private Task CheckForUpdatesAsync()
        => _dialogs.CheckForUpdatesAsync(manually: true);

    [RelayCommand(CanExecute = nameof(CanUndo))]
    private void Undo()
        => SelectedDocument?.EditorDocument.UndoStack.Undo();

    [RelayCommand(CanExecute = nameof(CanRedo))]
    private void Redo()
        => SelectedDocument?.EditorDocument.UndoStack.Redo();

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
        StatusMessage = $"行 {line.Value:N0} へ移動しました";
    }

    /// <summary>ピン留めを先頭、通常タブをその後、設定タブを末尾に置く。</summary>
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

    /// <summary>監視で検出した外部変更を反映する。編集中の本文は確認なしに破棄しない。</summary>
    internal async Task<bool> ProcessExternalFileChangeAsync(string changedPath)
    {
        var fullPath = Path.GetFullPath(changedPath);
        await _openPathsGate.WaitAsync();
        try
        {
            if (FindOpenFileTab(fullPath) is not DocumentViewModel document)
            {
                return CompleteExternalFileChange(fullPath);
            }

            TextDocumentContent content;
            try
            {
                content = await _files.ReadAsync(fullPath);
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                MarkDocumentMissing(document);
                return CompleteExternalFileChange(fullPath);
            }

            // 未保存バッファを復元した文書の初回通知。控えた時点のディスク状態と食い違うときだけ、
            // 閉じている間の外部更新として通常の確認へ進める（基準を黙って置き換えない）。
            var closedWhileChanged = false;
            if (!document.HasSavedContentBaseline)
            {
                if (document.RestoredDiskStamp is not { } recorded
                    || DiskStamp.TryRead(fullPath) is not { } current
                    || recorded == current)
                {
                    document.RememberSavedContentBaseline(content);
                    return CompleteExternalFileChange(fullPath);
                }

                closedWhileChanged = true;
            }

            // FileSystemWatcher はアプリ自身の原子的な保存にも反応する。保存時の基準値と同じなら何もしない。
            if (document.MatchesSavedContent(content))
            {
                document.MarkSavedContentPresent();
                return CompleteExternalFileChange(fullPath);
            }

            var reloadState = DocumentEditState.Capture(document);
            if (document.IsModified && !await _dialogs.ConfirmAsync(
                    "ファイルが外部で変更されました",
                    closedWhileChanged
                        ? $"{document.DisplayName} は前回の終了後に別のプログラムで変更されました。\n\n"
                            + "復元した未保存の編集を破棄して、ディスクの内容を読み込みますか？\n"
                            + "「いいえ」を選ぶと復元した編集を維持し、保存するとディスクの内容を上書きします。"
                        : $"{document.DisplayName} は別のプログラムで変更されました。\n\n"
                            + "未保存の編集を破棄して、ディスクの内容を読み込みますか？"))
            {
                // 維持の選択は、保存でディスクの内容を上書きする明示の承認とする。以後の外部変更は通常どおり確認する。
                if (closedWhileChanged && !document.HasSavedContentBaseline
                    && Tabs.Contains(document) && document.FilePath == fullPath)
                {
                    document.RememberSavedContentBaseline(content);
                }

                StatusMessage = $"{document.DisplayName} の外部変更は保留しました（編集中の内容を保持しています）";
                return CompleteExternalFileChange(fullPath);
            }

            if (!Tabs.Contains(document) || document.FilePath != fullPath
                || !reloadState.Matches(document))
            {
                StatusMessage = $"{document.DisplayName} の外部変更は保留しました（確認中の編集を保持しています）";
                return CompleteExternalFileChange(fullPath);
            }

            var caret = document.CaretIndex;
            var selectionStart = document.SelectionStart;
            var selectionLength = document.SelectionLength;
            document.Load(fullPath, content);
            document.SelectionStart = Math.Clamp(selectionStart, 0, document.EditorDocument.TextLength);
            document.SelectionLength = Math.Clamp(
                selectionLength,
                0,
                document.EditorDocument.TextLength - document.SelectionStart);
            document.CaretIndex = Math.Clamp(caret, 0, document.EditorDocument.TextLength);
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
        finally
        {
            _openPathsGate.Release();
        }
    }

    private bool CompleteExternalFileChange(string fullPath)
    {
        _reportedExternalReloadErrors.Remove(fullPath);
        return true;
    }

    /// <summary>ピン操作後も各グループ内の順序を保ったまま、境界へタブを移す。</summary>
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
            Tabs.Move(oldIndex, targetIndex);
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

    /// <summary>
    /// 未保存の確認（必要なら保存）を経て閉じる。確認で取り消されたら何もしない。
    /// <paramref name="recordClosed"/> が true のとき、パス付きの文書・PDF を閉じた履歴へ残す。
    /// 確認を出すので、<c>_openPathsGate</c> を保持したまま呼んではならない（保存がゲートを取り直す）。
    /// </summary>
    private async Task CloseTabCoreAsync(WorkspaceTabViewModel tab, bool recordClosed)
    {
        if (tab is DocumentViewModel { IsModified: true } modified && !await ResolveUnsavedAsync(modified))
        {
            return;
        }

        if (recordClosed && Tabs.Contains(tab) && GetTabFilePath(tab) is { } closedPath)
        {
            RecordClosedTab(closedPath);
        }

        // 最後の 1 枚（文書・PDF・検索結果）を利用者が閉じ、設定タブも残っていないときは、アプリも閉じる。
        // 設定タブが残るなら閉じず、設定タブを選ぶ。空文書の補充は終了の確認（ConfirmOnExit）で
        // 取り消されたときと設定タブだけが残るときの受け皿として残す。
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

    /// <summary>利用者が最後のタブを閉じたとき。ウィンドウが受けてアプリを閉じる。</summary>
    internal event Action? LastTabClosed;

    private static bool IsContentTab(WorkspaceTabViewModel tab)
        => tab is DocumentViewModel or PdfDocumentViewModel or GrepResultTabViewModel;

    /// <summary>
    /// 確認なしでタブを外す。カーソル位置の控え・購読解除・破棄・選択の移動（隣へ）・
    /// 表示できるタブが無くなったときの空文書の補充を行う。閉じた履歴には残さない。
    /// 確認を出さないので、<c>_openPathsGate</c> を保持したまま呼んでよい。
    /// </summary>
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
            // 検索中に閉じられたら、走っている検索も止める。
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

        // 表示できるタブが 1 つも無い状態は作らない（設定タブだけになったら空文書を用意する）。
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

    private async Task<bool> ResolveUnsavedAsync(DocumentViewModel document)
    {
        var confirmedState = DocumentEditState.Capture(document);
        var decision = await _dialogs.ConfirmUnsavedAsync(document.DisplayName);
        return decision switch
        {
            UnsavedDocumentDecision.Save => await SaveDocumentAsync(document, saveAs: false) && !document.IsModified,
            UnsavedDocumentDecision.Discard => confirmedState.Matches(document),
            _ => false,
        };
    }

    private async Task<bool> SaveDocumentAsync(DocumentViewModel document, bool saveAs)
    {
        if (!Tabs.Contains(document))
        {
            return false;
        }
        // 保存開始時に確定し、別ファイルの読込待ちでプレビューが置換されるのを防ぐ。
        document.IsPreview = false;
        var path = saveAs ? null : document.FilePath;
        if (path is null)
        {
            path = await _dialogs.PickSavePathAsync(document.DisplayName);
            if (path is null)
            {
                StatusMessage = "保存をキャンセルしました";
                return false;
            }
        }

        await _openPathsGate.WaitAsync();
        try
        {
            // 保存先の選択・先行保存の待機中に閉じられた文書は書き戻さない。
            if (!Tabs.Contains(document))
            {
                return false;
            }
            // ゲート待ちの間にシェル操作で改名・移動されたかもしれないので、上書き保存は今のパスへ書く。
            if (!saveAs && document.FilePath is { } currentPath)
            {
                path = currentPath;
            }
            path = Path.GetFullPath(path);
            if (FindOpenFileTab(path, document) is { } existing)
            {
                SelectedTab = existing;
                StatusMessage = $"{Path.GetFileName(path)} は別のタブで開かれているため保存できません";
                await _dialogs.ShowErrorAsync("保存先は既に開かれています",
                    "別の保存先を選ぶか、保存先のタブを閉じてからもう一度保存してください。編集内容は保持しています。");
                return false;
            }

            var savedContent = document.CreateSaveContent();
            var savedVersion = document.EditorDocument.Version;
            await _files.WriteAsync(path, savedContent, Options.CreateBackupOnSave);
            document.MarkSaved(path, savedContent, savedVersion);
            RememberCaretPosition(document);
            if (Tabs.Contains(document))
            {
                SelectedTab = document;
            }
            StatusMessage = document.IsModified
                ? $"{document.DisplayName} を保存しました（保存中の変更は未保存です）"
                : $"{document.DisplayName} を保存しました";
            return true;
        }
        catch (Exception ex)
        {
            AppLogger.For<MainWindowViewModel>().Error($"ファイルを保存できませんでした: {path}", ex);
            await _dialogs.ShowErrorAsync(
                "ファイルを保存できません",
                $"{path}\n\n{ex.Message}");
            return false;
        }
        finally
        {
            _openPathsGate.Release();
        }
    }

    private WorkspaceTabViewModel? FindOpenFileTab(string fullPath, WorkspaceTabViewModel? except = null)
        => Tabs.FirstOrDefault(tab => !ReferenceEquals(tab, except)
            && string.Equals(GetTabFilePath(tab), fullPath, StringComparison.OrdinalIgnoreCase));

    /// <summary>終了時の確認（sakura の m_bExitConfirm）。設定が OFF ならビュー側から呼ばれない。</summary>
    public Task<bool> ConfirmExitAsync()
        => _dialogs.ConfirmAsync("Fumilume の終了", "Fumilume を終了しますか？");

    // ===== ファイル設定（sakura の共通設定『ファイル』相当） =====

    /// <summary>
    /// 大きなファイルを開く前に尋ね、テキスト読込能力を超える場合は確認せず拒否する
    /// （sakura の m_bAlertIfLargeFile / m_nAlertFileSize）。
    /// サイズが読めないときは黙って開く（存在しないファイルは後段のエラーで扱う）。
    /// </summary>
    private async Task<bool> ConfirmLargeFileAsync(string fullPath, bool requireTextReader = false)
    {
        long length;
        try
        {
            var info = new FileInfo(fullPath);
            if (!info.Exists)
            {
                return true;
            }

            length = info.Length;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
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

    /// <summary>前回のカーソル位置へ戻す（sakura の m_bRestoreCurPosition）。</summary>
    private void RestoreCaretPosition(DocumentViewModel document, string fullPath)
    {
        if (!Options.RestoreCaretPosition ||
            !Options.Settings.CaretPositions.TryGetValue(fullPath, out var offset))
        {
            return;
        }

        document.CaretIndex = Math.Clamp(offset, 0, document.EditorDocument.TextLength);
    }

    /// <summary>閉じる・保存のたびにカーソル位置を控え、settings.json へ書き出す。</summary>
    private void RememberCaretPosition(DocumentViewModel document)
    {
        if (RecordCaretPosition(document))
        {
            Options.Persist();
        }
    }

    /// <summary>
    /// カーソル位置を設定（メモリ上）へ控えるだけで、保存はしない。控えたら <see langword="true"/>。
    /// 終了時のように複数文書をまとめて控える経路は、最後に 1 回だけ保存する。
    /// 1 回の保存は JSON 生成・fsync・置換を伴うため、文書ごとに書き直さない。
    /// </summary>
    private bool RecordCaretPosition(DocumentViewModel document)
    {
        if (!Options.RestoreCaretPosition || document.FilePath is not { } path)
        {
            return false;
        }

        Options.Settings.CaretPositions[path] = document.CaretIndex;
        return true;
    }

    partial void OnSelectedTabChanged(WorkspaceTabViewModel? oldValue, WorkspaceTabViewModel? newValue)
    {
        if (oldValue is PdfDocumentViewModel oldPdf) oldPdf.PropertyChanged -= OnPdfSelectionPropertyChanged;
        if (newValue is PdfDocumentViewModel newPdf)
        {
            newPdf.PropertyChanged += OnPdfSelectionPropertyChanged;
            newPdf.CopyCommand = CopyPdfSelectionCommand;
            // 共有の ScrollViewer へ、この PDF の位置を当て直す要求を出す。
            newPdf.Activate();
        }
        CopyPdfSelectionCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanUndo));
        OnPropertyChanged(nameof(CanRedo));
        NotifyDocumentCommandsChanged();
        SidePanel.ConnectDocument(SelectedDocument);
        OnFolderSelectedTabChanged();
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

    /// <summary>
    /// 監視対象の更新を保留している深さ。複数のタブを続けて挿入する間（セッション復元・複数パスを開く）は、
    /// 1 枚ごとに全フォルダーの監視を張り直さず、最後に 1 回だけ反映する。
    /// </summary>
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
        _fileChangeMonitor?.SetPaths(paths);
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
        // 内容タブ（文書・PDF・検索結果）で数える。PDF だけを開いたときも空文書を押し出す。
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

    /// <summary>一度も触られていない空の新規文書か（開いた文書に押し出してよい相手）。</summary>
    private static bool IsPristine(DocumentViewModel document)
        => document.FilePath is null
            && !document.IsModified
            && !document.IsPinned
            && document.EditorDocument.TextLength == 0;

    /// <summary>一覧から外す文書の購読を解く。</summary>
    private void DetachDocument(DocumentViewModel document)
        => document.PropertyChanged -= OnDocumentPropertyChanged;

    private static string UntitledNameFor(int sequence)
        => sequence <= 1 ? "無題" : UntitledPrefix + sequence.ToString();
}
