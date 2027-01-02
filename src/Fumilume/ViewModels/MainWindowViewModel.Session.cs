using Fumilume.Models;
using Fumilume.Services;

namespace Fumilume.ViewModels;

public sealed partial class MainWindowViewModel
{
    private int _sessionBuffersLost;

    private readonly List<string> _unrestoredTabNames = [];

    private bool _sessionTabDeclined;

    private readonly Queue<SessionTabState> _pendingSessionTabs = new();

    private readonly List<SessionTabState> _unrestoredSessionTabs = [];

    private bool _sessionHeld;

    private SessionTabState? _sessionSelectedTabState;

    private WorkspaceTabViewModel? _restoredSessionSelectedTab;

    private DocumentViewModel? _sessionRestorePlaceholder;

    private bool _pendingSettingsTabOpen;

    private bool _sessionLoadFailed;

    private bool _sessionRecoveryDeferred;

    internal readonly record struct UnseenSession(int Count, bool Unknown)
    {
        public bool Any => Count > 0 || Unknown;

        public bool IsWithin(UnseenSession accepted)
            => Count <= accepted.Count && (!Unknown || accepted.Unknown);
    }

    private static bool HoldsUnsavedText(SessionTabState tab)
        => tab.IsModified && (tab.Text is not null || tab.BufferReadStatus == SessionBufferReadStatus.Unavailable);

    private UnseenSession FindUnseenSession()
    {
        if (_initialization is null)
        {
            return default;
        }

        if (_sessionHeld)
        {
            return new UnseenSession(
                _pendingSessionTabs.Concat(_unrestoredSessionTabs).Count(HoldsUnsavedText),
                _sessionLoadFailed || _sessionRecoveryDeferred);
        }

        var stored = SessionStateService.LoadWithStatus();
        return new UnseenSession(
            stored.State.Tabs.Count(HoldsUnsavedText),
            stored.Failed || stored.RecoveryDeferred);
    }

    private void AdoptStoredSession()
    {
        if (_sessionHeld)
        {
            return;
        }

        var stored = SessionStateService.LoadWithStatus();
        _sessionLoadFailed = stored.Failed;
        _sessionRecoveryDeferred = stored.RecoveryDeferred;
        _unrestoredSessionTabs.AddRange(stored.State.Tabs.Where(HoldsUnsavedText));
        _sessionHeld = true;
    }

    private void DiscardStoredSession()
    {
        _sessionLoadFailed = false;
        _sessionRecoveryDeferred = false;
        _unrestoredSessionTabs.Clear();
        SessionStateService.Clear();
    }

