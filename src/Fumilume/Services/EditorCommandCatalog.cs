namespace Fumilume.Services;

public enum EditorCommandId
{
    ToLower,
    ToUpper,
    ToHalfWidth,
    ToFullWidth,
    ToHalfWidthKatakana,
    ToFullWidthKatakana,
    ToFullWidthKatakanaAll,
    ToFullWidthHiraganaAll,
    HalfWidthKatakanaToHiragana,
    ToFullWidthAlphanumeric,
    ToHalfWidthAlphanumeric,
    TabToSpace,
    SpaceToTab,
    Base64Encode,
    Base64Decode,
    UrlEncode,
    UrlDecode,

    FormatDocument,
    TrimLineStarts,
    TrimLineEnds,
    SortLinesAscending,
    SortLinesDescending,
    MergeLines,
    DuplicateLine,
    DeleteLine,
    SelectLine,
    IndentTab,
    UnindentTab,
    IndentSpace,
    UnindentSpace,
    DeleteToLineStart,
    DeleteToLineEnd,

    InsertDate,
    InsertTime,
    InsertFileName,
    InsertFilePath,

    GoToLine,
    GoToMatchingBracket,
    BookmarkToggle,
    BookmarkNext,
    BookmarkPrevious,
    BookmarkClear,
    BookmarkPattern,
    AppendCsvRow,
    AppendCsvColumn,
    SortCsvAscending,
    SortCsvDescending,
    SortCsvAscendingWithHeader,
    SortCsvDescendingWithHeader,
}

public sealed record EditorCommandDefinition(
    EditorCommandId Id,
    string Category,
    string Title,
    string? Gesture = null);

public sealed record WorkspaceCommandDefinition(string Id, string Category, string Title, string? Gesture = null);

public static class EditorCommandCatalog
{
    public static IReadOnlyList<WorkspaceCommandDefinition> WorkspaceCommands { get; } =
    [
        new("OpenFolder", "ファイル", "フォルダを開く", "Ctrl+K, Ctrl+O"),
        new("CloseFolder", "ファイル", "フォルダを閉じる"),
        new("ToggleFolderTree", "表示", "エクスプローラーを表示 / 直前のパネルへ戻す", "Ctrl+B"),
        new("ToggleSidePanel", "表示", "サイドパネルを開く / 閉じる", "Ctrl+Shift+B"),
        new("ShowOutline", "表示", "アウトラインを表示"),
        new("ShowBookmarks", "表示", "ブックマーク一覧を表示"),
        new("ShowFolderTree", "表示", "フォルダツリー（PC 全体）を表示"),
        new("RefreshFolder", "表示", "エクスプローラーを更新"),
        new("CollapseFolders", "表示", "エクスプローラーをすべて折りたたむ"),
        new("RevealFileInFolder", "表示", "現在のファイルをエクスプローラーに表示"),
    ];

    public const string EditCategory = "編集";

    public static IReadOnlyList<WorkspaceCommandDefinition> PdfCommands { get; } =
    [
        new("CopyPdfSelection", EditCategory, "PDF の選択した文字をコピー", "Ctrl+C"),
        new("SelectAllPdfText", EditCategory, "PDF のページ内の文字をすべて選択", "Ctrl+A"),
    ];
    public const string ConvertCategory = "変換";
    public const string InsertCategory = "挿入";

    public const string JumpCategory = "検索・移動";

    public static IReadOnlyList<EditorCommandCategoryIcon> CategoryIcons { get; } =
    [
        new(EditCategory, ""),
        new(ConvertCategory, ""),
        new(InsertCategory, ""),
        new(JumpCategory, ""),
    ];

