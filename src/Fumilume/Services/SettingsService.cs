using System.Text.Json;
using System.Text.Json.Serialization;

namespace Fumilume.Services;

/// <summary>アプリ設定（OS ごとの AppStoragePaths.Directory に永続化）。</summary>
public sealed class AppSettings
{
    // ===== 表示 =====
    public bool ShowLineNumbers { get; set; } = true;

    public bool WordWrap { get; set; }

    /// <summary>折り返した続きの行を、元の行の字下げに合わせるか（sakura の「折り返し桁の字下げ」相当）。</summary>
    public bool InheritWordWrapIndentation { get; set; } = true;

    public bool HighlightCurrentLine { get; set; } = true;

    /// <summary>拡張子に応じた構文の色分け（秀丸の「強調表示」相当）。</summary>
    public bool EnableSyntaxHighlighting { get; set; } = true;

    /// <summary>指定桁に縦線を引く（sakura のタイプ別設定『スクリーン』の指定桁縦線）。</summary>
    public bool ShowColumnRuler { get; set; }

    public int ColumnRulerPosition { get; set; } = AppSettingsDefaults.ColumnRulerPosition;

    /// <summary>行の高さの倍率。1.0 が既定。</summary>
    public double LineHeightFactor { get; set; } = AppSettingsDefaults.LineHeightFactor;

    // ===== 記号の表示（sakura のタイプ別設定『スクリーン』相当。sakura と同じく種類ごとに切る） =====
    public bool ShowSpaces { get; set; }

    /// <summary>全角空白の記号（フォントが持つグリフ）を見せる。キーの無い既存設定は表示のままにする。</summary>
    public bool ShowFullWidthSpaces { get; set; } = true;

    public bool ShowTabs { get; set; }

    public bool ShowEndOfLine { get; set; }

    /// <summary>制御文字を枠付きで見せる。</summary>
    public bool ShowControlCharacters { get; set; } = true;

    // ===== フォント =====
    /// <summary>メニューや設定画面など、UI 全体で使うフォント。</summary>
    public string UiFontFamily { get; set; } = AppSettingsDefaults.UiFontFamily;

    public double UiFontSize { get; set; } = AppSettingsDefaults.UiFontSize;

    /// <summary>既定値を見直した版（<see cref="AppSettingsDefaults.CurrentRevision"/>）。旧既定の一度きりの置き換えに使う。</summary>
    public int SettingsRevision { get; set; }

    /// <summary>エディタで使うフォント。既存 settings.json との互換性を保つためプロパティ名は維持する。</summary>
    public string FontFamily { get; set; } = AppSettingsDefaults.FontFamily;

    public double FontSize { get; set; } = AppSettingsDefaults.FontSize;

    // ===== 編集 =====
    public int IndentationSize { get; set; } = AppSettingsDefaults.IndentationSize;

    public bool ConvertTabsToSpaces { get; set; }

    /// <summary>Tab キーを編集領域が受け取る（OFF だと次のコントロールへフォーカスが移る）。</summary>
    public bool AcceptsTab { get; set; } = true;

    /// <summary>Alt+ドラッグの矩形選択（sakura の矩形選択）。</summary>
    public bool EnableRectangularSelection { get; set; } = true;

    /// <summary>行末より右へもカーソルを置ける（sakura の「フリーカーソルモード」）。</summary>
    public bool EnableVirtualSpace { get; set; }

    /// <summary>選択したテキストをドラッグして動かす（sakura の「OLE によるドラッグ＆ドロップ」）。</summary>
    public bool EnableTextDragDrop { get; set; } = true;

    /// <summary>選択が無いときのコピー・切り取りを行全体に効かせる（sakura の「選択なしでコピー」）。</summary>
    public bool CutCopyWholeLine { get; set; } = true;

    /// <summary>最終行より下へスクロールできるか。</summary>
    public bool AllowScrollBelowDocument { get; set; } = true;

    /// <summary>Insert キーで上書きモードへ切り替えられるか（sakura の「挿入／上書きモード切り替え」）。</summary>
    public bool AllowToggleOverstrikeMode { get; set; } = true;

    /// <summary>文字を打っている間はマウスカーソルを隠す。</summary>
    public bool HideCursorWhileTyping { get; set; } = true;

    /// <summary>URL をクリックで開けるようにする（sakura の「クリッカブル URL」）。</summary>
    public bool EnableHyperlinks { get; set; } = true;

