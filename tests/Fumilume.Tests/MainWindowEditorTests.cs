using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.TextInput;
using Avalonia.Input.Platform;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using AvaloniaEdit.Indentation.CSharp;
using AvaloniaEdit.Search;
using Fumilume.Models;
using Fumilume.Services;
using Fumilume.ViewModels;
using Fumilume.Views;
using static Fumilume.Tests.MainWindowTestKit;

namespace Fumilume.Tests;

/// <summary>
/// エディタ本体（設定の反映・フォント・テーマ色・右クリックメニュー・改行時のインデント・括弧・整形・選択）。
/// </summary>
[Collection(HeadlessAppCollection.Name)]
public sealed class MainWindowEditorTests(HeadlessAppFixture fixture)
{
    [Fact]
    public void EditorOptionsFollowTheSettings() => fixture.Run(() =>
    {
        using var scope = new WindowScope();
        var editor = scope.Window.FindControl<TextEditor>("Editor");
        Assert.NotNull(editor);

        scope.ViewModel.Options.ShowLineNumbers = false;
        scope.ViewModel.Options.WordWrap = true;
        scope.ViewModel.Options.UiFontFamily = "Arial";
        scope.ViewModel.Options.UiFontSize = 17;
        scope.ViewModel.Options.EditorFontSize = 20;
        scope.ViewModel.Options.EditorFontFamily = "'Cascadia Code', Consolas, monospace";
        scope.ViewModel.Options.IndentationSize = 8;
        Dispatcher.UIThread.RunJobs();

        Assert.False(editor.ShowLineNumbers);
        Assert.True(editor.WordWrap);
        Assert.Contains("Arial", scope.Window.FontFamily.ToString(), StringComparison.Ordinal);
        Assert.Equal(17, scope.Window.FontSize);
        Assert.Equal(20, editor.FontSize);
        Assert.Contains("Cascadia Code", editor.FontFamily.ToString(), StringComparison.Ordinal);
        Assert.Equal(8, editor.Options.IndentationSize);
    });

