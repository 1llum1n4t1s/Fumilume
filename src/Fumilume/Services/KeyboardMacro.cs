using System.Text.Json;
using System.Text.Json.Serialization;

namespace Fumilume.Services;

public enum MacroStepKind
{
    Command,

    InsertText,

    MoveCaret,

    DeleteBack,

    DeleteForward,

    FindNext,

    InsertNewLine,

    InsertTab,

    Indent,

    Unindent,

    SelectAll,

    DeleteLine,

    ToggleOverstrike,

    FindPrevious,

    FindAsTyped,
}

public enum MacroMotion
{
    CharacterLeft,
    CharacterRight,
    WordLeft,
    WordRight,
    LineUp,
    LineDown,
    LineStart,
    LineEnd,
    DocumentStart,
    DocumentEnd,
}

public sealed class MacroStep
{
    public MacroStepKind Kind { get; set; }

    public EditorCommandId Command { get; set; }

    public string Text { get; set; } = string.Empty;

    public MacroMotion Motion { get; set; }

    public bool ExtendSelection { get; set; }

    public bool MatchCase { get; set; }

    public bool UseRegex { get; set; }

    public bool WholeWords { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<int>? Commits { get; set; }
}

public sealed class KeyboardMacro
{
    public string Name { get; set; } = string.Empty;

    public List<MacroStep> Steps { get; set; } = [];

    [JsonIgnore]
    public string Summary => $"{Steps.Count:N0} 手";
}

public sealed class MacroLibrary
{
    public List<KeyboardMacro> Macros { get; set; } = [];
}

[JsonSourceGenerationOptions(WriteIndented = true, UseStringEnumConverter = true)]
[JsonSerializable(typeof(MacroLibrary))]
internal sealed partial class MacroJsonContext : JsonSerializerContext;

public static class MacroStore
{
    public const int MaximumMacros = 20;

    public const int MaximumSteps = 5000;

    private static string LibraryPath => Path.Combine(AppStoragePaths.Directory, "macros.json");

    private static string BackupPath => LibraryPath + ".bak";

    private static string? _unreadablePath;

    public static MacroLibrary Load()
    {
        var path = LibraryPath;
        if (!File.Exists(path))
        {
            return (File.Exists(BackupPath) ? TryRead(BackupPath) : null) ?? new MacroLibrary();
        }

        if (TryRead(path) is { } library)
        {
            return library;
        }

        _unreadablePath = path;
        return (File.Exists(BackupPath) ? TryRead(BackupPath) : null) ?? new MacroLibrary();
    }

    private static MacroLibrary? TryRead(string path)
    {
        try
        {
            var parsed = JsonSerializer.Deserialize(
                File.ReadAllText(path),
                MacroJsonContext.Default.MacroLibrary);

            if (parsed?.Macros is null || parsed.Macros.Any(macro => macro is null))
            {
                throw new JsonException("マクロに不正な一覧があります。");
            }

            parsed.Macros = [.. parsed.Macros
                .Where(macro => !string.IsNullOrWhiteSpace(macro.Name))
                .Take(MaximumMacros)];

            if (parsed.Macros.Any(macro => macro.Steps is null || macro.Steps.Any(step => !IsValid(step))))
            {
                throw new JsonException("マクロに不正な手順があります。");
            }
            return parsed;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            AppLogger.For("Fumilume.MacroStore").Warn($"マクロを読み込めませんでした: {path}", ex);
            return null;
        }
    }

    private static bool IsValid(MacroStep? step)
        => step is not null
            && Enum.IsDefined(step.Kind)
            && Enum.IsDefined(step.Motion)
            && (step.Kind != MacroStepKind.Command || Enum.IsDefined(step.Command))
            && (step.Kind != MacroStepKind.InsertText
                || step.Text is not null
                    && (step.Commits is null
                        || step.Commits.All(length => length > 0) && step.Commits.Sum(length => (long)length) == step.Text.Length));

    private static void PreserveUnreadable(string path)
    {
        var preserved = path + ".broken";
        for (var number = 2; File.Exists(preserved) || Directory.Exists(preserved); number++)
        {
            preserved = $"{path}.broken{number}";
        }

        File.Copy(path, preserved, overwrite: false);
    }

    public static bool Save(MacroLibrary library)
    {
        try
        {
            var json = JsonSerializer.Serialize(library, MacroJsonContext.Default.MacroLibrary);
            var path = LibraryPath;
            var unreadable = File.Exists(path) && (_unreadablePath == path || TryRead(path) is null);
            if (unreadable)
            {
                PreserveUnreadable(path);
            }

            if (File.Exists(BackupPath) && TryRead(BackupPath) is null)
            {
                PreserveUnreadable(BackupPath);
            }

            AtomicFile.WriteAllText(path, json, unreadable ? null : BackupPath);
            _unreadablePath = null;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            AppLogger.For("Fumilume.MacroStore").Warn("マクロを保存できませんでした。", ex);
            return false;
        }
    }
}
