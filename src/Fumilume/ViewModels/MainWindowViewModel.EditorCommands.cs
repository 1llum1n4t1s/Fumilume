using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Fumilume.Services;

namespace Fumilume.ViewModels;

public sealed partial class MainWindowViewModel
{
    private IReadOnlyList<EditorMenuNode>? _editorMenu;

    public IReadOnlyList<EditorMenuNode> EditorMenu
        => _editorMenu ??= EditorMenuNode.BuildMenu(RunEditorCommandCommand);

    [ObservableProperty]
    private bool _isCommandPaletteOpen;

    [ObservableProperty]
    private string _commandPaletteQuery = string.Empty;

    [ObservableProperty]
    private CommandPaletteEntry? _selectedPaletteCommand;

    public ObservableCollection<CommandPaletteEntry> CommandPaletteResults { get; } = [];

    private const string FileCategory = "ファイル";
    private const string ViewCategory = "表示";
    private const string SearchCategory = "検索";
    private const string MacroCategory = "マクロ";

    [RelayCommand]
    private void OpenCommandPalette()
    {
        CommandPaletteQuery = string.Empty;
        RefreshCommandPaletteResults();
        IsCommandPaletteOpen = true;
    }

    [RelayCommand]
    private void CloseCommandPalette() => IsCommandPaletteOpen = false;

    [RelayCommand]
    private Task RunSelectedPaletteCommandAsync()
    {
        if (SelectedPaletteCommand is not { } entry)
        {
            return Task.CompletedTask;
        }

        IsCommandPaletteOpen = false;
        return entry.RunAsync();
    }

    partial void OnCommandPaletteQueryChanged(string value) => RefreshCommandPaletteResults();

    private void RefreshCommandPaletteResults()
    {
        var query = CommandPaletteQuery.Trim();
        CommandPaletteResults.Clear();
        foreach (var entry in EnumeratePaletteEntries())
        {
            if (query.Length == 0 || Matches(entry, query))
            {
                CommandPaletteResults.Add(entry);
            }
        }

        SelectedPaletteCommand = CommandPaletteResults.FirstOrDefault();
    }