    [Fact]
    public void FontPickersPreviewEachInstalledFont() => fixture.Run(() =>
    {
        using var scope = new WindowScope();
        scope.ViewModel.OpenSettingsCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();

        var settings = scope.Window.GetVisualDescendants().OfType<SettingsView>().Single();
        var uiPicker = settings.FindControl<ComboBox>("UiFontFamilyPicker");
        var editorPicker = settings.FindControl<ComboBox>("EditorFontFamilyPicker");
        Assert.NotNull(uiPicker);
        Assert.NotNull(editorPicker);
        Assert.True(uiPicker.IsEditable);
        Assert.True(editorPicker.IsEditable);

        // 一覧のフォントはすべて Avalonia で書体を解決できる。
        Assert.All(settings.FontFamilies, fontFamily =>
            Assert.True(FontManager.Current.TryGetGlyphTypeface(new Typeface(fontFamily), out _),
                $"書体を解決できないフォントが候補に含まれています: 「{fontFamily.Name}」"));
        // 「Eras  ITC」のような連続空白を含む実在名は、Avalonia 12.1.4 以前では正規化で
        // FormatException になり、描画できても候補から外れていた。12.1.5 の Typeface.Normalize
        // 修正（AvaloniaUI/Avalonia#22487）以降は名前を加工せずに照会できる。そのフォントが
        // 入っているかは環境次第なので、照会が例外にならないことだけを確かめ、依存を戻して
        // 実在フォントが黙って消える退行を検出する。
        Assert.Null(Record.Exception(() => FontManager.Current.SystemFonts.TryGetGlyphTypeface(
            "Eras  ITC", FontStyle.Normal, FontWeight.Normal, FontStretch.Normal, out _)));

        var font = Assert.IsType<FontFamily>(uiPicker.ItemsSource!.Cast<object>().First());
        var preview = Assert.IsType<TextBlock>(uiPicker.ItemTemplate!.Build(font));
        preview.DataContext = font;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(font.Name, preview.Text);
        Assert.Equal(font, preview.FontFamily);

        var editorFonts = editorPicker.ItemsSource!.Cast<FontFamily>().ToArray();
        Assert.NotEmpty(editorFonts);
        Assert.NotSame(uiPicker.ItemsSource, editorPicker.ItemsSource);
        Assert.All(editorFonts, fontFamily => Assert.True(SettingsView.IsMonospaced(fontFamily)));

        uiPicker.Text = "Arial";
        editorPicker.Text = "Consolas";
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("Arial", scope.ViewModel.Options.UiFontFamily);
        Assert.Equal("Consolas", scope.ViewModel.Options.EditorFontFamily);

        if (Environment.GetEnvironmentVariable("FUMILUME_E2E_ARTIFACTS") is { Length: > 0 } artifacts)
        {
            Directory.CreateDirectory(artifacts);
            File.WriteAllText(Path.Combine(artifacts, "settings-font-pickers.json"),
                System.Text.Json.JsonSerializer.Serialize(new
                {
                    UiFontCount = settings.FontFamilies.Count,
                    EditorFontCount = editorFonts.Length,
                    ExcludedSystemFonts = FontManager.Current.SystemFonts
                        .Where(fontFamily => !settings.FontFamilies.Contains(fontFamily))
                        .Select(fontFamily => fontFamily.Name).ToArray(),
                    AllCandidatesResolve = true,
                    TypedUiFont = scope.ViewModel.Options.UiFontFamily,
                    TypedEditorFont = scope.ViewModel.Options.EditorFontFamily,
                }, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
            if (HeadlessAppFixture.UsesSkia)
            {
                scope.Window.UpdateLayout();
                uiPicker.BringIntoView();
                Dispatcher.UIThread.RunJobs();
                scope.Window.UpdateLayout();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick(3);
                Dispatcher.UIThread.RunJobs();
                using var frame = scope.Window.CaptureRenderedFrame();
                Assert.NotNull(frame);
                frame.Save(Path.Combine(artifacts, "settings-font-pickers.png"),
                    Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
            }
        }
    });

    [Fact]
    public void CurrentLineHighlightUsesABlueThemeColor() => fixture.Run(() =>
    {
        using var scope = new WindowScope();
        var editor = scope.Window.FindControl<TextEditor>("Editor");
        Assert.NotNull(editor);

        foreach (var theme in new[] { ThemeVariant.Light, ThemeVariant.Dark, ThemeVariant.Light })
        {
            scope.Window.RequestedThemeVariant = theme;
            Dispatcher.UIThread.RunJobs();

            var textView = editor.TextArea.TextView;
            Assert.Equal(theme, textView.ActualThemeVariant);
            Assert.True(textView.TryFindResource("EditorCurrentLineBg", theme, out var background));
            Assert.True(textView.TryFindResource("EditorCurrentLineBorder", theme, out var border));
            var brush = Assert.IsAssignableFrom<ISolidColorBrush>(textView.CurrentLineBackground);
            Assert.Equal(Assert.IsAssignableFrom<ISolidColorBrush>(background).Color, brush.Color);
            Assert.True(brush.Color.B > brush.Color.G);
            Assert.True(brush.Color.B > brush.Color.R);
            var pen = Assert.IsAssignableFrom<IPen>(textView.CurrentLineBorder);
            Assert.Equal(
                Assert.IsAssignableFrom<ISolidColorBrush>(border).Color,
                Assert.IsAssignableFrom<ISolidColorBrush>(pen.Brush).Color);
        }
    });

    [Fact]
    public void HyperlinksHaveReadableThemeColors() => fixture.Run(() =>
    {
        using var scope = new WindowScope();
        var editor = scope.Window.FindControl<TextEditor>("Editor");
        Assert.NotNull(editor);

        AssertLinkContrast(ThemeVariant.Light, Color.Parse("#FBFBFC"), 4.5);
        AssertLinkContrast(ThemeVariant.Dark, Color.Parse("#242528"), 4.5);

        void AssertLinkContrast(ThemeVariant theme, Color background, double minimumRatio)
        {
            scope.Window.RequestedThemeVariant = theme;
            Dispatcher.UIThread.RunJobs();

            var link = Assert.IsAssignableFrom<ISolidColorBrush>(
                editor.TextArea.TextView.LinkTextForegroundBrush);
            Assert.True(editor.TextArea.TextView.LinkTextUnderline);
            Assert.True(
                ContrastRatio(link.Color, background) >= minimumRatio,
                $"{theme} のリンク色 {link.Color} は背景 {background} に対して十分なコントラストがありません。");
        }
    });

    /// <summary>
    /// 設定画面に並ぶ項目は、すべて実際にエディタへ効かなければならない。
    /// 効かないチェックボックスは「設定できたつもり」を作るぶん、無いより悪い。
    /// </summary>
    [Fact]
    public void EveryEditorOptionReachesTheEditor() => fixture.Run(() =>
    {
        using var scope = new WindowScope();
        var editor = scope.Window.FindControl<TextEditor>("Editor");
        Assert.NotNull(editor);
        var options = scope.ViewModel.Options;

        options.InheritWordWrapIndentation = false;
        options.ShowColumnRuler = true;
        options.ColumnRulerPosition = 100;
        options.LineHeightFactor = 1.4;
        options.ShowSpaces = true;
        options.ShowTabs = true;
        options.ShowEndOfLine = true;
        options.ShowControlCharacters = false;
        options.AcceptsTab = false;
        options.EnableRectangularSelection = false;
        options.EnableVirtualSpace = true;
        options.EnableTextDragDrop = false;
        options.CutCopyWholeLine = false;
        options.AllowScrollBelowDocument = false;
        options.AllowToggleOverstrikeMode = false;
        options.HideCursorWhileTyping = false;
        options.EnableHyperlinks = false;
        Dispatcher.UIThread.RunJobs();

        Assert.False(editor.Options.InheritWordWrapIndentation);
        Assert.True(editor.Options.ShowColumnRulers);
        Assert.Equal([100], editor.Options.ColumnRulerPositions);
        Assert.Equal(1.4, editor.Options.LineHeightFactor);
        Assert.True(editor.Options.ShowSpaces);
        Assert.True(editor.Options.ShowTabs);
        Assert.True(editor.Options.ShowEndOfLine);
        Assert.False(editor.Options.ShowBoxForControlCharacters);
        Assert.False(editor.Options.AcceptsTab);
        Assert.False(editor.Options.EnableRectangularSelection);
        Assert.True(editor.Options.EnableVirtualSpace);
        Assert.False(editor.Options.EnableTextDragDrop);
        Assert.False(editor.Options.CutCopyWholeLine);
        Assert.False(editor.Options.AllowScrollBelowDocument);
        Assert.False(editor.Options.AllowToggleOverstrikeMode);
        Assert.False(editor.Options.HideCursorWhileTyping);
        Assert.False(editor.Options.EnableHyperlinks);
    });

    [Theory]
    [InlineData(@"C:\tmp\memo", "a\u3000b")]
    [InlineData(@"C:\tmp\Sample.cs", "var s = \"\u3000\"; // \u3000")]
    public void HidingFullWidthSpacesOnlyMakesTheirForegroundTransparent(string path, string source) => fixture.Run(() =>
    {
        using var scope = new WindowScope();
        scope.Window.RequestedThemeVariant = ThemeVariant.Light;
        var document = scope.ViewModel.SelectedDocument!;
        document.Load(
            path,
            new TextDocumentContent(source, DocumentEncoding.Utf8, DocumentNewLines.Lf));
        var editor = scope.Window.FindControl<TextEditor>("Editor")!;
        var options = scope.ViewModel.Options;
        // 選択範囲の前景指定があっても、透明が勝つことを確かめる。
        editor.TextArea.SelectionForeground = Brushes.Red;
        scope.Window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        AssertVisibility(visible: true);

        options.ShowFullWidthSpaces = false;
        Dispatcher.UIThread.RunJobs();
        AssertVisibility(visible: false);

        editor.SelectAll();
        Dispatcher.UIThread.RunJobs();
        AssertVisibility(visible: false);

        scope.Window.RequestedThemeVariant = ThemeVariant.Dark;
        Dispatcher.UIThread.RunJobs();
        AssertVisibility(visible: false);

        options.EnableSyntaxHighlighting = false;
        Dispatcher.UIThread.RunJobs();
        AssertVisibility(visible: false);

        options.ShowFullWidthSpaces = true;
        Dispatcher.UIThread.RunJobs();
        AssertVisibility(visible: true);
        Assert.Equal(source, document.Text);

        void AssertVisibility(bool visible)
        {
            for (var offset = 0; offset < source.Length; offset++)
            {
                if (source[offset] == '\u3000')
                {
                    Assert.Equal(visible, ReadForegroundColor(editor, offset).A != 0);
                }
            }

            Assert.NotEqual(0, ReadForegroundColor(editor, 0).A);
        }
    });

    [Fact]
    public void TurningAcrylicOffShowsTheOpaqueFallbackLayer() => fixture.Run(() =>
    {
        using var scope = new WindowScope();

        scope.ViewModel.Options.UseAcrylic = false;
        Dispatcher.UIThread.RunJobs();

        var fallback = scope.Window.FindControl<Border>("FallbackLayer");
        var acrylic = scope.Window.FindControl<ExperimentalAcrylicBorder>("AcrylicLayer");
        Assert.NotNull(fallback);
        Assert.NotNull(acrylic);
        Assert.True(fallback.IsVisible);
        Assert.False(acrylic.IsVisible);
    });

    /// <summary>
    /// sakura の「変換」「編集」メニュー相当。ツールバーから右クリックメニューへ移したので、
    /// エディタの <c>ContextFlyout</c> にカタログ全体が載っているかを実ツリーで確かめる。
    /// データバインドではなくコードビハインドで組んでいる（PublishAot でリフレクション束縛が落ちるため）。
    /// </summary>
    [Fact]
    public void EditorContextMenuIsBuiltFromTheCatalog() => fixture.Run(() =>
    {
        using var scope = new WindowScope();

        var editor = scope.Window.FindControl<TextEditor>("Editor");
        Assert.NotNull(editor);
        var flyout = Assert.IsType<MenuFlyout>(editor.ContextFlyout);

        // 切り取り・コピー・貼り付け・すべて選択は葉なので、子を持つ項目がカタログの区分に対応する。
        var parents = flyout.Items.OfType<MenuItem>().Where(item => item.Items.Count > 0).ToList();
        Assert.Equal(
            EditorCommandCatalog.Groups.Select(group => group.Category),
            parents.Select(item => (string?)item.Header));

        var leaves = new List<MenuItem>();
        foreach (var parent in parents)
        {
            var expected = EditorCommandCatalog.Groups.Single(group => group.Category == (string?)parent.Header);
            var items = parent.Items.OfType<MenuItem>().ToList();
            Assert.Equal(expected.Commands.Select(command => command.Title), items.Select(item => item.Header));
            leaves.AddRange(items);
        }

        // 区分を合わせるとカタログ全体を覆う（どこからも呼べないコマンドを残さない）。
        Assert.Equal(EditorCommandCatalog.All.Count, leaves.Count);
        Assert.All(leaves, leaf =>
        {
            Assert.NotNull(leaf.Command);
            Assert.IsType<EditorCommandId>(leaf.CommandParameter);
        });
    });

    /// <summary>
    /// キー割り当ての引数は機能番号でなければならない。<c>CommandParameter</c> の型は object なので、
    /// XAML に <c>"ToUpper"</c> と書くと文字列のまま渡り、<c>RelayCommand&lt;EditorCommandId&gt;</c> の
    /// キャストで落ちる（押した瞬間まで気付けない）。
    /// </summary>
    [Fact]
    public void EditorCommandKeyBindingsCarryCommandIds() => fixture.Run(() =>
    {
        using var scope = new WindowScope();

        var bindings = scope.Window.KeyBindings
            .Where(binding => ReferenceEquals(binding.Command, scope.ViewModel.RunEditorCommandCommand))
            .ToList();

        Assert.NotEmpty(bindings);
        Assert.All(bindings, binding => Assert.IsType<EditorCommandId>(binding.CommandParameter));
    });

    [Fact]
    public void CSharpEnterUsesStructuralIndentation() => fixture.Run(() =>
    {
        using var scope = new WindowScope();
        scope.ViewModel.Options.ConvertTabsToSpaces = true;
        scope.ViewModel.Options.IndentationSize = 2;
        var document = scope.ViewModel.SelectedDocument!;
        document.Load(
            @"C:\tmp\Sample.cs",
            new TextDocumentContent("class Sample\n{", DocumentEncoding.Utf8, DocumentNewLines.Lf));
        var editor = scope.Window.FindControl<TextEditor>("Editor")!;
        editor.CaretOffset = editor.Document.TextLength;
        editor.Focus();
        Dispatcher.UIThread.RunJobs();

        editor.TextArea.PerformTextInput("\n");

        Assert.Equal("class Sample\n{\n  ", document.Text);
        Assert.IsType<CSharpIndentationStrategy>(editor.TextArea.IndentationStrategy);
    });

    [Fact]
    public void NonEditorSettingsKeepTheCurrentSyntaxAndIndentation() => fixture.Run(() =>
    {
        using var scope = new WindowScope();
        scope.ViewModel.SelectedDocument!.Load(
            @"C:\tmp\data.json",
            new TextDocumentContent("{}", DocumentEncoding.Utf8, DocumentNewLines.Lf));
        var editor = scope.Window.FindControl<TextEditor>("Editor")!;
        var syntax = editor.SyntaxHighlighting;
        var indentation = editor.TextArea.IndentationStrategy;
        Assert.NotNull(syntax);
        var options = scope.ViewModel.Options;
        Action[] changes =
        [
            () => options.SearchMatchCase = !options.SearchMatchCase,
            () => options.SearchUseRegex = !options.SearchUseRegex,
            () => options.SearchUseCaretWord = !options.SearchUseCaretWord,
            () => options.RestoreCaretPosition = !options.RestoreCaretPosition,
            () => options.WarnOnLargeFile = !options.WarnOnLargeFile,
            () => options.LargeFileThresholdMegabytes = options.LargeFileThresholdMegabytes == 1 ? 2 : 1,
            () => options.CreateBackupOnSave = !options.CreateBackupOnSave,
            () => options.ConfirmOnExit = !options.ConfirmOnExit,
            () => options.RestoreSession = !options.RestoreSession,
            () => options.RememberWindowBounds = !options.RememberWindowBounds,
            () => options.CheckUpdatesOnStartup = !options.CheckUpdatesOnStartup,
        ];

        foreach (var change in changes)
        {
            change();
            Dispatcher.UIThread.RunJobs();
            Assert.Same(syntax, editor.SyntaxHighlighting);
            Assert.Same(indentation, editor.TextArea.IndentationStrategy);
        }
    });

    [Fact]
    public void JsonEnterUsesBracketDepthAndRefreshesAfterSettingsChange() => fixture.Run(() =>
    {
        using var scope = new WindowScope();
        scope.ViewModel.Options.ConvertTabsToSpaces = false;
        scope.ViewModel.Options.IndentationSize = 4;
        var document = scope.ViewModel.SelectedDocument!;
        document.Load(
            @"C:\tmp\data.json",
            new TextDocumentContent("{\n  \"items\": [", DocumentEncoding.Utf8, DocumentNewLines.Lf));
        var editor = scope.Window.FindControl<TextEditor>("Editor")!;
        scope.ViewModel.Options.ConvertTabsToSpaces = true;
        scope.ViewModel.Options.IndentationSize = 2;
        editor.CaretOffset = editor.Document.TextLength;
        editor.Focus();
        Dispatcher.UIThread.RunJobs();

        editor.TextArea.PerformTextInput("\n");

        Assert.Equal("{\n  \"items\": [\n    ", document.Text);
        Assert.IsType<JsonIndentationStrategy>(editor.TextArea.IndentationStrategy);
    });

    [Fact]
    public void JsonEnterKeyKeepsTheTwoSpaceIndentOfTheDocument() => fixture.Run(() =>
    {
        using var scope = new WindowScope();
        scope.ViewModel.Options.ConvertTabsToSpaces = true;
        scope.ViewModel.Options.IndentationSize = 4;
        var document = scope.ViewModel.SelectedDocument!;
        document.Load(
            @"C:\tmp\data.json",
            new TextDocumentContent("{\n  \"a\": 1,\n  \"b\": 2", DocumentEncoding.Utf8, DocumentNewLines.Lf));
        var editor = scope.Window.FindControl<TextEditor>("Editor")!;
        editor.CaretOffset = editor.Document.TextLength;
        editor.TextArea.Focus();
        scope.Window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        Assert.Same(editor.TextArea, scope.Window.FocusManager!.GetFocusedElement());
        scope.Window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal("{\n  \"a\": 1,\n  \"b\": 2\n  ", document.Text);
    });

    [Fact]
    public void BracketPairRendererIsConnectedToTheLiveEditor() => fixture.Run(() =>
    {
        using var scope = new WindowScope();
        var document = scope.ViewModel.SelectedDocument!;
        document.Load(
            @"C:\tmp\Sample.cs",
            new TextDocumentContent("{ value }", DocumentEncoding.Utf8, DocumentNewLines.Lf));
        var editor = scope.Window.FindControl<TextEditor>("Editor")!;
        editor.CaretOffset = 1;
        editor.Focus();
        scope.Window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        var renderer = editor.TextArea.TextView.BackgroundRenderers
            .Single(item => item.GetType().Name.Contains("BracketPairRenderer", StringComparison.Ordinal));
        var drawing = new DrawingGroup();
        using (var context = drawing.Open())
        {
            renderer.Draw(editor.TextArea.TextView, context);
        }

        Assert.NotEmpty(drawing.Children);
        Assert.Contains(
            editor.TextArea.TextView.LineTransformers,
            item => item.GetType().Name.Contains("BracketColorizer", StringComparison.Ordinal));
    });

    [Fact]
    public void EditingAnEarlierBracketRecolorsAlreadyVisibleFollowingLines() => fixture.Run(() =>
    {
        using var scope = new WindowScope();
        scope.Window.RequestedThemeVariant = ThemeVariant.Light;
        var document = scope.ViewModel.SelectedDocument!;
        document.Load(
            @"C:\tmp\data.json",
            new TextDocumentContent("[\n  (value)\n]", DocumentEncoding.Utf8, DocumentNewLines.Lf));
        var editor = scope.Window.FindControl<TextEditor>("Editor")!;
        scope.Window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(Color.Parse("#4078F2"), ReadForegroundColor(editor, document.Text.IndexOf('(')));

        editor.Document.Insert(0, "{");
        Dispatcher.UIThread.RunJobs();
        scope.Window.UpdateLayout();

        Assert.Equal(Color.Parse("#C18401"), ReadForegroundColor(editor, document.Text.IndexOf('(')));
    });

    [Fact]
    public void ControlKControlDFormatsTheWholeDocument() => fixture.Run(() =>
    {
        using var scope = new WindowScope();
        var document = scope.ViewModel.Documents.Single();
        const string source = "class Sample\n{\nvoid Run()\n{\n}\n}";
        document.Load(
            @"C:\tmp\Sample.cs",
            new TextDocumentContent(source, DocumentEncoding.Utf8, DocumentNewLines.Lf));
        var editor = scope.Window.FindControl<TextEditor>("Editor");
        Assert.NotNull(editor);
        editor.Focus();
        Dispatcher.UIThread.RunJobs();

        PressKey(editor, Key.K, KeyModifiers.Control);

        Assert.Equal(source, document.Text);
        Assert.Contains("Ctrl+D", scope.ViewModel.StatusMessage);

        PressKey(editor, Key.D, KeyModifiers.Control);

        Assert.Equal("class Sample\n{\n\tvoid Run()\n\t{\n\t}\n}", document.Text);
        Assert.Equal("文書全体を書式整形しました", scope.ViewModel.StatusMessage);

        document.EditorDocument.UndoStack.Undo();
        Assert.Equal(source, document.Text);
    });

    /// <summary>エディタ側の選択が文書へ渡り、コマンドの対象になる。</summary>
    [Fact]
    public void EditorSelectionReachesTheDocument() => fixture.Run(() =>
    {
        using var scope = new WindowScope();
        var document = scope.ViewModel.Documents.Single();
        document.Text = "hello world";

        var editor = scope.Window.FindControl<TextEditor>("Editor");
        Assert.NotNull(editor);
        editor.Select(0, 5);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(0, document.SelectionStart);
        Assert.Equal(5, document.SelectionLength);

        scope.ViewModel.RunEditorCommandCommand.Execute(EditorCommandId.ToUpper);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal("HELLO world", document.Text);
        // 変換後も同じ範囲が選ばれたままで、続けて別の変換を掛けられる。
        Assert.Equal(5, editor.SelectionLength);
    });

    [Fact]
    public void SystemJapaneseUiFontAndBundledEditorFontAreTheDefaultsAndBundledFontsStayInThePickers() => fixture.Run(() =>
    {
        using var scope = new WindowScope();
        var editor = scope.Window.FindControl<TextEditor>("Editor");
        Assert.NotNull(editor);

        Assert.Equal(AppFontFamilies.SystemJapaneseUiName, scope.ViewModel.Options.UiFontFamily);
        Assert.Equal(AppFontFamilies.UdevGothicJpDocName, scope.ViewModel.Options.EditorFontFamily);
        Assert.Contains(AppFontFamilies.SystemJapaneseUiName, scope.Window.FontFamily.ToString(), StringComparison.Ordinal);
        Assert.Contains(AppFontFamilies.UdevGothicJpDocName, editor.FontFamily.ToString(), StringComparison.Ordinal);

        scope.ViewModel.OpenSettingsCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        var settings = scope.Window.GetVisualDescendants().OfType<SettingsView>().Single();
        var uiFonts = settings.FontFamilies.Select(font => font.Name).ToArray();
        var editorFonts = settings.EditorFontFamilies.Select(font => font.Name).ToArray();
        Assert.Contains(AppFontFamilies.IbmPlexSansJpName, uiFonts);
        Assert.Contains(AppFontFamilies.UdevGothicJpDocName, editorFonts);
    });

    private static Color ReadForegroundColor(TextEditor editor, int offset)
    {
        var line = editor.Document.GetLineByOffset(offset);
        var visualLine = editor.TextArea.TextView.GetOrConstructVisualLine(line);
        var relativeOffset = offset - visualLine.FirstDocumentLine.Offset;
        var element = Assert.Single(visualLine.Elements, item =>
            item.RelativeTextOffset <= relativeOffset
            && relativeOffset < item.RelativeTextOffset + item.DocumentLength);
        return Assert.IsAssignableFrom<ISolidColorBrush>(element.TextRunProperties.ForegroundBrush).Color;
    }
}
