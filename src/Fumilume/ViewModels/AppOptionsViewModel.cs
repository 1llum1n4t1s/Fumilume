using Avalonia;
using CommunityToolkit.Mvvm.ComponentModel;
using Fumilume.Services;

namespace Fumilume.ViewModels;

/// <summary>
/// 設定タブとエディタ本体が共有するオプション。<see cref="AppSettings"/> をそのまま包み、
/// 変更のたびに settings.json へ書き戻す。
///
/// オプションを <see cref="MainWindowViewModel"/> ではなくこの型に置くのは、設定タブ
/// （<see cref="SettingsTabViewModel"/>）とメイン画面の双方から同じ実体を参照させるため。
/// どちらか一方に置くと、もう一方が親を辿るバインディングになって参照方向が二重になる。
/// </summary>
public sealed class AppOptionsViewModel : ObservableObject
{
    private readonly AppSettings _settings;

    public AppOptionsViewModel(AppSettings settings) => _settings = settings;

    /// <summary>永続化される実体。ウィンドウ位置のようにビューが直接書き込む値もここから触る。</summary>
    public AppSettings Settings => _settings;

    // ===== 表示 =====

    public bool ShowLineNumbers
    {
        get => _settings.ShowLineNumbers;
        set => SetOption(_settings.ShowLineNumbers, value, v => _settings.ShowLineNumbers = v);
    }

    public bool WordWrap
    {
        get => _settings.WordWrap;
        set => SetOption(_settings.WordWrap, value, v => _settings.WordWrap = v);
    }

    public bool InheritWordWrapIndentation
    {
        get => _settings.InheritWordWrapIndentation;
        set => SetOption(_settings.InheritWordWrapIndentation, value, v => _settings.InheritWordWrapIndentation = v);
    }

    public bool HighlightCurrentLine
    {
        get => _settings.HighlightCurrentLine;
        set => SetOption(_settings.HighlightCurrentLine, value, v => _settings.HighlightCurrentLine = v);
    }

    /// <summary>拡張子に応じた構文の色分け。</summary>
    public bool EnableSyntaxHighlighting
    {
        get => _settings.EnableSyntaxHighlighting;
        set => SetOption(_settings.EnableSyntaxHighlighting, value, v => _settings.EnableSyntaxHighlighting = v);
    }

    public bool ShowColumnRuler
    {
        get => _settings.ShowColumnRuler;
        set => SetOption(_settings.ShowColumnRuler, value, v => _settings.ShowColumnRuler = v);
    }

    public int ColumnRulerPosition
    {
        get => _settings.ColumnRulerPosition;
        set => SetOption(
            _settings.ColumnRulerPosition,
            AppSettingsDefaults.NormalizeColumnRulerPosition(value),
            v => _settings.ColumnRulerPosition = v);
    }

    public double LineHeightFactor
    {
        get => _settings.LineHeightFactor;
        set => SetOption(
            _settings.LineHeightFactor,
            AppSettingsDefaults.NormalizeLineHeightFactor(value),
            v => _settings.LineHeightFactor = v);
    }

    // ===== 記号の表示 =====

    public bool ShowSpaces
    {
        get => _settings.ShowSpaces;
        set => SetOption(_settings.ShowSpaces, value, v => _settings.ShowSpaces = v);
    }

    public bool ShowFullWidthSpaces
    {
        get => _settings.ShowFullWidthSpaces;
        set => SetOption(_settings.ShowFullWidthSpaces, value, v => _settings.ShowFullWidthSpaces = v);
    }

    public bool ShowTabs
    {
        get => _settings.ShowTabs;
        set => SetOption(_settings.ShowTabs, value, v => _settings.ShowTabs = v);
    }

    public bool ShowEndOfLine
    {
        get => _settings.ShowEndOfLine;
        set => SetOption(_settings.ShowEndOfLine, value, v => _settings.ShowEndOfLine = v);
    }

    public bool ShowControlCharacters
    {
        get => _settings.ShowControlCharacters;
        set => SetOption(_settings.ShowControlCharacters, value, v => _settings.ShowControlCharacters = v);
    }

    // ===== フォント =====

    public string UiFontFamily
    {
        get => _settings.UiFontFamily;
        set
        {
            var normalized = string.IsNullOrWhiteSpace(value)
                ? AppSettingsDefaults.UiFontFamily
                : value.Trim();
            SetOption(_settings.UiFontFamily, normalized, v => _settings.UiFontFamily = v);
        }
    }