    private IEnumerable<CommandPaletteEntry> EnumeratePaletteEntries()
    {
        yield return Entry(FileCategory, "新しい文書", PrimaryShortcut("N"), NewDocument);
        yield return Entry(FileCategory, "ファイルを開く", PrimaryShortcut("O"), () => OpenAsync());
        foreach (var definition in EditorCommandCatalog.WorkspaceCommands)
        {
            if (!HasFolder && definition.Id is not
                ("OpenFolder" or "ToggleFolderTree" or "ToggleSidePanel" or "ShowOutline" or "ShowBookmarks"
                    or "ShowFolderTree")
                && !(SidePanel.IsFolderTreePanel && definition.Id is "RefreshFolder" or "CollapseFolders"))
            {
                continue;
            }
            var command = definition.Id switch
            {
                "OpenFolder" => (System.Windows.Input.ICommand)OpenFolderCommand,
                "CloseFolder" => CloseFolderCommand,
                "ToggleFolderTree" => ToggleFolderTreeCommand,
                "ToggleSidePanel" => SidePanel.ToggleSidePanelCommand,
                "ShowOutline" => SidePanel.ShowOutlineCommand,
                "ShowBookmarks" => SidePanel.ShowBookmarksCommand,
                "ShowFolderTree" => SidePanel.ShowFolderTreeCommand,
                "RefreshFolder" => RefreshFolderCommand,
                "CollapseFolders" => CollapseFoldersCommand,
                _ => RevealFileInFolderCommand,
            };
            yield return Entry(definition.Category, definition.Title, PlatformGesture(definition.Gesture), async () =>
            {
                if (command is IAsyncRelayCommand asyncCommand) await asyncCommand.ExecuteAsync(null);
                else command.Execute(null);
            });
        }

        if (IsDocumentSelected)
        {
            yield return Entry(FileCategory, "保存", PrimaryShortcut("S"), () => SaveAsync());
            yield return Entry(FileCategory, "名前を付けて保存", PrimaryShiftShortcut("S"), () => SaveAsAsync());
        }

        if (Documents.Any(document => document.IsModified))
        {
            yield return Entry(FileCategory, "すべて保存", PrimaryAltShortcut("S"), () => SaveAllAsync());
        }

        if (CanReload())
        {
            yield return Entry(FileCategory, "ディスクから開き直す", PrimaryShiftShortcut("R"), () => ReloadAsync());
        }

        if (SelectedTab is { } tab)
        {
            yield return Entry(FileCategory, "このタブを閉じる", PrimaryShortcut("W"), () => CloseTabCoreAsync(tab));
            if (CanCloseOtherTabs(tab))
            {
                yield return Entry(FileCategory, "他のタブを閉じる", null, () => CloseOtherTabsAsync(tab));
            }

            if (CanCloseTabsBelow(tab))
            {
                yield return Entry(FileCategory, "右側のタブを閉じる", null, () => CloseTabsBelowAsync(tab));
            }

            if (GetTabFilePath(tab) is not null)
            {
                yield return Entry(FileCategory, "パスのコピー", null, () => CopyTabFilePathAsync(tab));
            }

            if (CanOperateOnTabFile(tab))
            {
                yield return Entry(FileCategory, RevealHeader, null, () => RevealTabFileAsync(tab));
            }
        }

        if (_closedTabPaths.Count > 0)
        {
            yield return Entry(FileCategory, "閉じたタブを開く", PrimaryShiftShortcut("T"), () => ReopenClosedTabAsync());
        }

        foreach (var path in RecentFilePaths)
        {
            yield return Entry(FileCategory, $"最近開いたファイル: {Path.GetFileName(path)}", null, () => OpenRecentFileAsync(path));
        }

        yield return Entry(SearchCategory, "フォルダから探す", PrimaryShiftShortcut("F"), () => GrepAsync());

        if (CanTogglePreview())
        {
            yield return Entry(ViewCategory, "Markdown / CSV プレビューを切り替え", PrimaryShiftShortcut("M"), TogglePreview);
        }

        yield return Entry(ViewCategory, "設定を開く", PrimaryShortcut(","), () => EnsureSettingsTab(select: true));
        if (SelectedPdf is { } pdf)
        {
            foreach (var definition in EditorCommandCatalog.PdfCommands)
            {
                if (definition.Id == "CopyPdfSelection"
                        ? !pdf.HasTextSelection
                        : pdf.CurrentTextPage is not { Characters.Count: > 0 }) continue;
                yield return Entry(definition.Category, definition.Title, PlatformGesture(definition.Gesture),
                    () =>
                    {
                        if (definition.Id == "CopyPdfSelection") return CopyPdfSelectionAsync();
                        pdf.SelectAllTextCommand.Execute(null);
                        return Task.CompletedTask;
                    });
            }
            yield return Entry(EditorCommandCatalog.JumpCategory, "PDF の指定ページへ移動", null, () => GoToPdfPageAsync(pdf));
            yield return Entry(ViewCategory, "PDF を高さに合わせる", null, () => pdf.FitHeightCommand.ExecuteAsync(null));
            yield return Entry(ViewCategory, "PDF を幅に合わせる", null, () => pdf.FitWidthCommand.ExecuteAsync(null));
        }
        if (OperatingSystem.IsWindows() || OperatingSystem.IsMacOS())
        {
            yield return Entry(ViewCategory, "更新を確認", null, () => _dialogs.CheckForUpdatesAsync(manually: true));
        }

        yield return Entry(MacroCategory, MacroRecordingTitle, "Shift+F1", ToggleMacroRecording);
        if (HasRecordedMacro)
        {
            yield return Entry(MacroCategory, "マクロを実行", "Shift+F5", () => RunMacroAsync());
            yield return Entry(MacroCategory, "回数を指定してマクロを実行", null, () => RunMacroRepeatedlyAsync());
            yield return Entry(MacroCategory, "マクロに名前を付けて保存", null, () => SaveMacroAsAsync());
        }

        foreach (var macro in SavedMacros)
        {
            var saved = macro;
            yield return Entry(MacroCategory, $"{saved.Name}（{saved.Summary}）", null, () => RunSavedMacroAsync(saved));
        }

        foreach (var macro in SavedMacros)
        {
            var saved = macro;
            yield return Entry(MacroCategory, $"保存したマクロを削除: {saved.Name}", null,
                () => DeleteSavedMacroCommand.Execute(saved));
        }

        if (!IsDocumentSelected)
        {
            yield break;
        }

        foreach (var definition in EditorCommandCatalog.All)
        {
            if (!CanRunEditorCommand(definition.Id))
            {
                continue;
            }

            yield return new CommandPaletteEntry(
                definition.Category,
                definition.Title,
                definition.Id == EditorCommandId.GoToLine ? PrimaryShortcut("G") : definition.Gesture,
                () => RunEditorCommandAsync(definition.Id));
        }
    }