    // ===== 検索（sakura の共通設定『検索』相当） =====
    /// <summary>検索の既定で大文字小文字を区別する。</summary>
    public bool SearchMatchCase { get; set; }

    /// <summary>検索の既定を正規表現にする。</summary>
    public bool SearchUseRegex { get; set; }

    /// <summary>検索を開くときカーソル位置の単語を初期値にする（sakura の m_bCaretTextForSearch）。</summary>
    public bool SearchUseCaretWord { get; set; } = true;

    // ===== フォルダ横断検索（秀丸の grep 相当） =====
    /// <summary>前回探した文字列。次に検索を開いたときの初期値になる。</summary>
    public string GrepPattern { get; set; } = string.Empty;

    /// <summary>前回探したフォルダ。</summary>
    public string GrepFolder { get; set; } = string.Empty;

    /// <summary>対象にするファイル名のパターン（<c>;</c> 区切り）。</summary>
    public string GrepFileMask { get; set; } = AppSettingsDefaults.GrepFileMask;

    public bool GrepIncludeSubfolders { get; set; } = true;

    // ===== 左サイドのパネル =====
    /// <summary>前回開いていた左パネル（SidePanelKind の名前。未設定・読めない値・旧版の「Tabs」はエクスプローラーへ倒す）。</summary>
    public string SidePanel { get; set; } = "Explorer";

    /// <summary>左パネルを開いているか。項目の無い旧設定は開いている（true）に倒す。</summary>
    public bool SidePanelOpen { get; set; } = true;

    /// <summary>左パネル（検索・アウトライン等）の幅。</summary>
    public double SidePanelWidth { get; set; } = AppSettingsDefaults.SidePanelWidth;

    // ===== ファイル（sakura の共通設定『ファイル』『バックアップ』相当） =====
    /// <summary>開き直したときに前回のカーソル位置へ戻す（sakura の m_bRestoreCurPosition）。</summary>
    public bool RestoreCaretPosition { get; set; } = true;

    /// <summary>大きなファイルを開く前に確認する（sakura の m_bAlertIfLargeFile）。</summary>
    public bool WarnOnLargeFile { get; set; } = true;

    /// <summary>確認を出し始めるファイルサイズ（MB）。</summary>
    public int LargeFileThresholdMegabytes { get; set; } = AppSettingsDefaults.LargeFileThresholdMegabytes;

    /// <summary>上書き保存の前に .bak を作る（sakura の m_bBackUp）。</summary>
    public bool CreateBackupOnSave { get; set; }

    /// <summary>終了時に確認する（sakura の m_bExitConfirm）。未保存が無いときも尋ねる。</summary>
    public bool ConfirmOnExit { get; set; }

    /// <summary>
    /// 終了時のタブを次回起動時に復元する（メモ帳と同じ扱い）。
    /// ON のときは未保存のまま閉じられ、内容は session.json 側へ引き継がれる。
    /// </summary>
    public bool RestoreSession { get; set; } = true;

    /// <summary>前回のカーソル位置を覚えておく入れ物（パス → 文字位置）。</summary>
    public Dictionary<string, int> CaretPositions { get; set; } = [];

    /// <summary>開いたファイルの履歴（新しい順の絶対パス）。文書ツールバーの履歴ボタンが使う。</summary>
    public List<string> RecentFiles { get; set; } = [];

    // ===== 外観 =====
    /// <summary>"System" / "Light" / "Dark"。列挙体ではなく文字列なのは、未知の値が入っても
    /// 既定へ落として読み込みを続けられるようにするため。</summary>
    public string ThemeMode { get; set; } = AppSettingsDefaults.ThemeMode;

    public bool UseAcrylic { get; set; } = true;

    // ===== ウィンドウ =====
    public bool RememberWindowBounds { get; set; } = true;

    /// <summary>前回のウィンドウサイズ（0 以下なら既定値を使う）。</summary>
    public double WindowWidth { get; set; }

    public double WindowHeight { get; set; }

    /// <summary>前回のウィンドウ位置（<see cref="int.MinValue"/> なら OS 既定）。</summary>
    public int WindowX { get; set; } = int.MinValue;

    public int WindowY { get; set; } = int.MinValue;

    public bool WindowMaximized { get; set; }

    // ===== 更新 =====
    public bool CheckUpdatesOnStartup { get; set; } = true;
}

