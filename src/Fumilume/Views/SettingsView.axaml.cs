using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Fumilume.Services;

namespace Fumilume.Views;

public sealed partial class SettingsView : UserControl
{
    private readonly List<TabIndexEntry> _searchIndex = [];

    public SettingsView()
    {
        var systemFonts = FontManager.Current.SystemFonts.Where(IsUsableFontFamily).ToArray();
        FontFamilies =
        [
            .. systemFonts
                .Append(AppFontFamilies.BundledUiFont)
                .GroupBy(font => font.Name, StringComparer.OrdinalIgnoreCase)
                .Select(group => group.First())
                .OrderBy(font => font.Name, StringComparer.CurrentCultureIgnoreCase),
        ];
        EditorFontFamilies =
        [
            .. systemFonts
                .Where(IsMonospaced)
                .Append(AppFontFamilies.BundledEditorFont)
                .GroupBy(font => font.Name, StringComparer.OrdinalIgnoreCase)
                .Select(group => group.First())
                .OrderBy(font => font.Name, StringComparer.CurrentCultureIgnoreCase),
        ];
        InitializeComponent();
        if (OperatingSystem.IsMacOS())
        {
            if (this.FindControl<TextBlock>("SearchShortcutHint") is { } searchShortcutHint)
            {
                searchShortcutHint.Text =
                    "ここで決めた条件は、検索 (⌘F) や置換 (⌘H) を開くたびに適用されます。開いたあとで個別に変えることもできます。";
            }

            if (this.FindControl<TextBlock>("FileSettingsSubtitle") is { } fileSettingsSubtitle)
            {
                fileSettingsSubtitle.Text = "開くとき・保存するときの振る舞いを決めます";
            }

            if (this.FindControl<TextBlock>("SettingsStoragePath") is { } settingsStoragePath)
            {
                settingsStoragePath.Text = "設定は ~/Library/Application Support/Fumilume/settings.json に保存されます。";
            }
        }

        BuildSearchIndex();
    }

    public IReadOnlyList<FontFamily> FontFamilies { get; }

    public IReadOnlyList<FontFamily> EditorFontFamilies { get; }

    internal static bool IsUsableFontFamily(FontFamily fontFamily)
    {
        try
        {
            if (FontManager.Current.SystemFonts.TryGetGlyphTypeface(fontFamily.Name,
                    FontStyle.Normal, FontWeight.Normal, FontStretch.Normal, out _))
            {
                return true;
            }

            AppLogger.For<SettingsView>().Warn($"Avalonia で書体を取得できないフォントを候補から除外しました: {fontFamily.Name}");
            return false;
        }
        catch (FormatException ex)
        {
            AppLogger.For<SettingsView>().Warn($"Avalonia で解決できないフォントを候補から除外しました: {fontFamily.Name}", ex);
            return false;
        }
    }

    internal static bool IsMonospaced(FontFamily fontFamily)
        => FontManager.Current.TryGetGlyphTypeface(new Typeface(fontFamily), out var glyphTypeface)
           && glyphTypeface.Metrics.IsFixedPitch;

    internal int ApplySearch(string? query)
    {
        var trimmed = query?.Trim() ?? string.Empty;
        var tabs = this.FindControl<TabControl>("SettingsTabs");
        if (tabs is null)
        {
            return 0;
        }

        var matches = 0;
        TabItem? firstVisible = null;
        foreach (var entry in _searchIndex)
        {
            var visibleCards = 0;
            foreach (var card in entry.Cards)
            {
                var visible = card.Control.Parent is not Control { IsVisible: false }
                    && (trimmed.Length == 0
                        || card.Text.Contains(trimmed, StringComparison.CurrentCultureIgnoreCase));
                card.Control.IsVisible = visible;
                if (visible)
                {
                    visibleCards++;
                }
            }

            matches += visibleCards;
            entry.Tab.IsVisible = trimmed.Length == 0 || visibleCards > 0;
            firstVisible ??= entry.Tab.IsVisible ? entry.Tab : null;
        }

        if (tabs.SelectedItem is TabItem { IsVisible: false } && firstVisible is not null)
        {
            tabs.SelectedItem = firstVisible;
        }

        UpdateSearchStatus(trimmed, matches);
        return matches;
    }

    private void InitializeComponent() => AvaloniaXamlLoader.Load(this);

    private void BuildSearchIndex()
    {
        var tabs = this.FindControl<TabControl>("SettingsTabs");
        if (tabs is null)
        {
            return;
        }

        foreach (var tab in tabs.Items.OfType<TabItem>())
        {
            _searchIndex.Add(new TabIndexEntry(
                tab,
                [.. SettingsSearch.FindCards(tab.Content)
                    .Select(card => new CardIndexEntry(card, SettingsSearch.CollectText(card)))]));
        }
    }

    private void UpdateSearchStatus(string query, int matches)
    {
        if (this.FindControl<TextBlock>("SettingsSearchSummary") is { } summary)
        {
            summary.IsVisible = query.Length > 0;
            summary.Text = $"{matches:N0} 件";
        }

        if (this.FindControl<TextBlock>("SettingsNoMatch") is { } empty)
        {
            empty.IsVisible = query.Length > 0 && matches == 0;
        }

        if (this.FindControl<TabControl>("SettingsTabs") is { } tabs)
        {
            tabs.IsVisible = query.Length == 0 || matches > 0;
        }
    }

    private void SettingsSearch_TextChanged(object? sender, TextChangedEventArgs args)
        => ApplySearch((sender as TextBox)?.Text);

    private void SettingsSearch_KeyDown(object? sender, KeyEventArgs args)
    {
        if (args.Key is Key.Escape && sender is TextBox box && box.Text is { Length: > 0 })
        {
            box.Text = string.Empty;
            args.Handled = true;
        }
    }

    private sealed record TabIndexEntry(TabItem Tab, IReadOnlyList<CardIndexEntry> Cards);

    private sealed record CardIndexEntry(Control Control, string Text);
}
