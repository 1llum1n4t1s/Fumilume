using Fumilume.Models;
using Fumilume.Services;

namespace Fumilume.ViewModels;

/// <summary>
/// 前回終了時のワークスペースを控え、次回起動時に戻す面（メモ帳と同じ扱い）。
///
/// 「未保存でも確認せずに閉じられる」ことと「次に開いたとき同じ状態から続けられる」ことは同じ約束の
/// 表と裏なので、保存（<see cref="CaptureSession"/>）と復元（<see cref="RestoreSessionAsync"/>）を
/// ここへまとめてある。ディスクの読み書きそのものは <see cref="SessionStateService"/> の担当。
/// </summary>
public sealed partial class MainWindowViewModel
{
    /// <summary>控えを読めなかった未保存タブの数。復元のあいだだけ数え、終わったら利用者へ知らせる。</summary>
    private int _sessionBuffersLost;

    /// <summary>
    /// 初回復元でまだ処理していないタブ。復元途中の同期終了では現在のタブへ足し、前回の一覧を欠落させない。
    /// </summary>
    private readonly Queue<SessionTabState> _pendingSessionTabs = new();

    /// <summary>
    /// 復元を完了できなかった未保存タブ。終了時の再保存へ混ぜ、前回の控えを次回も参照できるようにする。
    /// </summary>
    private readonly List<SessionTabState> _unrestoredSessionTabs = [];

    /// <summary>前回終了時に選ばれていたタブ。復元途中の同期保存でも選択位置を保つ。</summary>
    private SessionTabState? _sessionSelectedTabState;

    /// <summary>前回選択タブを復元済みだが、復元処理全体はまだ終わっていない場合の選択候補。</summary>
    private WorkspaceTabViewModel? _restoredSessionSelectedTab;

    /// <summary>復元内容が揃うまでだけ残す、起動直後の空文書。</summary>
    private DocumentViewModel? _sessionRestorePlaceholder;

    /// <summary>文書の初回復元が終わるまで保持する、前回の設定タブの開閉状態。</summary>
    private bool _pendingSettingsTabOpen;

    /// <summary>存在するセッション一覧を読めなかったため、既存の一覧と控えを上書きしてはいけない状態。</summary>
    private bool _sessionLoadFailed;

    /// <summary>回復用スナップショットを全件回収できず、合流・清掃を延期している状態。</summary>
    private bool _sessionRecoveryDeferred;

    /// <summary>前回終了時のタブを戻す。1 枚も戻せなければ何もしない（起動直後の空文書が残る）。</summary>
    private async Task RestoreSessionAsync(SessionState session)
    {
        await _openPathsGate.WaitAsync();
        try
        {
            await RestoreSessionCoreAsync(session);
        }
        finally
        {
            _openPathsGate.Release();
        }
    }

    private async Task RestoreSessionCoreAsync(SessionState session)
    {
        if (session.Tabs.Count == 0)
        {
            return;
        }

        _sessionBuffersLost = 0;
        _pendingSessionTabs.Clear();
        foreach (var tab in session.Tabs)
            _pendingSessionTabs.Enqueue(tab);
        _unrestoredSessionTabs.Clear();
        _sessionSelectedTabState = session.SelectedTabIndex >= 0 && session.SelectedTabIndex < session.Tabs.Count
            ? session.Tabs[session.SelectedTabIndex]
            : null;
        _restoredSessionSelectedTab = null;

        // コンストラクタが用意した空文書。復元できたぶんがあれば要らなくなる。
        var initial = Tabs.OfType<DocumentViewModel>().FirstOrDefault();
        _sessionRestorePlaceholder = initial;

        WorkspaceTabViewModel? selected = null;
        for (var index = 0; index < session.Tabs.Count; index++)
        {
            var state = session.Tabs[index];
            var restored = await RestoreTabAsync(state);
            _pendingSessionTabs.Dequeue();
            if (restored is null)
            {
                if (state.IsModified)
                {
                    _sessionBuffersLost++;
                    _unrestoredSessionTabs.Add(state);
                }

                continue;
            }

            restored.IsPinned = state.IsPinned;

            if (!Tabs.Contains(restored))
            {
                InsertContentTab(restored);
            }
            if (index == session.SelectedTabIndex)
            {
                selected = restored;
                _restoredSessionSelectedTab = restored;
            }
        }

        var restoredTabs = Tabs.Where(tab => !ReferenceEquals(tab, initial)).ToArray();
        if (restoredTabs.Length > 0)
        {
            if (initial is not null && IsPristine(initial))
            {
                DetachDocument(initial);
                initial.PinStateChanged -= OnTabPinStateChanged;
                Tabs.Remove(initial);
            }

            SelectedTab = selected ?? restoredTabs[0];

            // 復元した「無題 N」と同じ名前を次の新規文書へ振らないよう、採番を追い越させる。
            _untitledSequence = Tabs.OfType<DocumentViewModel>()
                .Select(document => ParseUntitledNumber(document.UntitledName))
                .DefaultIfEmpty(_untitledSequence)
                .Max();
        }

        // 控えを失ったときは、1 枚も戻せなかった場合でも黙って空の画面を出さない。
        if (_sessionBuffersLost > 0)
        {
            StatusMessage = $"未保存の内容を {_sessionBuffersLost:N0} 件復元できませんでした";
        }
        else if (restoredTabs.Length > 0)
        {
            StatusMessage = $"前回のタブを {restoredTabs.Length:N0} 件復元しました";
        }

    }