    public double UiFontSize
    {
        get => _settings.UiFontSize;
        set => SetOption(
            _settings.UiFontSize,
            AppSettingsDefaults.NormalizeFontSize(value),
            v => _settings.UiFontSize = v);
    }

    public string EditorFontFamily
    {
        get => _settings.FontFamily;
        set
        {
            var normalized = string.IsNullOrWhiteSpace(value)
                ? AppSettingsDefaults.FontFamily
                : value.Trim();
            SetOption(_settings.FontFamily, normalized, v => _settings.FontFamily = v);
        }
    }

    public double EditorFontSize
    {
        get => _settings.FontSize;
        set => SetOption(
            _settings.FontSize,
            AppSettingsDefaults.NormalizeFontSize(value),
            v => _settings.FontSize = v);
    }

    // ===== 編集 =====

    public int IndentationSize
    {
        get => _settings.IndentationSize;
        set => SetOption(
            _settings.IndentationSize,
            AppSettingsDefaults.NormalizeIndentationSize(value),
            v => _settings.IndentationSize = v);
    }

    public bool ConvertTabsToSpaces
    {
        get => _settings.ConvertTabsToSpaces;
        set => SetOption(_settings.ConvertTabsToSpaces, value, v => _settings.ConvertTabsToSpaces = v);
    }

    public bool AcceptsTab
    {
        get => _settings.AcceptsTab;
        set => SetOption(_settings.AcceptsTab, value, v => _settings.AcceptsTab = v);
    }

    public bool EnableRectangularSelection
    {
        get => _settings.EnableRectangularSelection;
        set => SetOption(_settings.EnableRectangularSelection, value, v => _settings.EnableRectangularSelection = v);
    }

    public bool EnableVirtualSpace
    {
        get => _settings.EnableVirtualSpace;
        set => SetOption(_settings.EnableVirtualSpace, value, v => _settings.EnableVirtualSpace = v);
    }

    public bool EnableTextDragDrop
    {
        get => _settings.EnableTextDragDrop;
        set => SetOption(_settings.EnableTextDragDrop, value, v => _settings.EnableTextDragDrop = v);
    }

    public bool CutCopyWholeLine
    {
        get => _settings.CutCopyWholeLine;
        set => SetOption(_settings.CutCopyWholeLine, value, v => _settings.CutCopyWholeLine = v);
    }

    public bool AllowScrollBelowDocument
    {
        get => _settings.AllowScrollBelowDocument;
        set => SetOption(_settings.AllowScrollBelowDocument, value, v => _settings.AllowScrollBelowDocument = v);
    }

    public bool AllowToggleOverstrikeMode
    {
        get => _settings.AllowToggleOverstrikeMode;
        set => SetOption(_settings.AllowToggleOverstrikeMode, value, v => _settings.AllowToggleOverstrikeMode = v);
    }

    public bool HideCursorWhileTyping
    {
        get => _settings.HideCursorWhileTyping;
        set => SetOption(_settings.HideCursorWhileTyping, value, v => _settings.HideCursorWhileTyping = v);
    }

    public bool EnableHyperlinks
    {
        get => _settings.EnableHyperlinks;
        set => SetOption(_settings.EnableHyperlinks, value, v => _settings.EnableHyperlinks = v);
    }

    // ===== 検索 =====

    public bool SearchMatchCase
    {
        get => _settings.SearchMatchCase;
        set => SetOption(_settings.SearchMatchCase, value, v => _settings.SearchMatchCase = v);
    }

    public bool SearchUseRegex
    {
        get => _settings.SearchUseRegex;
        set => SetOption(_settings.SearchUseRegex, value, v => _settings.SearchUseRegex = v);
    }

    public bool SearchUseCaretWord
    {
        get => _settings.SearchUseCaretWord;
        set => SetOption(_settings.SearchUseCaretWord, value, v => _settings.SearchUseCaretWord = v);
    }

    // ===== ファイル =====

    public bool RestoreCaretPosition
    {
        get => _settings.RestoreCaretPosition;
        set => SetOption(_settings.RestoreCaretPosition, value, v => _settings.RestoreCaretPosition = v);
    }

    public bool WarnOnLargeFile
    {
        get => _settings.WarnOnLargeFile;
        set => SetOption(_settings.WarnOnLargeFile, value, v => _settings.WarnOnLargeFile = v);
    }

    public int LargeFileThresholdMegabytes
    {
        get => _settings.LargeFileThresholdMegabytes;
        set => SetOption(
            _settings.LargeFileThresholdMegabytes,
            AppSettingsDefaults.NormalizeLargeFileThreshold(value),
            v => _settings.LargeFileThresholdMegabytes = v);
    }