    private static CommandPaletteEntry Entry(string category, string title, string? gesture, Func<Task> run)
        => new(category, title, gesture, run);

    private static string? PlatformGesture(string? gesture)
        => OperatingSystem.IsMacOS() ? CommandPaletteEntry.ToMacGesture(gesture) : gesture;

    private static string PrimaryShortcut(string key)
        => OperatingSystem.IsMacOS() ? $"⌘{key}" : $"Ctrl+{key}";

    private static string PrimaryShiftShortcut(string key)
        => OperatingSystem.IsMacOS() ? $"⇧⌘{key}" : $"Ctrl+Shift+{key}";

    private static string PrimaryAltShortcut(string key)
        => OperatingSystem.IsMacOS() ? $"⌥⌘{key}" : $"Ctrl+Alt+{key}";

    private static CommandPaletteEntry Entry(string category, string title, string? gesture, Action run)
        => new(category, title, gesture, () =>
        {
            run();
            return Task.CompletedTask;
        });

    private static bool Matches(CommandPaletteEntry entry, string query)
        => entry.Title.Contains(query, StringComparison.OrdinalIgnoreCase)
            || entry.Category.Contains(query, StringComparison.OrdinalIgnoreCase);

    private static readonly EditorCommandId[] NotRecordable =
        [EditorCommandId.GoToLine, EditorCommandId.BookmarkPattern,
         EditorCommandId.SortCsvAscending, EditorCommandId.SortCsvDescending,
         EditorCommandId.SortCsvAscendingWithHeader, EditorCommandId.SortCsvDescendingWithHeader];

    private bool CanRunEditorCommand(EditorCommandId commandId)
        => SelectedDocument is { } document &&
            (commandId is EditorCommandId.AppendCsvRow or EditorCommandId.AppendCsvColumn
                or EditorCommandId.SortCsvAscending or EditorCommandId.SortCsvDescending
                or EditorCommandId.SortCsvAscendingWithHeader or EditorCommandId.SortCsvDescendingWithHeader
                ? document.IsCsv
                : !document.IsCsvPreview);

    [RelayCommand(CanExecute = nameof(CanRunEditorCommand))]
    private Task RunEditorCommandAsync(EditorCommandId commandId)
        => RunEditorCommandCoreAsync(commandId, null);

    private async Task RunEditorCommandCoreAsync(EditorCommandId commandId, object? macroGroup)
    {
        if (macroGroup is not null && NotRecordable.Contains(commandId))
        {
            _macroPlaybackAborted = true;
            StatusMessage = "入力が必要な操作はマクロで再生できません";
            return;
        }

        var target = SelectedDocument;
        var version = target?.EditorDocument.Version;
        await ExecuteEditorCommandAsync(commandId, macroGroup);
        if (NotRecordable.Contains(commandId))
        {
            ReportNotRecorded("入力を尋ねるため");
        }

        if (target is not null && ReferenceEquals(SelectedDocument, target)
            && !ReferenceEquals(target.EditorDocument.Version, version))
        {
            AlignCaretColumn();
        }
    }