    public static IReadOnlyList<EditorCommandDefinition> All { get; } =
    [
        new(EditorCommandId.ToUpper, ConvertCategory, "大文字", "Ctrl+F7"),
        new(EditorCommandId.ToLower, ConvertCategory, "小文字", "Ctrl+F6"),
        new(EditorCommandId.ToHalfWidth, ConvertCategory, "全角→半角"),
        new(EditorCommandId.ToFullWidth, ConvertCategory, "半角→全角"),
        new(EditorCommandId.ToHalfWidthAlphanumeric, ConvertCategory, "全角英数→半角英数"),
        new(EditorCommandId.ToFullWidthAlphanumeric, ConvertCategory, "半角英数→全角英数"),
        new(EditorCommandId.ToHalfWidthKatakana, ConvertCategory, "全角カタカナ→半角カタカナ"),
        new(EditorCommandId.ToFullWidthKatakana, ConvertCategory, "半角カタカナ→全角カタカナ"),
        new(EditorCommandId.HalfWidthKatakanaToHiragana, ConvertCategory, "半角カタカナ→全角ひらがな"),
        new(EditorCommandId.ToFullWidthKatakanaAll, ConvertCategory, "半角＋全ひら→全角カタカナ"),
        new(EditorCommandId.ToFullWidthHiraganaAll, ConvertCategory, "半角＋全カタ→全角ひらがな"),
        new(EditorCommandId.TabToSpace, ConvertCategory, "TAB→空白", "Ctrl+Alt+F5"),
        new(EditorCommandId.SpaceToTab, ConvertCategory, "空白→TAB", "Ctrl+Shift+Alt+F5"),
        new(EditorCommandId.Base64Encode, ConvertCategory, "Base64 エンコード"),
        new(EditorCommandId.Base64Decode, ConvertCategory, "Base64 デコード", "Alt+F6"),
        new(EditorCommandId.UrlEncode, ConvertCategory, "URL エンコード"),
        new(EditorCommandId.UrlDecode, ConvertCategory, "URL デコード"),

        new(EditorCommandId.FormatDocument, EditCategory, "文書全体を書式整形", "Ctrl+K, Ctrl+D"),
        new(EditorCommandId.DuplicateLine, EditCategory, "行の二重化", "Ctrl+I"),
        new(EditorCommandId.DeleteLine, EditCategory, "行削除", "Ctrl+Shift+E"),
        new(EditorCommandId.SelectLine, EditCategory, "1 行選択"),
        new(EditorCommandId.DeleteToLineStart, EditCategory, "行頭まで削除"),
        new(EditorCommandId.DeleteToLineEnd, EditCategory, "行末まで削除"),
        new(EditorCommandId.IndentTab, EditCategory, "TAB インデント", "Tab"),
        new(EditorCommandId.UnindentTab, EditCategory, "逆 TAB インデント", "Shift+Tab"),
        new(EditorCommandId.IndentSpace, EditCategory, "SPACE インデント"),
        new(EditorCommandId.UnindentSpace, EditCategory, "逆 SPACE インデント"),
        new(EditorCommandId.TrimLineStarts, EditCategory, "行頭の空白を削除", "Alt+L"),
        new(EditorCommandId.TrimLineEnds, EditCategory, "行末の空白を削除"),
        new(EditorCommandId.SortLinesAscending, EditCategory, "選択行を昇順ソート"),
        new(EditorCommandId.SortLinesDescending, EditCategory, "選択行を降順ソート"),
        new(EditorCommandId.MergeLines, EditCategory, "重複行をマージ"),

        new(EditorCommandId.InsertDate, InsertCategory, "日付を挿入"),
        new(EditorCommandId.InsertTime, InsertCategory, "時刻を挿入"),
        new(EditorCommandId.InsertFileName, InsertCategory, "ファイル名を挿入"),
        new(EditorCommandId.InsertFilePath, InsertCategory, "フルパスを挿入"),
        new(EditorCommandId.AppendCsvRow, InsertCategory, "CSV の末尾に行を追加"),
        new(EditorCommandId.AppendCsvColumn, InsertCategory, "CSV の末尾に列を追加"),
        new(EditorCommandId.SortCsvAscending, EditCategory, "CSV を列指定で昇順にソート"),
        new(EditorCommandId.SortCsvDescending, EditCategory, "CSV を列指定で降順にソート"),
        new(EditorCommandId.SortCsvAscendingWithHeader, EditCategory, "CSV の先頭行を固定して列指定で昇順にソート"),
        new(EditorCommandId.SortCsvDescendingWithHeader, EditCategory, "CSV の先頭行を固定して列指定で降順にソート"),

        new(EditorCommandId.GoToLine, JumpCategory, "指定行へ移動", "Ctrl+G"),
        new(EditorCommandId.GoToMatchingBracket, JumpCategory, "対括弧の検索", "Ctrl+OemCloseBrackets"),
        new(EditorCommandId.BookmarkToggle, JumpCategory, "ブックマークの設定・解除", "Ctrl+F2"),
        new(EditorCommandId.BookmarkNext, JumpCategory, "次のブックマークへ", "F2"),
        new(EditorCommandId.BookmarkPrevious, JumpCategory, "前のブックマークへ", "Shift+F2"),
        new(EditorCommandId.BookmarkClear, JumpCategory, "ブックマークの全解除", "Ctrl+Shift+F2"),
        new(EditorCommandId.BookmarkPattern, JumpCategory, "パターンに一致する行をマーク"),
    ];

    public static IReadOnlyList<EditorCommandGroup> Groups { get; } =
    [
        .. All.GroupBy(command => command.Category)
            .Select(group => new EditorCommandGroup(group.Key, [.. group])),
    ];

    private static readonly Dictionary<EditorCommandId, EditorCommandDefinition> ById =
        All.ToDictionary(command => command.Id);

    public static string TitleOf(EditorCommandId id)
        => ById.TryGetValue(id, out var command) ? command.Title : id.ToString();
}

public sealed record EditorCommandGroup(string Category, IReadOnlyList<EditorCommandDefinition> Commands);

public sealed record EditorCommandCategoryIcon(string Category, string Glyph);
