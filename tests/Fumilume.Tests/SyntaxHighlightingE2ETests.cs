using System.Diagnostics;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using AvaloniaEdit;
using AvaloniaEdit.Highlighting;
using Fumilume.Services;
using Fumilume.ViewModels;
using Fumilume.Views;
using static Fumilume.Tests.MainWindowE2ETestHelper;

namespace Fumilume.Tests;

/// <summary>
/// 実ファイルを実ウィンドウへ読み込み、定義の選択・テーマ変更・強調表示の切替がエディターへ届くことを確かめる。
/// 構文の境界ケースと役割ごとの色は <see cref="SyntaxHighlightingServiceTests"/> が速く確かめるので、
/// ここでは配線の確認に要る代表のトークンだけを見る。
/// </summary>
[Collection(HeadlessAppCollection.Name)]
public sealed class SyntaxHighlightingE2ETests(HeadlessAppFixture fixture)
{
    private const string Toml = """"
        # first comment
        "quoted.key".bare = "hash # stays string and escaped \" quote"
        [server."primary"]
        enabled = true
        count = 1_234
        basic = """multiline basic
        # still basic string
        end basic"""
        # after basic
        afterbasic = 42
        """";

    /// <summary>テーマ切替を跨いで、役割ごとに 1 つずつ（コメント・プロパティ・文字列・節・真偽・数値）。</summary>
    private static readonly Probe[] TomlProbes =
    [
        new("# first comment", "Comment"), new("quoted.key", "Property"),
        new("hash # stays string", "String"), new("server", "Section"), new("true", "Bool"),
        new("1_234", "Number"), new("# still basic string", "String"), new("# after basic", "Comment"),
    ];

    [Fact]
    public void TomlTokensRecoverAfterThemeChangesAndTheHighlightingSwitch() => fixture.Run(() =>
    {
        using var scope = new Scope();
        var path = scope.Open("settings.toml", Toml);
        var original = scope.Model.SelectedDocument!;
        Assert.Equal("TOML", scope.Editor.SyntaxHighlighting?.Name);
        foreach (var dark in new[] { false, true, false })
        {
            scope.Window.RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light;
            Layout(scope.Window);
            var observations = CheckTokens(scope.Editor, TomlProbes, dark);
            Evidence($"toml-{(dark ? "dark" : "light")}", scope, observations);
            Pump(scope.Model.OpenPathsAsync([path, path.ToUpperInvariant()]));
            Assert.Same(original, scope.Model.SelectedDocument);
            Assert.Single(scope.Model.Documents, document => document.FilePath == path);
            Assert.Equal(Toml, scope.Editor.Text);
        }

        scope.Model.Options.EnableSyntaxHighlighting = false;
        Layout(scope.Window);
        Assert.Null(scope.Editor.SyntaxHighlighting);
        Assert.Equal(Toml, scope.Editor.Text);
        scope.Model.Options.EnableSyntaxHighlighting = true;
        Layout(scope.Window);
        Assert.Equal("TOML", scope.Editor.SyntaxHighlighting?.Name);
        CheckTokens(scope.Editor, TomlProbes, dark: false);
        Assert.False(original.IsModified);

        // 定義の無い形式へ切り替えると、強調表示が外れても編集は続けられる。
        scope.Open("plain.unlisted-syntax", "name = \"value # text\"");
        Assert.Null(scope.Editor.SyntaxHighlighting);
        scope.Editor.Document.Insert(scope.Editor.Document.TextLength, "\neditable");
        Assert.EndsWith("\neditable", scope.Model.SelectedDocument!.Text);
    });