    private async Task RestoreSessionAsync(SessionState session)
    {
        _unrestoredTabNames.Clear();
        using (var work = AcceptRead(() => null))
        {
            await work.StartAsync();
            BeginDeferMonitoredFilesRefresh();
            try
            {
                await RestoreSessionCoreAsync(session);
            }
            finally
            {
                EndDeferMonitoredFilesRefresh();
            }
        }

        if (_unrestoredTabNames.Count > 0)
        {
            await _dialogs.ShowErrorAsync(
                "復元できないタブがありました",
                $"{_unrestoredTabNames.Count:N0} 件のタブを復元できませんでした。\n\n{string.Join('\n', _unrestoredTabNames)}");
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

        var initial = Tabs.OfType<DocumentViewModel>().FirstOrDefault();
        _sessionRestorePlaceholder = initial;
        var selectedAtStart = SelectedTab;

        WorkspaceTabViewModel? selected = null;
        for (var index = 0; index < session.Tabs.Count; index++)
        {
            var state = session.Tabs[index];
            _sessionTabDeclined = false;
            var restored = await RestoreTabAsync(state);
            _pendingSessionTabs.Dequeue();
            if (restored is null)
            {
                if (!_sessionTabDeclined)
                {
                    _unrestoredTabNames.Add(state.FilePath ?? state.UntitledName ?? UntitledNameFor(1));
                }

                if (state.IsModified)
                {
                    _sessionBuffersLost++;
                    if (state.FilePath is not null || state.BufferReadStatus != SessionBufferReadStatus.Missing)
                    {
                        _unrestoredSessionTabs.Add(state);
                    }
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
        var keepSelection = SelectedTab is not null && !ReferenceEquals(SelectedTab, selectedAtStart);
        if (restoredTabs.Length > 0)
        {
            if (initial is not null && IsPristine(initial) && !(keepSelection && ReferenceEquals(SelectedTab, initial)))
            {
                RemovePristineDocument(initial);
            }

            if (!keepSelection || SelectedTab is null || !Tabs.Contains(SelectedTab))
            {
                SelectedTab = selected is not null && Tabs.Contains(selected) ? selected : restoredTabs[0];
            }

            _untitledSequence = Tabs.OfType<DocumentViewModel>()
                .Select(document => ParseUntitledNumber(document.UntitledName))
                .DefaultIfEmpty(_untitledSequence)
                .Max();
        }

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
            if (state.FilePath is { } known && (state.IsModified || state.DiskHash is not null))
            {
                if (await RefuseKnownPathAsync(known))
                {
                    return null;
                }
            }
            else if (state.FilePath is { } saved)
            {
                var resolved = await _files.ResolvePathAsync(saved);
                if (resolved.UnusableName is { } unusable)
                {
                    await _dialogs.ShowErrorAsync("この名前は扱えません", FileNameRules.UnusableNameMessage(unusable));
                    return null;
                }

                if (!string.Equals(resolved.FullPath, saved, StringComparison.Ordinal))
                {
                    state = state.Clone();
                    state.FilePath = resolved.FullPath;
                }
            }

            if (state.FilePath is { } path && FindOpenFileTab(path) is { } existing)
            {
                if (!state.IsModified)
                {
                    return await IsOtherItemAsync(existing, path) ? null : existing;
                }

                if (state.Text is null)
                {
                    return null;
                }

                var recovered = state.Clone();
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
            document.RestoreUnsaved(
                state.FilePath,
                new TextDocumentContent(unsaved, ParseEncoding(state.Encoding), ParseNewLine(state.NewLine)));
            if (state.FilePath is not null)
            {
                document.SetRestoredDiskStamp(
                    DiskStamp.FromSession(state.DiskLastWriteUtcTicks, state.DiskLength),
                    state.DiskHash);
            }
        }
        else if (state.IsModified)
        {
            AppLogger.For<MainWindowViewModel>().Warn(
                $"未保存の内容を復元できませんでした: {state.FilePath ?? state.UntitledName}");
            if (state.BufferReadStatus == SessionBufferReadStatus.Unavailable ||
                state.FilePath is not { } lostPath ||
                !await _files.FileExistsAsync(lostPath) ||
                !await ConfirmRestoredFileSizeAsync(lostPath))
            {
                return null;
            }

            document.Load(lostPath, await _files.ReadPreferringAsync(lostPath, ParseEncoding(state.Encoding)));
            _sessionBuffersLost++;
        }
        else if (state.FilePath is { } path)
        {
            if (!await _files.FileExistsAsync(path) || !await ConfirmRestoredFileSizeAsync(path))
            {
                return null;
            }

            document.Load(path, await _files.ReadPreferringAsync(path, ParseEncoding(state.Encoding)));
        }

        ApplyDocumentViewState(document, state);
        document.PropertyChanged += OnDocumentPropertyChanged;
        return document;
    }

    private async Task<bool> ConfirmRestoredFileSizeAsync(string path)
    {
        var accepted = await ConfirmLargeFileAsync(path, requireTextReader: true);
        _sessionTabDeclined = !accepted;
        return accepted;
    }

    private async Task<PdfDocumentViewModel?> RestorePdfTabAsync(SessionTabState state)
    {
        if (state.FilePath is not { } path ||
            !await _files.FileExistsAsync(path) ||
            !await ConfirmLargeFileAsync(path))
        {
            return null;
        }

        var pdf = await PdfDocumentViewModel.OpenAsync(path, CloseTabCoreAsync);
        await ApplyPdfViewStateAsync(pdf, state);
        return pdf;
    }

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

    private static void ApplyDocumentViewState(DocumentViewModel document, SessionTabState state)
    {
        var length = document.EditorDocument.TextLength;
        document.CaretIndex = Math.Clamp(state.CaretIndex, 0, length);

        var selectionStart = Math.Clamp(state.SelectionStart, 0, length);
        document.SelectionStart = selectionStart;
        document.SelectionLength = Math.Clamp(state.SelectionLength, 0, length - selectionStart);
        document.RequestReveal();

        document.IsMarkdownPreview = state.IsMarkdownPreview && document.IsMarkdown;
        document.IsCsvPreview = state.IsCsvPreview && document.IsCsv;

        var lineCount = document.EditorDocument.LineCount;
        foreach (var line in state.Bookmarks.Distinct().Where(line => line >= 1 && line <= lineCount))
        {
            document.Bookmarks.Toggle(line);
        }
    }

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

        var loneBlankDocument = Tabs.Count(IsContentTab) == 1
            ? Tabs.OfType<DocumentViewModel>().FirstOrDefault(IsBlankUntitled)
            : null;

        var closed = _closedForShell;
        var selected = SelectedTab;
        var entries = Tabs.Cast<object>().ToList();
        object? selectedEntry = selected;
        if (closed is not null)
        {
            if (closed.Filler is { } filler && closed.States.Count > 0 && IsPristine(filler))
            {
                entries.Remove(filler);
            }

            foreach (var state in closed.States.OrderBy(item => item.Index))
            {
                var open = Tabs.OfType<PdfDocumentViewModel>()
                    .FirstOrDefault(pdf => FileNameRules.ArePathsEqual(pdf.FilePath, state.Target));
                if (open is not null && !state.Reopening)
                {
                    continue;
                }

                if (open is not null)
                {
                    entries.Remove(open);
                }

                entries.Insert(Math.Clamp(state.Index, 0, entries.Count), state);
                if (ReferenceEquals(selected, closed.StandIn)
                    && closed.SelectedBefore is PdfDocumentViewModel before
                    && FileNameRules.ArePathsEqual(before.FilePath, state.Path))
                {
                    selectedEntry = state;
                }
            }
        }

        foreach (var tab in entries)
        {
            if (loneBlankDocument is not null && ReferenceEquals(tab, loneBlankDocument))
            {
                continue;
            }

            if ((_pendingSessionTabs.Count > 0 || _unrestoredSessionTabs.Count > 0) &&
                ReferenceEquals(tab, _sessionRestorePlaceholder) &&
                tab is DocumentViewModel placeholder &&
                IsBlankUntitled(placeholder))
            {
                continue;
            }

            var captured = tab switch
            {
                DocumentViewModel document => CaptureDocument(document),
                PdfDocumentViewModel pdf => CapturePdf(pdf),
                ClosedPdfState state => CaptureClosedPdf(state),
                _ => null,
            };

            if (captured is null)
            {
                continue;
            }

            if (ReferenceEquals(tab, selectedEntry))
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

        foreach (var tab in _pendingSessionTabs.Concat(_unrestoredSessionTabs))
        {
            if (!selectedTabCaptured && ReferenceEquals(tab, _sessionSelectedTabState))
            {
                session.SelectedTabIndex = session.Tabs.Count;
                selectedTabCaptured = true;
            }

            session.Tabs.Add(tab.Clone());
        }

        if (!selectedTabCaptured && restoredSelectionIndex >= 0)
        {
            session.SelectedTabIndex = restoredSelectionIndex;
        }

        AppendUnopenedPaths(session);
        return session;
    }

    private IReadOnlyList<string> _unopenedPaths = [];

    private void AppendUnopenedPaths(SessionState session)
    {
        foreach (var fullPath in _unopenedPaths.Where(path => Path.IsPathFullyQualified(path)
                     && FileNameRules.FindUnusableNameInChain(path) is null))
        {
            if (session.Tabs.Any(tab => string.Equals(tab.FilePath, fullPath, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            var isPdf = string.Equals(Path.GetExtension(fullPath), ".pdf", StringComparison.OrdinalIgnoreCase);
            session.Tabs.Add(new SessionTabState
            {
                Kind = isPdf ? SessionTabKinds.Pdf : SessionTabKinds.Document,
                FilePath = fullPath,
            });
        }
    }

    private SessionTabState CaptureDocument(DocumentViewModel document)
    {
        var state = CaptureDocumentCore(document);
        if (state.IsModified)
        {
            var stamp = document.CaptureDiskStamp();
            state.DiskLastWriteUtcTicks = stamp?.LastWriteUtcTicks;
            state.DiskLength = stamp?.Length;
            state.DiskHash = document.CaptureDiskHash();
        }

        return state;
    }

    private SessionTabState CaptureDocumentCore(DocumentViewModel document)
    {
        var keepsText = document.IsModified || document.FilePath is not null && Order.IsWritingOlderText(document);
        return new()
        {
            Kind = SessionTabKinds.Document,
            FilePath = document.FilePath,
            UntitledName = document.UntitledName,
            IsModified = keepsText,
            Encoding = document.Encoding.ToString(),
            NewLine = document.NewLine,
            CaretIndex = document.CaretIndex,
            SelectionStart = document.SelectionStart,
            SelectionLength = document.SelectionLength,
            IsMarkdownPreview = document.IsMarkdownPreview,
            IsCsvPreview = document.IsCsvPreview,
            IsPinned = document.IsPinned,
            Bookmarks = document.HasBookmarks ? [.. document.Bookmarks.Lines] : [],
            Text = keepsText ? document.Text : null,
        };
    }

    private static SessionTabState CaptureClosedPdf(ClosedPdfState state) => new()
    {
        Kind = SessionTabKinds.Pdf,
        FilePath = state.Target,
        PdfPage = state.PageIndex + 1,
        PdfPageOffset = state.Fraction,
        PdfZoom = state.Zoom,
        PdfZoomMode = state.ZoomMode.ToString(),
        IsPinned = state.IsPinned,
    };

    private static SessionTabState CapturePdf(PdfDocumentViewModel pdf)
    {
        var top = pdf.CaptureTopPosition();
        return new()
        {
            Kind = SessionTabKinds.Pdf,
            FilePath = pdf.FilePath,
            PdfPage = top.PageIndex + 1,
            PdfPageOffset = top.Fraction,
            PdfZoom = pdf.Zoom,
            PdfZoomMode = pdf.ZoomMode.ToString(),
            IsPinned = pdf.IsPinned,
        };
    }

    private static DocumentEncoding ParseEncoding(string value)
        => Enum.TryParse<DocumentEncoding>(value, ignoreCase: true, out var parsed) && Enum.IsDefined(parsed)
            ? parsed
            : DocumentEncoding.Utf8;

    private static string ParseNewLine(string value)
        => DocumentNewLines.IsSupported(value) ? value : Environment.NewLine;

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