    private async Task<WorkspaceTabViewModel?> RestoreTabAsync(SessionTabState state)
    {
        try
        {
            if (state.FilePath is { } path && FindOpenFileTab(Path.GetFullPath(path)) is { } existing)
            {
                if (!state.IsModified)
                {
                    return existing;
                }

                // 旧セッションの重複した未保存本文を捨てず、保存先の無い文書として救出する。
                if (state.Text is null)
                {
                    return null;
                }

                var recovered = CloneSessionTab(state);
                recovered.FilePath = null;
                recovered.UntitledName = $"{Path.GetFileName(path)}（復元した未保存内容）";
                return await RestoreDocumentTabAsync(recovered);
            }

            return string.Equals(state.Kind, SessionTabKinds.Pdf, StringComparison.Ordinal)
                ? await RestorePdfTabAsync(state)
                : await RestoreDocumentTabAsync(state);
        }
        catch (Exception ex)
        {
            // 1 枚の失敗で残りの復元を止めない。
            AppLogger.For<MainWindowViewModel>().Warn(
                $"タブを復元できませんでした: {state.FilePath ?? state.UntitledName}",
                ex);
            return null;
        }
    }

    private async Task<DocumentViewModel?> RestoreDocumentTabAsync(SessionTabState state)
    {
        var document = new DocumentViewModel(state.UntitledName ?? UntitledNameFor(1), CloseTabCoreAsync);

        if (state.IsModified && state.Text is { } unsaved)
        {
            // 未保存の内容が正本。ディスクは読まない（読むと復元した内容を上書きしてしまう）。
            document.RestoreUnsaved(
                state.FilePath,
                new TextDocumentContent(unsaved, ParseEncoding(state.Encoding), state.NewLine));
            // 控えた時点のディスク状態。初回の監視通知で現在と比べ、閉じている間の外部更新を見分ける。
            if (state.FilePath is not null)
            {
                document.SetRestoredDiskStamp(
                    DiskStamp.FromSession(state.DiskLastWriteUtcTicks, state.DiskLength));
            }
        }
        else if (state.IsModified)
        {
            // 未保存だったのに控えが読めない（外部から消された・読み取りに失敗した）。
            // 一時的な読込失敗なら参照を残して次回再試行し、実在しない場合だけディスクへ戻す。
            AppLogger.For<MainWindowViewModel>().Warn(
                $"未保存の内容を復元できませんでした: {state.FilePath ?? state.UntitledName}");
            if (state.BufferReadStatus == SessionBufferReadStatus.Unavailable ||
                state.FilePath is not { } lostPath ||
                !File.Exists(lostPath) ||
                !await ConfirmLargeFileAsync(lostPath, requireTextReader: true))
            {
                return null;
            }

            document.Load(lostPath, await _files.ReadAsync(lostPath));
            _sessionBuffersLost++;
        }
        else if (state.FilePath is { } path)
        {
            // 未保存の変更が無いタブはディスクが正本。消えていればタブごと諦める。
            if (!File.Exists(path) || !await ConfirmLargeFileAsync(path, requireTextReader: true))
            {
                return null;
            }

            document.Load(path, await _files.ReadAsync(path));
        }

        ApplyDocumentViewState(document, state);
        document.PropertyChanged += OnDocumentPropertyChanged;
        return document;
    }

    private async Task<PdfDocumentViewModel?> RestorePdfTabAsync(SessionTabState state)
    {
        if (state.FilePath is not { } path ||
            !File.Exists(path) ||
            !await ConfirmLargeFileAsync(path))
        {
            return null;
        }

        var pdf = await PdfDocumentViewModel.OpenAsync(path, CloseTabCoreAsync);
        await ApplyPdfViewStateAsync(pdf, state);
        return pdf;
    }