    /// <summary>長い 1 行を実際に開いて描くところまでの時間。強調表示だけの時間はサービス側が見る。</summary>
    [Fact]
    public void ALongPartialLineDoesNotBlockFileOpeningAndLayout() => fixture.Run(() =>
    {
        const string extension = "toml";
        using var scope = new Scope();
        var source = new string('a', 16_384);
        var watch = Stopwatch.StartNew();
        scope.Open($"partial.{extension}", source);
        Assert.NotNull(scope.Editor.SyntaxHighlighting);
        using (var highlighter = new DocumentHighlighter(scope.Editor.Document, scope.Editor.SyntaxHighlighting))
            highlighter.HighlightLine(1);
        Layout(scope.Window);
        watch.Stop();
        if (Environment.GetEnvironmentVariable("FUMILUME_E2E_ARTIFACTS") is { Length: > 0 } directory)
        {
            directory = SafeExternalDirectory(directory);
            Directory.CreateDirectory(directory);
            File.WriteAllText(Path.Combine(directory, $"syntax-long-line-{extension}.json"),
                JsonSerializer.Serialize(new { ElapsedMillis = watch.Elapsed.TotalMilliseconds, SourceLength = source.Length }));
        }
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5),
            $"{extension} の長行の読込・強調表示が5秒以内に完了しませんでした: {watch.Elapsed.TotalMilliseconds:F0}ms");
    });

    [Fact(Skip = "実描画E2E: FUMILUME_E2E_RENDER=1 で個別実行",
        SkipType = typeof(HeadlessAppFixture), SkipUnless = nameof(HeadlessAppFixture.UsesSkia))]
    public void RenderTomlInBothThemes() => fixture.Run(() =>
    {
        using var scope = new Scope();
        const string source = """"
            # TOML settings
            [server."primary"]
            "quoted.key" = "hash # and escaped \" quote"
            literal = 'literal string'
            enabled = true
            count = 1_234
            timestamp = 1979-05-27T07:32:00Z
            [[products]]
            array = [1, false, "value"]
            basic = """multiline
            # inside basic"""
            literalblock = '''multiline
            # inside literal'''
            # after strings
            next = 42
            """";
        Probe[] probes =
        [
            new("# TOML settings", "Comment"), new("server", "Section"), new("quoted.key", "Property"),
            new("hash # and escaped", "String"), new("literal string", "String"), new("true", "Bool"),
            new("1_234", "Number"), new("1979-05-27T07:32:00Z", "Date"), new("products", "Section"),
            new("# inside basic", "String"), new("# inside literal", "String"), new("# after strings", "Comment"),
            new("next", "Property"), new("42", "Number"),
        ];
        scope.Open("render.toml", source);
        foreach (var dark in new[] { false, true })
        {
            scope.Window.RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light;
            Layout(scope.Window);
            Evidence($"render-toml-{(dark ? "dark" : "light")}", scope, CheckTokens(scope.Editor, probes, dark), capture: true);
        }
    });

    private static object[] CheckTokens(TextEditor editor, Probe[] probes, bool dark)
    {
        using var highlighter = new DocumentHighlighter(editor.Document, Assert.IsAssignableFrom<IHighlightingDefinition>(editor.SyntaxHighlighting));
        return probes.Select(probe =>
        {
            var offset = editor.Text.IndexOf(probe.Text, StringComparison.Ordinal);
            for (var occurrence = 0; occurrence < probe.Occurrence && offset >= 0; occurrence++)
                offset = editor.Text.IndexOf(probe.Text, offset + probe.Text.Length, StringComparison.Ordinal);
            Assert.True(offset >= 0, $"検証トークンがありません: {probe.Text}");
            var line = editor.Document.GetLineByOffset(offset);
            var section = highlighter.HighlightLine(line.LineNumber).Sections.LastOrDefault(value =>
                value.Offset <= offset && value.Offset + value.Length >= offset + probe.Text.Length);
            Assert.NotNull(section);
            Assert.Equal(probe.Role, section.Color.Name);
            var expected = probe.Role switch
            {
                "Comment" => dark ? "#5C6370" : "#A0A1A7",
                "String" => dark ? "#98C379" : "#50A14F",
                "Section" => dark ? "#E06C75" : "#E45649",
                _ => dark ? "#D19A66" : "#986801",
            };
            Assert.NotNull(section.Color.Foreground);
            var actual = section.Color.Foreground.GetColor(null!)!.Value;
            Assert.Equal(Color.Parse(expected), actual);
            return (object)new { probe.Text, probe.Role, Line = line.LineNumber, Offset = offset, Color = actual.ToString() };
        }).ToArray();
    }

    private static void Evidence(string name, Scope scope, object[] tokens, bool capture = false)
    {
        if (Environment.GetEnvironmentVariable("FUMILUME_E2E_ARTIFACTS") is not { Length: > 0 } directory) return;
        directory = SafeExternalDirectory(directory);
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, $"syntax-{name}.json"), JsonSerializer.Serialize(new
        {
            HeadlessAppFixture.UsesSkia, Definition = scope.Editor.SyntaxHighlighting?.Name,
            Theme = scope.Window.ActualThemeVariant.ToString(), scope.StoragePath,
            File = scope.Model.SelectedDocument!.FilePath, Source = scope.Editor.Text, Tokens = tokens,
        }, new JsonSerializerOptions { WriteIndented = true }));
        if (!capture) return;
        using var frame = scope.Window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        frame.Save(Path.Combine(directory, $"syntax-{name}.png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
    }

    private static string SafeExternalDirectory(string path)
    {
        var full = Path.GetFullPath(path);
        var repo = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(SourceFile())!, "../.."));
        var codex = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex");
        AssertOutside(repo);
        AssertOutside(codex);
        if (Environment.GetEnvironmentVariable("CODEX_HOME") is { Length: > 0 } codexHome)
            AssertOutside(Path.GetFullPath(codexHome));
        Assert.DoesNotContain(full.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
            segment => segment.Equals("artifacts", StringComparison.OrdinalIgnoreCase));
        for (var ancestor = new DirectoryInfo(full); ancestor is not null; ancestor = ancestor.Parent)
            if (ancestor.Exists)
                Assert.False(ancestor.Attributes.HasFlag(FileAttributes.ReparsePoint), $"リンク経由の保存先は使用しません: {ancestor.FullName}");
        return full;

        void AssertOutside(string forbidden)
        {
            forbidden = Path.TrimEndingDirectorySeparator(forbidden);
            Assert.False(full.Equals(forbidden, StringComparison.OrdinalIgnoreCase)
                || full.StartsWith(forbidden + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
        }
    }

    private static string SourceFile([System.Runtime.CompilerServices.CallerFilePath] string path = "") => path;

    private static void Layout(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        if (HeadlessAppFixture.UsesSkia) AvaloniaHeadlessPlatform.ForceRenderTimerTick(3);
        Dispatcher.UIThread.RunJobs();
    }

    private sealed record Probe(string Text, string Role, int Occurrence = 0);

    private sealed class Scope : IDisposable
    {
        public string StoragePath { get; }
        public MainWindow Window { get; }
        public MainWindowViewModel Model { get; }
        public TextEditor Editor { get; }

        public Scope()
        {
            var root = Environment.GetEnvironmentVariable("FUMILUME_SYNTAX_TEST_ROOT")
                ?? Path.Combine(Path.GetTempPath(), "Codex", "Fumilume", $"syntax-{Guid.NewGuid():N}");
            StoragePath = SafeExternalDirectory(Path.Combine(root, Guid.NewGuid().ToString("N")));
            Directory.CreateDirectory(StoragePath);
            AppStoragePaths.OverrideDirectory(StoragePath);
            Window = new MainWindow(new AppSettings { RestoreSession = false, CheckUpdatesOnStartup = false });
            Model = (MainWindowViewModel)Window.DataContext!;
            Window.RequestedThemeVariant = ThemeVariant.Light;
            Window.Show();
            Layout(Window);
            Editor = Window.FindControl<TextEditor>("Editor")!;
        }

        public string Open(string name, string text)
        {
            var path = Path.Combine(StoragePath, name);
            File.WriteAllText(path, text);
            Pump(Model.OpenPathsAsync([path]));
            Layout(Window);
            Assert.Equal(text, Editor.Text);
            return path;
        }

        public void Dispose()
        {
            Model.Options.RestoreSession = true;
            Window.Close();
            Dispatcher.UIThread.RunJobs();
            AppStoragePaths.OverrideDirectory(null);
            // 今回の一時物は実行担当がPrunlet CLIをCMDから直接呼び、検証後に清掃する。
        }
    }
}