    public bool CreateBackupOnSave
    {
        get => _settings.CreateBackupOnSave;
        set => SetOption(_settings.CreateBackupOnSave, value, v => _settings.CreateBackupOnSave = v);
    }

    public bool ConfirmOnExit
    {
        get => _settings.ConfirmOnExit;
        set => SetOption(_settings.ConfirmOnExit, value, v => _settings.ConfirmOnExit = v);
    }

    /// <summary>終了時のタブを次回起動時に復元する。ON の間は未保存でも確認せずに閉じられる。</summary>
    public bool RestoreSession
    {
        get => _settings.RestoreSession;
        set => SetOption(_settings.RestoreSession, value, v => _settings.RestoreSession = v);
    }

    // ===== 外観 =====

    /// <summary>"System" / "Light" / "Dark"。設定タブの ComboBox が Tag 経由でこの文字列を渡す。</summary>
    public string ThemeMode
    {
        get => _settings.ThemeMode;
        set
        {
            if (!AppSettingsDefaults.ThemeModes.Contains(value, StringComparer.Ordinal))
            {
                return;
            }

            if (SetOption(_settings.ThemeMode, value, v => _settings.ThemeMode = v)
                && Application.Current is { } app)
            {
                ThemeService.ApplyThemeMode(app, value);
            }
        }
    }

    public bool UseAcrylic
    {
        get => _settings.UseAcrylic;
        set => SetOption(_settings.UseAcrylic, value, v => _settings.UseAcrylic = v);
    }

    // ===== ウィンドウ / 更新 =====

    public bool RememberWindowBounds
    {
        get => _settings.RememberWindowBounds;
        set => SetOption(_settings.RememberWindowBounds, value, v => _settings.RememberWindowBounds = v);
    }

    public bool CheckUpdatesOnStartup
    {
        get => _settings.CheckUpdatesOnStartup;
        set => SetOption(_settings.CheckUpdatesOnStartup, value, v => _settings.CheckUpdatesOnStartup = v);
    }

    /// <summary>次に検索を開くときの初期値として、使った条件を覚える。</summary>
    public void RememberGrepQuery(GrepQuery query)
    {
        _settings.GrepPattern = query.Pattern;
        _settings.GrepFolder = query.Folder;
        _settings.GrepFileMask = query.FileMask;
        _settings.GrepIncludeSubfolders = query.IncludeSubfolders;

        // 大文字小文字と正規表現は 1 ファイル内の検索と同じ設定を使う（別々に覚えると食い違う）。
        // 保存は最後に 1 回だけ行う（設定 1 件ごとの保存は fsync を伴う）。
        SetOption(_settings.SearchMatchCase, query.MatchCase, v => _settings.SearchMatchCase = v,
            persist: false, propertyName: nameof(SearchMatchCase));
        SetOption(_settings.SearchUseRegex, query.UseRegex, v => _settings.SearchUseRegex = v,
            persist: false, propertyName: nameof(SearchUseRegex));
        Persist();
    }

    // ===== 左サイドのパネル =====

    /// <summary>前回開いていた左パネル。設定タブには出さず、操作した結果だけを覚える。</summary>
    public SidePanelKind SidePanel
        => Enum.TryParse<SidePanelKind>(_settings.SidePanel, out var kind)
            && Enum.GetNames<SidePanelKind>().Contains(_settings.SidePanel)
            ? kind
            : SidePanelKind.Explorer;

    public void RememberSidePanel(SidePanelKind kind)
    {
        var name = kind.ToString();
        if (string.Equals(_settings.SidePanel, name, StringComparison.Ordinal))
        {
            return;
        }

        _settings.SidePanel = name;
        Persist();
    }

    /// <summary>左パネルを開いているか。旧設定（項目なし）は開いている扱い。</summary>
    public bool SidePanelOpen => _settings.SidePanelOpen;

    public void RememberSidePanelOpen(bool open)
    {
        if (_settings.SidePanelOpen == open)
        {
            return;
        }

        _settings.SidePanelOpen = open;
        Persist();
    }

    /// <summary>ビュー側（ウィンドウ位置の保存など）が設定を直接書き換えたあとの保存経路。</summary>
    public void Persist() => SettingsService.Save(_settings);

    private bool SetOption<T>(
        T current,
        T value,
        Action<T> assign,
        bool persist = true,
        [System.Runtime.CompilerServices.CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(current, value))
        {
            return false;
        }

        assign(value);
        OnPropertyChanged(propertyName);
        if (persist)
        {
            Persist();
        }

        return true;
    }

}