    /// <summary>
    /// 開いた PDF を控えの見え方（表示上端のページと位置・拡大率）へ合わせる。
    ///
    /// <see cref="PdfDocumentViewModel.OpenAsync"/> が描いたのは 1 ページ目・等倍なので、
    /// 倍率と位置を戻して、その位置のページを描き直す。範囲外のページは 1 ページ目のままにする。
    /// </summary>
    internal static async Task ApplyPdfViewStateAsync(PdfDocumentViewModel pdf, SessionTabState state)
    {
        var mode = Enum.TryParse<PdfZoomMode>(state.PdfZoomMode, out var parsed) && Enum.IsDefined(parsed)
            ? parsed
            : state.PdfZoomMode is null && state.PdfZoom > 0
                ? PdfZoomMode.Manual
                : PdfZoomMode.FitWidth;
        var pageIndex = state.PdfPage >= 1 && state.PdfPage <= pdf.PageCount ? state.PdfPage - 1 : 0;
        var offset = double.IsFinite(state.PdfPageOffset) && state.PdfPageOffset is >= 0 and <= 1
            ? state.PdfPageOffset
            : 0;
        await pdf.RestoreViewAsync(mode, state.PdfZoom > 0 ? state.PdfZoom : null, pageIndex, offset);
    }

    /// <summary>カーソル・選択・印・プレビュー状態を戻す。控えた位置は本文より長いことがあるので必ず丸める。</summary>
    private static void ApplyDocumentViewState(DocumentViewModel document, SessionTabState state)
    {
        var length = document.EditorDocument.TextLength;
        document.CaretIndex = Math.Clamp(state.CaretIndex, 0, length);

        var selectionStart = Math.Clamp(state.SelectionStart, 0, length);
        document.SelectionStart = selectionStart;
        document.SelectionLength = Math.Clamp(state.SelectionLength, 0, length - selectionStart);

        document.IsMarkdownPreview = state.IsMarkdownPreview && document.IsMarkdown;
        document.IsCsvPreview = state.IsCsvPreview && document.IsCsv;

        var lineCount = document.EditorDocument.LineCount;
        foreach (var line in state.Bookmarks.Distinct().Where(line => line >= 1 && line <= lineCount))
        {
            document.Bookmarks.Toggle(line);
        }
    }

    /// <summary>今のワークスペースを控えの形にする。未保存の本文はここでだけ持ち出す。</summary>
    internal SessionState CaptureSession()
    {
        var session = new SessionState
        {
            SettingsTabOpen = SettingsTab is not null || _pendingSettingsTabOpen,
            FolderPath = FolderPath,
            FolderTreeVisible = IsFolderTreeVisible,
            FolderTreeWidth = _folderTreeWidth,
            SidebarSplitRatio = SidebarSplitRatio,
        };
        var selectedTabCaptured = false;
        var restoredSelectionIndex = -1;

        // 触られていない空文書しか無い状態（最後のタブを閉じて補充された空文書を含む）は、控えない。
        // 控えると次回起動で空の「無題」が復元され、ダブルクリックで開いたファイルの隣に必ず出てしまう。
        // 控えが空でも、起動時の空文書は開いたファイルに押し出されるので、何も開かなければ空文書が 1 枚出る。
        var loneBlankDocument = Tabs.Count(IsContentTab) == 1
            ? Tabs.OfType<DocumentViewModel>().FirstOrDefault(IsPristine)
            : null;

        foreach (var tab in Tabs)
        {
            if (loneBlankDocument is not null && ReferenceEquals(tab, loneBlankDocument))
            {
                continue;
            }

            // 復元が全部失敗したときにコンストラクタが残した空文書は、前回タブの代用品にすぎない。
            // 失敗したタブと一緒に保存すると次回起動で空タブが増えるため、控えからは外す。
            if ((_pendingSessionTabs.Count > 0 || _unrestoredSessionTabs.Count > 0) &&
                ReferenceEquals(tab, _sessionRestorePlaceholder) &&
                tab is DocumentViewModel placeholder &&
                IsPristine(placeholder))
            {
                continue;
            }

            var captured = tab switch
            {
                DocumentViewModel document => CaptureDocument(document),
                PdfDocumentViewModel pdf => CapturePdf(pdf),
                _ => null,
            };

            if (captured is null)
            {
                continue;
            }

            if (ReferenceEquals(tab, SelectedTab))
            {
                session.SelectedTabIndex = session.Tabs.Count;
                selectedTabCaptured = true;
            }
            else if (ReferenceEquals(tab, _restoredSessionSelectedTab))
            {
                restoredSelectionIndex = session.Tabs.Count;
            }

            session.Tabs.Add(captured);
        }

        // 復元途中で同期終了しても、まだ処理していない前回タブを一覧から落とさない。
        foreach (var tab in _pendingSessionTabs)
        {
            if (!selectedTabCaptured && ReferenceEquals(tab, _sessionSelectedTabState))
            {
                session.SelectedTabIndex = session.Tabs.Count;
                selectedTabCaptured = true;
            }

            session.Tabs.Add(CloneSessionTab(tab));
        }

        // 1 枚の復元失敗や、復元処理全体の例外が起きても、未保存の控えを一覧から落とさない。
        foreach (var tab in _unrestoredSessionTabs)
        {
            if (!selectedTabCaptured && ReferenceEquals(tab, _sessionSelectedTabState))
            {
                session.SelectedTabIndex = session.Tabs.Count;
                selectedTabCaptured = true;
            }

            session.Tabs.Add(CloneSessionTab(tab));
        }

        if (!selectedTabCaptured && restoredSelectionIndex >= 0)
        {
            session.SelectedTabIndex = restoredSelectionIndex;
        }

        return session;
    }