/// <summary>既定値の正本。<see cref="AppSettings"/> の初期化と <see cref="SettingsService"/> の
/// 正規化で同じ値を参照するために切り出してある。</summary>
internal static class AppSettingsDefaults
{
    public const string LegacyUiFontFamily = "Inter";
    public const string LegacyEditorFontFamily = "'Cascadia Mono', Consolas, monospace";
    public static string UiFontFamily { get; } = AppFontFamilies.SystemJapaneseUiName;

    /// <summary>既定値を見直した版。この版より古い設定は、旧既定の値だけを現行の既定へ一度だけ置き換える。</summary>
    public const int CurrentRevision = 1;

    public const double UiFontSize = 14;
    public const string FontFamily = AppFontFamilies.UdevGothicJpDocName;
    public const double FontSize = 15;
    public const int IndentationSize = 4;
    public const string ThemeMode = "System";
    public const int ColumnRulerPosition = 80;
    public const double LineHeightFactor = 1.0;
    public const int LargeFileThresholdMegabytes = 32;
    public const string GrepFileMask = "*.*";
    public const double SidePanelWidth = 240;

    public const double MinimumFontSize = 8;
    public const double MaximumFontSize = 48;
    public const int MinimumIndentationSize = 1;
    public const int MaximumIndentationSize = 16;
    public const int MinimumColumnRulerPosition = 4;
    public const int MaximumColumnRulerPosition = 512;
    public const double MinimumLineHeightFactor = 0.8;
    public const double MaximumLineHeightFactor = 2.5;
    public const int MinimumLargeFileThresholdMegabytes = 1;
    // DocumentFileService の byte 配列上限を超えない整数 MB。
    public const int MaximumLargeFileThresholdMegabytes = 2047;

    public const double MinimumSidePanelWidth = 120;
    public const double MaximumSidePanelWidth = 480;

    /// <summary>覚えておくカーソル位置の件数。無制限だと settings.json が延々と太る。</summary>
    public const int MaximumCaretPositions = 200;

    /// <summary>覚えておく開いたファイルの履歴の件数。</summary>
    public const int MaximumRecentFiles = 30;

    public static readonly string[] ThemeModes = ["System", "Light", "Dark"];

    public static double NormalizeFontSize(double value) => Math.Clamp(value, MinimumFontSize, MaximumFontSize);

    public static int NormalizeIndentationSize(int value) => Math.Clamp(value, MinimumIndentationSize, MaximumIndentationSize);

    public static int NormalizeColumnRulerPosition(int value) => Math.Clamp(value, MinimumColumnRulerPosition, MaximumColumnRulerPosition);

    public static double NormalizeLineHeightFactor(double value) => Math.Clamp(value, MinimumLineHeightFactor, MaximumLineHeightFactor);

    public static int NormalizeLargeFileThreshold(int value) => Math.Clamp(value, MinimumLargeFileThresholdMegabytes, MaximumLargeFileThresholdMegabytes);
}

// PublishAot=true のためリフレクションベースのシリアライザは使えない。ソース生成を通す。
[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(AppSettings))]
internal sealed partial class SettingsJsonContext : JsonSerializerContext;

/// <summary>設定の読み書き。読み込みは常に成功し、壊れていれば既定値を返す。</summary>
public static class SettingsService
{
    private static string SettingsPath => Path.Combine(AppStoragePaths.Directory, "settings.json");

    private static string BackupPath => SettingsPath + ".bak";

    /// <summary>設定を読む。ファイルが無い・壊れている場合は既定値を返す（例外は投げない）。</summary>
    public static AppSettings Load()
    {
        if (TryRead(SettingsPath, out var settings))
        {
            return settings;
        }

        // 本体が壊れていたときだけ退避コピーを見る（前回の正常な内容が残っている）。
        return TryRead(BackupPath, out var backup) ? backup : new AppSettings();
    }