    private async Task ExecuteEditorCommandAsync(EditorCommandId commandId, object? macroGroup)
    {
        if (!CanRunEditorCommand(commandId))
        {
            return;
        }

        if (IsCapturingMacro && !NotRecordable.Contains(commandId))
        {
            RecordMacroStep(new MacroStep { Kind = MacroStepKind.Command, Command = commandId });
        }

        if (SelectedDocument is not { } document)
        {
            return;
        }

        var title = EditorCommandCatalog.TitleOf(commandId);
        var tabWidth = Options.IndentationSize;

        switch (commandId)
        {
            case EditorCommandId.SortCsvAscending:
            case EditorCommandId.SortCsvDescending:
            case EditorCommandId.SortCsvAscendingWithHeader:
            case EditorCommandId.SortCsvDescendingWithHeader:
                await SortCsvAsync(document,
                    commandId is EditorCommandId.SortCsvDescending or EditorCommandId.SortCsvDescendingWithHeader,
                    commandId is EditorCommandId.SortCsvAscendingWithHeader or EditorCommandId.SortCsvDescendingWithHeader);
                break;
            case EditorCommandId.AppendCsvRow:
            case EditorCommandId.AppendCsvColumn:
                if (!await AppendCsvDimensionAsync(document, commandId == EditorCommandId.AppendCsvRow, macroGroup)
                    && macroGroup is not null)
                {
                    _macroPlaybackAborted = true;
                }
                break;

            case EditorCommandId.ToUpper:
                Report(title, document.TransformSelection(TextTransforms.ToUpper));
                break;
            case EditorCommandId.ToLower:
                Report(title, document.TransformSelection(TextTransforms.ToLower));
                break;
            case EditorCommandId.ToHalfWidth:
                Report(title, document.TransformSelection(TextTransforms.ToHalfWidth));
                break;
            case EditorCommandId.ToFullWidth:
                Report(title, document.TransformSelection(TextTransforms.ToFullWidth));
                break;
            case EditorCommandId.ToHalfWidthAlphanumeric:
                Report(title, document.TransformSelection(TextTransforms.ToHalfWidthAlphanumeric));
                break;
            case EditorCommandId.ToFullWidthAlphanumeric:
                Report(title, document.TransformSelection(TextTransforms.ToFullWidthAlphanumeric));
                break;
            case EditorCommandId.ToHalfWidthKatakana:
                Report(title, document.TransformSelection(TextTransforms.ToHalfWidthKatakana));
                break;
            case EditorCommandId.ToFullWidthKatakana:
                Report(title, document.TransformSelection(TextTransforms.ToFullWidthKatakana));
                break;
            case EditorCommandId.HalfWidthKatakanaToHiragana:
                Report(title, document.TransformSelection(TextTransforms.HalfWidthKatakanaToHiragana));
                break;
            case EditorCommandId.ToFullWidthKatakanaAll:
                Report(title, document.TransformSelection(TextTransforms.ToFullWidthKatakanaAll));
                break;
            case EditorCommandId.ToFullWidthHiraganaAll:
                Report(title, document.TransformSelection(TextTransforms.ToFullWidthHiraganaAll));
                break;
            case EditorCommandId.TabToSpace:
                Report(title, document.TransformSelection(text => TextTransforms.TabToSpace(text, tabWidth)));
                break;
            case EditorCommandId.SpaceToTab:
                Report(title, document.TransformSelection(text => TextTransforms.SpaceToTab(text, tabWidth)));
                break;
            case EditorCommandId.Base64Encode:
                Report(title, document.TransformSelection(TextTransforms.Base64Encode));
                break;
            case EditorCommandId.Base64Decode:
                Report(title, document.TryTransformSelection(TextTransforms.Base64Decode),
                    "Base64 として読めない文字列です");
                break;
            case EditorCommandId.UrlEncode:
                Report(title, document.TransformSelection(TextTransforms.UrlEncode));
                break;
            case EditorCommandId.UrlDecode:
                Report(title, document.TryTransformSelection(TextTransforms.UrlDecode),
                    "URL エンコードとして読めない文字列です");
                break;

            case EditorCommandId.FormatDocument:
                FormatDocument(document);
                break;
            case EditorCommandId.TrimLineStarts:
                document.TransformSelectedLines(TextTransforms.TrimLineStarts);
                StatusMessage = $"{title}しました";
                break;
            case EditorCommandId.TrimLineEnds:
                document.TransformSelectedLines(TextTransforms.TrimLineEnds);
                StatusMessage = $"{title}しました";
                break;
            case EditorCommandId.SortLinesAscending:
                document.ReorderSelectedLines(
                    text => TextTransforms.SortLines(text, descending: false),
                    lines => SortedPositions(lines, descending: false));
                StatusMessage = "選択行を昇順に並べ替えました";
                break;
            case EditorCommandId.SortLinesDescending:
                document.ReorderSelectedLines(
                    text => TextTransforms.SortLines(text, descending: true),
                    lines => SortedPositions(lines, descending: true));
                StatusMessage = "選択行を降順に並べ替えました";
                break;
            case EditorCommandId.MergeLines:
                document.ReorderSelectedLines(TextTransforms.MergeLines, MergedPositions);
                StatusMessage = "重複行をまとめました";
                break;
            case EditorCommandId.DuplicateLine:
                document.DuplicateLines();
                StatusMessage = "行を二重化しました";
                break;
            case EditorCommandId.DeleteLine:
                document.DeleteLines();
                StatusMessage = "行を削除しました";
                break;
            case EditorCommandId.SelectLine:
                document.SelectCurrentLine();
                StatusMessage = "カーソル行を選択しました";
                break;
            case EditorCommandId.DeleteToLineStart:
                document.DeleteToLineStart();
                StatusMessage = "行頭まで削除しました";
                break;
            case EditorCommandId.DeleteToLineEnd:
                document.DeleteToLineEnd();
                StatusMessage = "行末まで削除しました";
                break;
            case EditorCommandId.IndentTab:
                document.IndentLines("\t");
                StatusMessage = "TAB で字下げしました";
                break;
            case EditorCommandId.UnindentTab:
                document.UnindentLines("\t", tabWidth);
                StatusMessage = "TAB の字下げを 1 段はがしました";
                break;
            case EditorCommandId.IndentSpace:
                document.IndentLines(new string(' ', tabWidth));
                StatusMessage = "空白で字下げしました";
                break;
            case EditorCommandId.UnindentSpace:
                document.UnindentLines(new string(' ', tabWidth));
                StatusMessage = "空白の字下げを 1 段はがしました";
                break;

            case EditorCommandId.InsertDate:
                document.InsertText(DateTime.Now.ToString("d"));
                StatusMessage = "日付を挿入しました";
                break;
            case EditorCommandId.InsertTime:
                document.InsertText(DateTime.Now.ToString("T"));
                StatusMessage = "時刻を挿入しました";
                break;
            case EditorCommandId.InsertFileName:
                InsertPathPart(document, fullPath: false);
                break;
            case EditorCommandId.InsertFilePath:
                InsertPathPart(document, fullPath: true);
                break;

            case EditorCommandId.GoToLine:
                await GoToLineAsync();
                break;
            case EditorCommandId.BookmarkToggle:
                StatusMessage = document.ToggleBookmark()
                    ? $"行 {document.CurrentLine:N0} にブックマークを付けました"
                    : $"行 {document.CurrentLine:N0} のブックマークを外しました";
                break;
            case EditorCommandId.BookmarkNext:
                StatusMessage = document.GoToNextBookmark()
                    ? $"行 {document.CurrentLine:N0} へ移動しました"
                    : "ブックマークがありません";
                break;
            case EditorCommandId.BookmarkPrevious:
                StatusMessage = document.GoToPreviousBookmark()
                    ? $"行 {document.CurrentLine:N0} へ移動しました"
                    : "ブックマークがありません";
                break;
            case EditorCommandId.BookmarkClear:
                document.Bookmarks.Clear();
                StatusMessage = "ブックマークをすべて外しました";
                break;
            case EditorCommandId.BookmarkPattern:
                await MarkBookmarksByPatternAsync(document);
                break;
            case EditorCommandId.GoToMatchingBracket:
                StatusMessage = document.GoToMatchingBracket()
                    ? "対応する括弧へ移動しました"
                    : "カーソル位置に対応する括弧がありません";
                break;
        }
    }