    private static SessionTabState CloneSessionTab(SessionTabState tab) => new()
    {
        Kind = tab.Kind,
        FilePath = tab.FilePath,
        UntitledName = tab.UntitledName,
        IsModified = tab.IsModified,
        BufferFile = tab.BufferFile,
        Encoding = tab.Encoding,
        NewLine = tab.NewLine,
        CaretIndex = tab.CaretIndex,
        SelectionStart = tab.SelectionStart,
        SelectionLength = tab.SelectionLength,
        IsMarkdownPreview = tab.IsMarkdownPreview,
        IsCsvPreview = tab.IsCsvPreview,
        Bookmarks = tab.Bookmarks is null ? [] : [.. tab.Bookmarks],
        PdfPage = tab.PdfPage,
        PdfPageOffset = tab.PdfPageOffset,
        PdfZoom = tab.PdfZoom,
        PdfZoomMode = tab.PdfZoomMode,
        IsPinned = tab.IsPinned,
        DiskLastWriteUtcTicks = tab.DiskLastWriteUtcTicks,
        DiskLength = tab.DiskLength,
        Text = tab.Text,
    };

    private static SessionTabState CaptureDocument(DocumentViewModel document)
    {
        var stamp = document.CaptureDiskStamp();
        var state = CaptureDocumentCore(document);
        state.DiskLastWriteUtcTicks = stamp?.LastWriteUtcTicks;
        state.DiskLength = stamp?.Length;
        return state;
    }

    private static SessionTabState CaptureDocumentCore(DocumentViewModel document) => new()
    {
        Kind = SessionTabKinds.Document,
        FilePath = document.FilePath,
        UntitledName = document.UntitledName,
        IsModified = document.IsModified,
        Encoding = document.Encoding.ToString(),
        NewLine = document.NewLine,
        CaretIndex = document.CaretIndex,
        SelectionStart = document.SelectionStart,
        SelectionLength = document.SelectionLength,
        IsMarkdownPreview = document.IsMarkdownPreview,
        IsCsvPreview = document.IsCsvPreview,
        IsPinned = document.IsPinned,
        Bookmarks = document.HasBookmarks ? [.. document.Bookmarks.Lines] : [],
        // 本文を控えるのは未保存のときだけ。保存済みで変更が無ければディスクが正本。
        Text = document.IsModified ? document.Text : null,
    };

    private static SessionTabState CapturePdf(PdfDocumentViewModel pdf) => new()
    {
        Kind = SessionTabKinds.Pdf,
        FilePath = pdf.FilePath,
        PdfPage = pdf.CaptureTopPosition().PageIndex + 1,
        PdfPageOffset = pdf.CaptureTopPosition().Fraction,
        PdfZoom = pdf.Zoom,
        PdfZoomMode = pdf.ZoomMode.ToString(),
        IsPinned = pdf.IsPinned,
    };

    private static DocumentEncoding ParseEncoding(string value)
        => Enum.TryParse<DocumentEncoding>(value, ignoreCase: true, out var parsed)
            ? parsed
            : DocumentEncoding.Utf8;

    /// <summary>「無題」なら 1、「無題 N」なら N。それ以外（保存済みファイル由来）は 0。</summary>
    private static int ParseUntitledNumber(string untitledName)
    {
        if (string.Equals(untitledName, UntitledNameFor(1), StringComparison.Ordinal))
        {
            return 1;
        }

        return untitledName.StartsWith(UntitledPrefix, StringComparison.Ordinal)
            && int.TryParse(untitledName.AsSpan(UntitledPrefix.Length), out var number)
                ? number
                : 0;
    }
}
