using System.Text.Json;
using System.Text.Json.Serialization;

namespace Fumilume.Services;

public sealed class AppSettings
{
    public bool ShowLineNumbers { get; set; } = true;

    public bool WordWrap { get; set; }

    public bool InheritWordWrapIndentation { get; set; } = true;

    public bool HighlightCurrentLine { get; set; } = true;

    public bool EnableSyntaxHighlighting { get; set; } = true;

    public bool ShowColumnRuler { get; set; }

    public int ColumnRulerPosition { get; set; } = AppSettingsDefaults.ColumnRulerPosition;

    public double LineHeightFactor { get; set; } = AppSettingsDefaults.LineHeightFactor;

    public bool ShowSpaces { get; set; }

    public bool ShowFullWidthSpaces { get; set; } = true;

    public bool ShowTabs { get; set; }

    public bool ShowEndOfLine { get; set; }

    public bool ShowControlCharacters { get; set; } = true;

    public string UiFontFamily { get; set; } = AppSettingsDefaults.UiFontFamily;

    public double UiFontSize { get; set; } = AppSettingsDefaults.UiFontSize;

    public int SettingsRevision { get; set; }

    public string FontFamily { get; set; } = AppSettingsDefaults.FontFamily;

    public double FontSize { get; set; } = AppSettingsDefaults.FontSize;

    public int IndentationSize { get; set; } = AppSettingsDefaults.IndentationSize;

    public bool ConvertTabsToSpaces { get; set; }

    public bool AcceptsTab { get; set; } = true;

    public bool EnableRectangularSelection { get; set; } = true;

    public bool EnableVirtualSpace { get; set; }

    public bool EnableTextDragDrop { get; set; } = true;

    public bool CutCopyWholeLine { get; set; } = true;

    public bool AllowScrollBelowDocument { get; set; } = true;

    public bool AllowToggleOverstrikeMode { get; set; } = true;

    public bool HideCursorWhileTyping { get; set; } = true;

    public bool EnableHyperlinks { get; set; } = true;

    public bool SearchMatchCase { get; set; }

    public bool SearchUseRegex { get; set; }

    public bool SearchUseCaretWord { get; set; } = true;

    public string GrepPattern { get; set; } = string.Empty;

    public string GrepFolder { get; set; } = string.Empty;

    public string GrepFileMask { get; set; } = AppSettingsDefaults.GrepFileMask;

    public bool GrepIncludeSubfolders { get; set; } = true;

    public string SidePanel { get; set; } = "Explorer";

    public bool SidePanelOpen { get; set; } = true;

    public double SidePanelWidth { get; set; } = AppSettingsDefaults.SidePanelWidth;

    public bool RestoreCaretPosition { get; set; } = true;

    public bool WarnOnLargeFile { get; set; } = true;

    public int LargeFileThresholdMegabytes { get; set; } = AppSettingsDefaults.LargeFileThresholdMegabytes;

    public bool CreateBackupOnSave { get; set; }

    public bool ConfirmOnExit { get; set; }

    public bool RestoreSession { get; set; } = true;

    public Dictionary<string, int> CaretPositions { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    internal void RememberCaretPosition(string path, int offset)
        => CaretPositions = BuildCaretPositions(CaretPositions.Append(new(path, offset)));

    internal bool TryGetCaretPosition(string path, out int offset)
    {
        foreach (var (key, value) in CaretPositions.Reverse())
        {
            if (string.Equals(key, path, StringComparison.OrdinalIgnoreCase))
            {
                offset = value;
                return true;
            }
        }

        offset = 0;
        return false;
    }

    internal static Dictionary<string, int> BuildCaretPositions(IEnumerable<KeyValuePair<string, int>> entries)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var newestFirst = entries.Reverse().Where(entry => seen.Add(entry.Key)).ToList();
        newestFirst.Reverse();
        return new Dictionary<string, int>(newestFirst, StringComparer.OrdinalIgnoreCase);
    }

    public List<string> RecentFiles { get; set; } = [];

    public string ThemeMode { get; set; } = AppSettingsDefaults.ThemeMode;

    public bool UseAcrylic { get; set; } = true;

    public bool RememberWindowBounds { get; set; } = true;

    public double WindowWidth { get; set; }

    public double WindowHeight { get; set; }

    public int WindowX { get; set; } = int.MinValue;

    public int WindowY { get; set; } = int.MinValue;

    public bool WindowMaximized { get; set; }

    public bool CheckUpdatesOnStartup { get; set; } = true;
}

internal static class AppSettingsDefaults
{
    public const string LegacyUiFontFamily = "Inter";
    public const string LegacyEditorFontFamily = "'Cascadia Mono', Consolas, monospace";
    public static string UiFontFamily { get; } = AppFontFamilies.SystemJapaneseUiName;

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
    public const int MaximumLargeFileThresholdMegabytes = 2047;

    public const double MinimumSidePanelWidth = 120;
    public const double MaximumSidePanelWidth = 480;

    public const int MaximumCaretPositions = 200;

    public const int MaximumRecentFiles = 30;

    public static readonly string[] ThemeModes = ["System", "Light", "Dark"];

    public static double NormalizeFontSize(double value) => Math.Clamp(value, MinimumFontSize, MaximumFontSize);

    public static int NormalizeIndentationSize(int value) => Math.Clamp(value, MinimumIndentationSize, MaximumIndentationSize);

    public static int NormalizeColumnRulerPosition(int value) => Math.Clamp(value, MinimumColumnRulerPosition, MaximumColumnRulerPosition);

    public static double NormalizeLineHeightFactor(double value) => Math.Clamp(value, MinimumLineHeightFactor, MaximumLineHeightFactor);

    public static int NormalizeLargeFileThreshold(int value) => Math.Clamp(value, MinimumLargeFileThresholdMegabytes, MaximumLargeFileThresholdMegabytes);
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(AppSettings))]
internal sealed partial class SettingsJsonContext : JsonSerializerContext;

public static class SettingsService
{
    private static string SettingsPath => Path.Combine(AppStoragePaths.Directory, "settings.json");

    private static string BackupPath => SettingsPath + ".bak";

    public static AppSettings Load()
    {
        if (TryRead(SettingsPath, out var settings))
        {
            return settings;
        }

        return TryRead(BackupPath, out var backup) ? backup : new AppSettings();
    }

    public static void Save(AppSettings settings)
    {
        try
        {
            var json = JsonSerializer.Serialize(Normalize(settings), SettingsJsonContext.Default.AppSettings);
            AtomicFile.WriteAllText(SettingsPath, json, BackupPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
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
            AppLogger.For("Fumilume.SettingsService").Warn($"設定ファイルを読み込めませんでした: {path}", ex);
        }

        settings = new AppSettings();
        return false;
    }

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

        settings.RecentFiles = (settings.RecentFiles ?? [])
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(AppSettingsDefaults.MaximumRecentFiles)
            .ToList();

        settings.CaretPositions ??= new(StringComparer.OrdinalIgnoreCase);
        var excess = settings.CaretPositions.Count - AppSettingsDefaults.MaximumCaretPositions;
        if (excess > 0 || !ReferenceEquals(settings.CaretPositions.Comparer, StringComparer.OrdinalIgnoreCase))
        {
            settings.CaretPositions = AppSettings.BuildCaretPositions(
                settings.CaretPositions.Skip(Math.Max(0, excess)));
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