    private async Task MarkBookmarksByPatternAsync(DocumentViewModel document)
    {
        var pattern = await _dialogs.PromptTextAsync(
            "パターンに一致する行をマーク",
            "行に含まれる文字列を入力してください。",
            string.Empty);
        if (string.IsNullOrEmpty(pattern))
        {
            return;
        }

        var marked = document.Bookmarks.MarkMatching(
            line => line.Contains(pattern, StringComparison.Ordinal));
        StatusMessage = marked > 0
            ? $"{marked:N0} 行にブックマークを付けました"
            : "一致する行がありませんでした";
    }

    private void InsertPathPart(DocumentViewModel document, bool fullPath)
    {
        if (document.FilePath is not { } path)
        {
            StatusMessage = "保存していない文書にはパスがありません";
            return;
        }

        document.InsertText(fullPath ? path : Path.GetFileName(path));
        StatusMessage = fullPath ? "フルパスを挿入しました" : "ファイル名を挿入しました";
    }

    private async Task SortCsvAsync(DocumentViewModel document, bool descending, bool keepFirstRow)
    {
        var source = document.Text;
        using var cancellation = new CancellationTokenSource();
        using var watch = CancelCsvEditOnChange(document, cancellation);
        try
        {
            var answer = await _dialogs.PromptTextAsync("CSVのソート",
                "基準にする列番号（1から）を入力してください。行全体を並べ替えます。" +
                (keepFirstRow ? "先頭行は固定します。" : "先頭行も含めます。"), "1");
            if (answer is null || cancellation.IsCancellationRequested)
            {
                return;
            }
            if (!int.TryParse(answer.Trim(), out var column) || column < 1)
            {
                StatusMessage = "列番号には1以上の整数を入力してください";
                return;
            }
            var edit = await document.PrepareCsvSortAsync(source, column - 1, descending, keepFirstRow, cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();
            if (!ReferenceEquals(SelectedDocument, document))
            {
                return;
            }
            StatusMessage = edit is not null && document.TryApplyPreparedCsvEdit(edit)
                ? $"CSVを第{column}列で{(descending ? "降順" : "昇順")}にソートしました"
                : "CSVをソートできませんでした。列番号・引用符と操作上限を確認してください";
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            if (ReferenceEquals(SelectedDocument, document))
            {
                StatusMessage = "CSVが変更されたためソートを中止しました";
            }
        }
    }

    private IDisposable CancelCsvEditOnChange(DocumentViewModel document, CancellationTokenSource cancellation)
    {
        void OnChanged(object? sender, PropertyChangedEventArgs args)
        {
            if ((ReferenceEquals(sender, document)
                 && args.PropertyName is nameof(DocumentViewModel.Text) or nameof(DocumentViewModel.NewLine) or nameof(DocumentViewModel.FilePath))
                || (ReferenceEquals(sender, this) && args.PropertyName == nameof(SelectedTab)
                    && !ReferenceEquals(SelectedDocument, document)))
            {
                cancellation.Cancel();
            }
        }
        document.PropertyChanged += OnChanged;
        PropertyChanged += OnChanged;
        return new CsvEditWatch(() =>
        {
            document.PropertyChanged -= OnChanged;
            PropertyChanged -= OnChanged;
        });
    }

    private sealed class CsvEditWatch(Action unsubscribe) : IDisposable
    {
        public void Dispose() => unsubscribe();
    }

    private async Task<bool> AppendCsvDimensionAsync(DocumentViewModel document, bool rows, object? macroGroup)
    {
        var source = document.Text;
        const string rejected = "CSV の操作上限を超えているか、構造を変更できません。「編集へ戻る」で編集してください";
        if (source.Length > CsvTableEditingService.MaximumSourceLength)
        {
            StatusMessage = rejected;
            return false;
        }

        using var cancellation = new CancellationTokenSource();
        CsvDocument table;
        CsvPreparedEdit? prepared;
        var watch = CancelCsvEditOnChange(document, cancellation);
        try
        {
            if (!document.TryGetCsvPreview(source, out table))
            {
                table = macroGroup is null && source.Length >= 128 * 1024
                    ? await Task.Run(() => CsvDocumentParser.Parse(source, cancellation.Token), cancellation.Token)
                    : CsvDocumentParser.Parse(source, cancellation.Token);
                document.CacheCsvPreview(source, table);
            }
            if (table.HasUnterminatedQuotedField)
            {
                StatusMessage = "CSV の引用符が閉じていません。「編集へ戻る」で引用符を閉じてから再試行してください";
                return false;
            }
            prepared = await document.PrepareCsvStructureEditAsync(source,
                rows ? CsvTableOperation.InsertRows : CsvTableOperation.InsertColumns,
                rows ? table.TotalRowCount : table.TotalColumnCount, 1, cancellation.Token,
                inline: macroGroup is not null);
            cancellation.Token.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            if (ReferenceEquals(SelectedDocument, document))
            {
                StatusMessage = "CSV が変更されたため、行・列の追加を中止しました";
            }
            return false;
        }
        finally
        {
            watch.Dispose();
        }

        if (!ReferenceEquals(SelectedDocument, document))
        {
            return false;
        }
        if (prepared is null || !document.TryApplyPreparedCsvEdit(prepared))
        {
            StatusMessage = rejected;
            return false;
        }
        var outsidePreview = rows
            ? table.TotalRowCount >= CsvDocumentParser.MaxPreviewRows
            : table.TotalColumnCount >= CsvDocumentParser.MaxPreviewColumns;
        StatusMessage = (rows ? "CSV の末尾に行を追加しました" : "CSV の末尾に列を追加しました")
            + (outsidePreview ? "。追加先はプレビューの表示上限外です。「編集へ戻る」で確認・編集してください" : string.Empty);
        return true;
    }

    private static int[] SortedPositions(string[] lines, bool descending)
    {
        var indexes = Enumerable.Range(0, lines.Length);
        var order = descending
            ? indexes.OrderByDescending(index => lines[index], StringComparer.Ordinal)
            : indexes.OrderBy(index => lines[index], StringComparer.Ordinal);
        var positions = new int[lines.Length];
        var position = 0;
        foreach (var index in order)
        {
            positions[index] = position++;
        }

        return positions;
    }

    private static int[] MergedPositions(string[] lines)
    {
        var positions = new int[lines.Length];
        for (var index = 1; index < lines.Length; index++)
        {
            positions[index] = positions[index - 1]
                + (string.Equals(lines[index - 1], lines[index], StringComparison.Ordinal) ? 0 : 1);
        }

        return positions;
    }

    private void FormatDocument(DocumentViewModel document)
    {
        DocumentFormatResult result;
        try
        {
            result = DocumentFormattingService.Format(
                document.FilePath,
                document.Text,
                document.NewLine,
                Options.IndentationSize,
                Options.ConvertTabsToSpaces);
        }
        catch (Exception exception)
        {
            AppLogger.For<MainWindowViewModel>().Error($"書式整形に失敗しました: {document.FilePath}", exception);
            StatusMessage = "書式整形できませんでした。文書は変更していません";
            return;
        }

        switch (result.Outcome)
        {
            case DocumentFormatOutcome.Success:
                StatusMessage = document.ReplaceWholeDocument(result.Text!)
                    ? "文書全体を書式整形しました"
                    : "文書は既に整形されています";
                break;
            case DocumentFormatOutcome.Invalid:
                StatusMessage = result.Message ?? "構文を解釈できないため書式整形できませんでした";
                break;
            default:
                StatusMessage = result.Message ?? "このファイル形式の書式整形には対応していません";
                break;
        }
    }

    private void Report(string title, bool applied, string failureMessage = "変換する範囲を選択してください")
        => StatusMessage = applied ? $"{title} を適用しました" : failureMessage;
}