    /// <summary>設定を書く。書き込めない環境（読み取り専用など）でも例外を外へ出さない。</summary>
    public static void Save(AppSettings settings)
    {
        try
        {
            var json = JsonSerializer.Serialize(Normalize(settings), SettingsJsonContext.Default.AppSettings);
            AtomicFile.WriteAllText(SettingsPath, json, BackupPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            // 設定が保存できないのは機能低下であって停止理由ではない。次回は既定値で起動する。
            AppLogger.For("Fumilume.SettingsService").Warn("設定を保存できませんでした。", ex);
        }
    }

    private static bool TryRead(string path, out AppSettings settings)
    {
        try
        {
            if (File.Exists(path))
            {
                var text = File.ReadAllText(path);
                var parsed = JsonSerializer.Deserialize(text, SettingsJsonContext.Default.AppSettings);
                if (parsed is not null)
                {
                    settings = Normalize(parsed);
                    return true;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // 壊れた JSON は既定値で起動して上書きさせる（起動できないほうが困る）。
            AppLogger.For("Fumilume.SettingsService").Warn($"設定ファイルを読み込めませんでした: {path}", ex);
        }

        settings = new AppSettings();
        return false;
    }

    /// <summary>範囲外の値を安全な値へ丸める。手書き編集や旧バージョンの値がそのまま UI へ届かないようにする。</summary>
    private static AppSettings Normalize(AppSettings settings)
    {
        settings.UiFontSize = AppSettingsDefaults.NormalizeFontSize(settings.UiFontSize);
        settings.FontSize = AppSettingsDefaults.NormalizeFontSize(settings.FontSize);
        settings.IndentationSize = AppSettingsDefaults.NormalizeIndentationSize(settings.IndentationSize);
        settings.ColumnRulerPosition = AppSettingsDefaults.NormalizeColumnRulerPosition(settings.ColumnRulerPosition);
        settings.LineHeightFactor = AppSettingsDefaults.NormalizeLineHeightFactor(settings.LineHeightFactor);
        settings.LargeFileThresholdMegabytes = AppSettingsDefaults.NormalizeLargeFileThreshold(settings.LargeFileThresholdMegabytes);
        settings.SidePanelWidth = Math.Clamp(
            Math.Round(settings.SidePanelWidth),
            AppSettingsDefaults.MinimumSidePanelWidth,
            AppSettingsDefaults.MaximumSidePanelWidth);

        // 履歴は空・重複（大文字小文字を区別しない）を除き、新しい側から上限まで残す。
        settings.RecentFiles = (settings.RecentFiles ?? [])
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(AppSettingsDefaults.MaximumRecentFiles)
            .ToList();

        // 覚えたカーソル位置は古いものから捨てる（settings.json が青天井に太らないように）。
        settings.CaretPositions ??= [];
        if (settings.CaretPositions.Count > AppSettingsDefaults.MaximumCaretPositions)
        {
            // Dictionary は Remove した空きスロットを次の Add で再利用するため、その場で
            // 先頭を消すと、次に覚えた（最新の）位置が列挙の先頭へ入り、次回の上限処理で
            // 真っ先に捨てられてしまう。残す分だけで作り直し、追加順を保つ。
            var excess = settings.CaretPositions.Count - AppSettingsDefaults.MaximumCaretPositions;
            settings.CaretPositions = new Dictionary<string, int>(
                settings.CaretPositions.Skip(excess),
                settings.CaretPositions.Comparer);
        }

        if (string.IsNullOrWhiteSpace(settings.UiFontFamily)
            || string.Equals(
                settings.UiFontFamily,
                AppSettingsDefaults.LegacyUiFontFamily,
                StringComparison.OrdinalIgnoreCase))
        {
            settings.UiFontFamily = AppSettingsDefaults.UiFontFamily;
        }

        if (settings.SettingsRevision < AppSettingsDefaults.CurrentRevision)
        {
            // 旧既定の IBM Plex Sans JP は日本語の字形が欧文寄りだったため、OS の日本語 UI フォントへ替える。
            // 版を残すので、あとから利用者が選び直した値は次回以降も保たれる。
            if (string.Equals(settings.UiFontFamily, AppFontFamilies.IbmPlexSansJpName, StringComparison.OrdinalIgnoreCase))
            {
                settings.UiFontFamily = AppSettingsDefaults.UiFontFamily;
            }

            settings.SettingsRevision = AppSettingsDefaults.CurrentRevision;
        }

        if (string.IsNullOrWhiteSpace(settings.FontFamily)
            || string.Equals(
                settings.FontFamily,
                AppSettingsDefaults.LegacyEditorFontFamily,
                StringComparison.OrdinalIgnoreCase))
        {
            settings.FontFamily = AppSettingsDefaults.FontFamily;
        }

        if (!AppSettingsDefaults.ThemeModes.Contains(settings.ThemeMode, StringComparer.Ordinal))
        {
            settings.ThemeMode = AppSettingsDefaults.ThemeMode;
        }

        return settings;
    }
}
