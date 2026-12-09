using Fumilume.Models;
using Fumilume.Services;
using Fumilume.ViewModels;

namespace Fumilume.Tests;

/// <summary>
/// 左サイドのパネル。アウトライン・ブックマークを 1 か所で切り替えるので、
/// 「開いていない面は引き直さない」「選んだ行へ飛ぶ」の 2 つが崩れないことを確かめる。
/// </summary>
[Collection(HeadlessAppCollection.Name)] // 設定の保存先を差し替えるテスト（TemporaryStorage）を、ヘッドレスの他のクラスと同じ集まりにまとめる。
public sealed class SidePanelTests
{
    private const string MarkdownPath = @"C:\sample\notes.md";

    // ---- 面の選択と記憶 ----

    [Fact]
    public void TheExplorerIsShownFirst()
    {
        var viewModel = CreateViewModel();

        Assert.Equal(SidePanelKind.Explorer, viewModel.SidePanel.Kind);
    }

    [Fact]
    public void TheExplorerFlagIsSetFirst()
    {
        var viewModel = CreateViewModel();

        Assert.True(viewModel.SidePanel.IsExplorerPanel);
    }

    [Fact]
    public void TheOutlineIsNotShownFirst()
    {
        var viewModel = CreateViewModel();

        Assert.False(viewModel.SidePanel.IsOutlinePanel);
    }

    [Fact]
    public void TheBookmarksAreNotShownFirst()
    {
        var viewModel = CreateViewModel();

        Assert.False(viewModel.SidePanel.IsBookmarksPanel);
    }

    [Fact]
    public void TheChosenPanelIsWrittenToTheSettings()
    {
        using var storage = new TemporaryStorage();
        var settings = new AppSettings();
        var viewModel = CreateViewModel(settings);

        viewModel.SidePanel.SelectSidePanelCommand.Execute(SidePanelKind.Bookmarks);

        Assert.Equal(nameof(SidePanelKind.Bookmarks), settings.SidePanel);
    }

    [Fact]
    public void TheChosenPanelIsRestoredByTheNextWindow()
    {
        using var storage = new TemporaryStorage();
        var settings = new AppSettings();
        CreateViewModel(settings).SidePanel.SelectSidePanelCommand.Execute(SidePanelKind.Bookmarks);

        var restored = CreateViewModel(settings);

        Assert.Equal(SidePanelKind.Bookmarks, restored.SidePanel.Kind);
    }

    private static MainWindowViewModel ViewModelOnBookmarks(AppSettings settings)
    {
        var viewModel = CreateViewModel(settings);
        viewModel.SidePanel.SelectSidePanelCommand.Execute(SidePanelKind.Bookmarks);
        return viewModel;
    }

    [Fact]
    public void TheExplorerToggleShowsTheExplorer()
    {
        using var storage = new TemporaryStorage();
        var viewModel = ViewModelOnBookmarks(new AppSettings());

        viewModel.ToggleFolderTreeCommand.Execute(null);

        Assert.True(viewModel.IsFolderTreeVisible);
    }

    [Fact]
    public void TheExplorerToggleReplacesTheBookmarks()
    {
        using var storage = new TemporaryStorage();
        var viewModel = ViewModelOnBookmarks(new AppSettings());

        viewModel.ToggleFolderTreeCommand.Execute(null);

        Assert.False(viewModel.SidePanel.IsBookmarksPanel);
    }

    [Fact]
    public void TheExplorerIsWrittenToTheSettings()
    {
        using var storage = new TemporaryStorage();
        var settings = new AppSettings();
        var viewModel = ViewModelOnBookmarks(settings);

        viewModel.ToggleFolderTreeCommand.Execute(null);

        Assert.Equal(nameof(SidePanelKind.Explorer), settings.SidePanel);
    }

    [Fact]
    public void TheExplorerIsRestoredByTheNextWindow()
    {
        using var storage = new TemporaryStorage();
        var settings = new AppSettings();
        ViewModelOnBookmarks(settings).ToggleFolderTreeCommand.Execute(null);

        var restored = CreateViewModel(settings);

        Assert.Equal(SidePanelKind.Explorer, restored.SidePanel.Kind);
    }

    [Fact]
    public void TheSecondExplorerToggleHidesTheExplorer()
    {
        using var storage = new TemporaryStorage();
        var viewModel = ViewModelOnBookmarks(new AppSettings());
        viewModel.ToggleFolderTreeCommand.Execute(null);

        viewModel.ToggleFolderTreeCommand.Execute(null);

        Assert.False(viewModel.IsFolderTreeVisible);
    }

    [Fact]
    public void TheSecondExplorerToggleReturnsToThePreviousPanel()
    {
        using var storage = new TemporaryStorage();
        var viewModel = ViewModelOnBookmarks(new AppSettings());
        viewModel.ToggleFolderTreeCommand.Execute(null);

        viewModel.ToggleFolderTreeCommand.Execute(null);

        Assert.Equal(SidePanelKind.Bookmarks, viewModel.SidePanel.Kind);
    }

    // ---- フォルダツリー（PC 全体）の面 ----

    [Fact]
    public void TheFolderTreePanelIsSelectable()
    {
        using var storage = new TemporaryStorage();
        var viewModel = CreateViewModel(new AppSettings());

        viewModel.SidePanel.SelectSidePanelCommand.Execute(SidePanelKind.FolderTree);

        Assert.True(viewModel.SidePanel.IsFolderTreePanel);
    }

    [Fact]
    public void TheFolderTreePanelIsNotTheExplorer()
    {
        using var storage = new TemporaryStorage();
        var viewModel = CreateViewModel(new AppSettings());

        viewModel.SidePanel.SelectSidePanelCommand.Execute(SidePanelKind.FolderTree);

        Assert.False(viewModel.IsFolderTreeVisible);
    }

    [Fact]
    public void TheFolderTreePanelIsWrittenToTheSettings()
    {
        using var storage = new TemporaryStorage();
        var settings = new AppSettings();
        var viewModel = CreateViewModel(settings);

        viewModel.SidePanel.SelectSidePanelCommand.Execute(SidePanelKind.FolderTree);

        Assert.Equal(nameof(SidePanelKind.FolderTree), settings.SidePanel);
    }

    [Fact]
    public void TheFolderTreePanelIsRestoredByTheNextWindow()
    {
        using var storage = new TemporaryStorage();
        var settings = new AppSettings();
        CreateViewModel(settings).SidePanel.SelectSidePanelCommand.Execute(SidePanelKind.FolderTree);

        var restored = CreateViewModel(settings);

        Assert.Equal(SidePanelKind.FolderTree, restored.SidePanel.Kind);
    }

    [Fact]
    public void TheExplorerToggleShowsTheExplorerOverTheFolderTreePanel()
    {
        // エクスプローラーを出す操作（Ctrl+B）は、フォルダツリーの面からでもエクスプローラーへ切り替える。
        using var storage = new TemporaryStorage();
        var viewModel = CreateViewModel(new AppSettings());
        viewModel.SidePanel.SelectSidePanelCommand.Execute(SidePanelKind.FolderTree);

        viewModel.ToggleFolderTreeCommand.Execute(null);

        Assert.True(viewModel.IsFolderTreeVisible);
    }

    [Fact]
    public void TheSecondExplorerToggleReturnsToTheFolderTreePanel()
    {
        using var storage = new TemporaryStorage();
        var viewModel = CreateViewModel(new AppSettings());
        viewModel.SidePanel.SelectSidePanelCommand.Execute(SidePanelKind.FolderTree);
        viewModel.ToggleFolderTreeCommand.Execute(null);

        viewModel.ToggleFolderTreeCommand.Execute(null);

        Assert.Equal(SidePanelKind.FolderTree, viewModel.SidePanel.Kind);
    }

    /// <summary>実ディスクに入れ子のフォルダーを作り、その中のファイルを開いたうえでフォルダツリーの面を選んだ状態。</summary>
    private static async Task<(MainWindowViewModel ViewModel, string File)> OpenFolderTreeOnANestedFileAsync(TemporaryStorage storage)
    {
        var folder = Path.Combine(storage.Path, "nest", "inner");
        Directory.CreateDirectory(folder);
        var file = Path.Combine(folder, "note.txt");
        await File.WriteAllTextAsync(file, "x", TestContext.Current.CancellationToken);
        var viewModel = CreateViewModel();
        await viewModel.OpenFolderFileAsync(file, permanent: true);
        viewModel.SidePanel.SelectSidePanelCommand.Execute(SidePanelKind.FolderTree);
        return (viewModel, file);
    }

    [Fact]
    public async Task TheFolderTreeRevealsTheSelectedFile()
    {
        using var storage = new TemporaryStorage();
        var (viewModel, file) = await OpenFolderTreeOnANestedFileAsync(storage);

        Until(() => viewModel.SelectedComputerNode is { } node
            && string.Equals(node.FullPath, file, StringComparison.OrdinalIgnoreCase));

        Assert.NotNull(viewModel.SelectedComputerNode);
    }

    [Fact]
    public async Task TheFolderTreeStartsFromTheDrives()
    {
        using var storage = new TemporaryStorage();
        var (viewModel, file) = await OpenFolderTreeOnANestedFileAsync(storage);
        Until(() => viewModel.SelectedComputerNode is { } node
            && string.Equals(node.FullPath, file, StringComparison.OrdinalIgnoreCase));

        Assert.NotEmpty(viewModel.ComputerRoots);
    }

    [Fact]
    public async Task TheFolderTreeRootsAreDirectories()
    {
        using var storage = new TemporaryStorage();
        var (viewModel, file) = await OpenFolderTreeOnANestedFileAsync(storage);
        Until(() => viewModel.SelectedComputerNode is { } node
            && string.Equals(node.FullPath, file, StringComparison.OrdinalIgnoreCase));

        Assert.All(viewModel.ComputerRoots, root => Assert.True(root.IsDirectory));
    }

    [Fact]
    public async Task TheFolderTreeDoesNotOpenAFolderWorkspace()
    {
        using var storage = new TemporaryStorage();
        var (viewModel, file) = await OpenFolderTreeOnANestedFileAsync(storage);
        Until(() => viewModel.SelectedComputerNode is { } node
            && string.Equals(node.FullPath, file, StringComparison.OrdinalIgnoreCase));

        Assert.False(viewModel.HasFolder);
    }

    /// <summary>
    /// 読み込みは UI スレッド外のディスク読みで、終わりを知らせるイベントが無い。条件が成り立つまで待つ（最大 20 秒）。
    /// 実時間の待ちが避けられないので、待ちの間隔は短くし、通常は数十 ms で抜ける。
    /// </summary>
    private static void Until(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "フォルダツリーの読み込みが終わりません。");
            Thread.Sleep(5);
        }
    }

    // ---- 開閉の記憶 ----

    [Fact]
    public void ThePanelIsOpenFirst()
    {
        var viewModel = CreateViewModel(new AppSettings());

        Assert.True(viewModel.SidePanel.IsOpen);
    }

    [Fact]
    public void TogglingThePanelClosesIt()
    {
        using var storage = new TemporaryStorage();
        var viewModel = CreateViewModel(new AppSettings());

        viewModel.SidePanel.ToggleSidePanelCommand.Execute(null);

        Assert.False(viewModel.SidePanel.IsOpen);
    }

    [Fact]
    public void TheClosedStateIsWrittenToTheSettings()
    {
        using var storage = new TemporaryStorage();
        var settings = new AppSettings();
        var viewModel = CreateViewModel(settings);

        viewModel.SidePanel.ToggleSidePanelCommand.Execute(null);

        Assert.False(settings.SidePanelOpen);
    }

    [Fact]
    public void TheClosedStateIsRestoredByTheNextWindow()
    {
        using var storage = new TemporaryStorage();
        var settings = new AppSettings();
        CreateViewModel(settings).SidePanel.ToggleSidePanelCommand.Execute(null);

        var restored = CreateViewModel(settings);

        Assert.False(restored.SidePanel.IsOpen);
    }

    [Fact]
    public void TheExplorerToggleReopensAClosedPanel()
    {
        // 閉じていても、エクスプローラーを出す操作（Ctrl+B）は左ペインを開き直す。
        using var storage = new TemporaryStorage();
        var viewModel = CreateViewModel(new AppSettings());
        viewModel.SidePanel.ToggleSidePanelCommand.Execute(null);

        viewModel.ToggleFolderTreeCommand.Execute(null);

        Assert.True(viewModel.SidePanel.IsOpen);
    }

    // ---- 保存値の読み込み ----

    [Fact]
    public void AnUnreadableStoredPanelFallsBackToTheExplorer()
    {
        var viewModel = CreateViewModel(new AppSettings { SidePanel = "存在しない面" });

        Assert.Equal(SidePanelKind.Explorer, viewModel.SidePanel.Kind);
    }

    [Theory]
    [InlineData("Tabs")]
    [InlineData("0")]
    [InlineData("2")]
    [InlineData("-1")]
    public void ARemovedOrNumericStoredPanelFallsBackToTheExplorer(string stored)
    {
        var viewModel = CreateViewModel(new AppSettings { SidePanel = stored });

        Assert.Equal(SidePanelKind.Explorer, viewModel.SidePanel.Kind);
    }

    // ---- アウトライン ----

    [Fact]
    public void TheOutlineFillsWhileItsPanelIsOpen()
    {
        using var storage = new TemporaryStorage();
        var viewModel = CreateViewModel();
        LoadMarkdown(viewModel, "# 表題\n\n## 節\n");

        viewModel.SidePanel.SelectSidePanelCommand.Execute(SidePanelKind.Outline);

        Assert.Equal(["表題", "節"], viewModel.SidePanel.Outline.Select(item => item.Title));
    }

    [Fact]
    public void AFilledOutlineIsReportedAsPresent()
    {
        using var storage = new TemporaryStorage();
        var viewModel = CreateViewModel();
        LoadMarkdown(viewModel, "# 表題\n\n## 節\n");

        viewModel.SidePanel.SelectSidePanelCommand.Execute(SidePanelKind.Outline);

        Assert.True(viewModel.SidePanel.HasOutline);
    }

    [Fact]
    public void TheOutlineIsNotParsedWhileItsPanelIsClosed()
    {
        var viewModel = CreateViewModel(new AppSettings { SidePanel = nameof(SidePanelKind.Bookmarks) });

        LoadMarkdown(viewModel, "# 表題\n");

        Assert.Empty(viewModel.SidePanel.Outline);
    }

    [Fact]
    public void TheOutlineFollowsTheTextWhileItsPanelIsOpen()
    {
        using var storage = new TemporaryStorage();
        var viewModel = CreateViewModel();
        LoadMarkdown(viewModel, "# 表題\n");
        viewModel.SidePanel.SelectSidePanelCommand.Execute(SidePanelKind.Outline);

        viewModel.Documents.Single().Text = "# 表題\n\n## 足した節\n";

        Assert.Equal(["表題", "足した節"], viewModel.SidePanel.Outline.Select(item => item.Title));
    }

    private static (MainWindowViewModel ViewModel, DocumentViewModel Document) ViewModelWithHeadings()
    {
        var viewModel = CreateViewModel();
        var document = LoadMarkdown(viewModel, "# 表題\n本文\n## 節\n");
        viewModel.SidePanel.SelectSidePanelCommand.Execute(SidePanelKind.Outline);
        viewModel.SidePanel.SelectedOutlineItem = viewModel.SidePanel.Outline.Single(item => item.Title == "節");
        return (viewModel, document);
    }

    [Fact]
    public void ChoosingAHeadingMovesTheCaretToItsLine()
    {
        using var storage = new TemporaryStorage();
        var (_, document) = ViewModelWithHeadings();

        Assert.Equal(3, document.CurrentLine);
    }

    [Fact]
    public void ChoosingAHeadingSelectsNoText()
    {
        using var storage = new TemporaryStorage();
        var (_, document) = ViewModelWithHeadings();

        Assert.Equal(0, document.SelectionLength);
    }

    [Fact]
    public void TheOutlineOfAnUntitledDocumentSaysItIsUnsupported()
    {
        // 無題の文書は拡張子が無いので解析できない。
        using var storage = new TemporaryStorage();
        var viewModel = CreateViewModel();

        viewModel.SidePanel.SelectSidePanelCommand.Execute(SidePanelKind.Outline);

        Assert.Equal("この形式の\nアウトラインには\n対応していません", viewModel.SidePanel.OutlineEmptyMessage);
    }

    [Fact]
    public void TheOutlineOfATextWithoutHeadingsSaysSo()
    {
        using var storage = new TemporaryStorage();
        var viewModel = CreateViewModel();
        viewModel.SidePanel.SelectSidePanelCommand.Execute(SidePanelKind.Outline);

        LoadMarkdown(viewModel, "見出しの無い本文\n");

        Assert.Equal("見出しが見つかりません", viewModel.SidePanel.OutlineEmptyMessage);
    }

    [Fact]
    public void TheOutlineWhileSettingsIsSelectedAsksForADocumentTab()
    {
        using var storage = new TemporaryStorage();
        var viewModel = CreateViewModel();
        viewModel.SidePanel.SelectSidePanelCommand.Execute(SidePanelKind.Outline);

        viewModel.OpenSettingsCommand.Execute(null);

        Assert.Equal("文書のタブを選ぶと見出しが出ます", viewModel.SidePanel.OutlineEmptyMessage);
    }

    // ---- ブックマーク ----

    private static DocumentViewModel ViewModelWithThreeLines(out MainWindowViewModel viewModel)
    {
        viewModel = CreateViewModel();
        return LoadMarkdown(viewModel, "1 行目\n2 行目\n3 行目\n");
    }

    private static void MarkLine(DocumentViewModel document, int line)
    {
        document.CaretIndex = document.EditorDocument.GetLineByNumber(line).Offset;
        document.ToggleBookmark();
    }

    [Fact]
    public void TheBookmarksStartEmpty()
    {
        using var storage = new TemporaryStorage();
        ViewModelWithThreeLines(out var viewModel);

        viewModel.SidePanel.SelectSidePanelCommand.Execute(SidePanelKind.Bookmarks);

        Assert.False(viewModel.SidePanel.HasBookmarks);
    }

    [Fact]
    public void TheEmptyBookmarksExplainHowToMarkALine()
    {
        using var storage = new TemporaryStorage();
        ViewModelWithThreeLines(out var viewModel);

        viewModel.SidePanel.SelectSidePanelCommand.Execute(SidePanelKind.Bookmarks);

        Assert.Equal("Ctrl+F2 で今の行に印を付けます", viewModel.SidePanel.BookmarkEmptyMessage);
    }

    [Fact]
    public void AMarkedLineAppearsAsABookmarkWithItsLineNumber()
    {
        using var storage = new TemporaryStorage();
        var document = ViewModelWithThreeLines(out var viewModel);
        viewModel.SidePanel.SelectSidePanelCommand.Execute(SidePanelKind.Bookmarks);

        MarkLine(document, 2);

        Assert.Equal(2, Assert.Single(viewModel.SidePanel.Bookmarks).LineNumber);
    }

    [Fact]
    public void AMarkedLineAppearsAsABookmarkWithItsText()
    {
        using var storage = new TemporaryStorage();
        var document = ViewModelWithThreeLines(out var viewModel);
        viewModel.SidePanel.SelectSidePanelCommand.Execute(SidePanelKind.Bookmarks);

        MarkLine(document, 2);

        Assert.Equal("2 行目", Assert.Single(viewModel.SidePanel.Bookmarks).Display);
    }

    [Fact]
    public void UnmarkingALineRemovesItsBookmark()
    {
        using var storage = new TemporaryStorage();
        var document = ViewModelWithThreeLines(out var viewModel);
        viewModel.SidePanel.SelectSidePanelCommand.Execute(SidePanelKind.Bookmarks);
        MarkLine(document, 2);

        document.ToggleBookmark();

        Assert.Empty(viewModel.SidePanel.Bookmarks);
    }

    [Fact]
    public void ChoosingABookmarkMovesTheCaretToItsLine()
    {
        using var storage = new TemporaryStorage();
        var document = ViewModelWithThreeLines(out var viewModel);
        MarkLine(document, 3);
        viewModel.SidePanel.SelectSidePanelCommand.Execute(SidePanelKind.Bookmarks);
        document.CaretIndex = 0;

        viewModel.SidePanel.SelectedBookmark = viewModel.SidePanel.Bookmarks.Single();

        Assert.Equal(3, document.CurrentLine);
    }

    [Fact]
    public void AnEmptyMarkedLineShowsAPlaceholder()
    {
        using var storage = new TemporaryStorage();
        var viewModel = CreateViewModel();
        var document = LoadMarkdown(viewModel, "1 行目\n\n3 行目\n");
        viewModel.SidePanel.SelectSidePanelCommand.Execute(SidePanelKind.Bookmarks);

        MarkLine(document, 2);

        Assert.Equal("（空行）", Assert.Single(viewModel.SidePanel.Bookmarks).Display);
    }

    // ---- タブの切り替え ----

    private static (MainWindowViewModel ViewModel, DocumentViewModel First, DocumentViewModel Second) TwoOutlinedDocuments()
    {
        var viewModel = CreateViewModel();
        var first = LoadMarkdown(viewModel, "# 1 枚目\n");
        viewModel.SidePanel.SelectSidePanelCommand.Execute(SidePanelKind.Outline);
        viewModel.NewDocumentCommand.Execute(null);
        var second = viewModel.Documents.Last();
        second.Load(@"C:\sample\other.md", new TextDocumentContent("# 2 枚目\n", DocumentEncoding.Utf8, "\r\n"));
        return (viewModel, first, second);
    }

    [Fact]
    public void TheOutlineFollowsTheSelectedTab()
    {
        using var storage = new TemporaryStorage();
        var (viewModel, _, _) = TwoOutlinedDocuments();

        Assert.Equal(["2 枚目"], viewModel.SidePanel.Outline.Select(item => item.Title));
    }

    [Fact]
    public void TheOutlineReturnsWhenTheFirstTabIsSelectedAgain()
    {
        using var storage = new TemporaryStorage();
        var (viewModel, first, _) = TwoOutlinedDocuments();

        viewModel.SelectedTab = first;

        Assert.Equal(["1 枚目"], viewModel.SidePanel.Outline.Select(item => item.Title));
    }

    [Fact]
    public void ANewDocumentHasNoBookmarksOfThePreviousOne()
    {
        // 印を付けた文書から離れると、一覧は空になる。
        using var storage = new TemporaryStorage();
        var viewModel = CreateViewModel();
        var first = LoadMarkdown(viewModel, "1 行目\n2 行目\n");
        viewModel.SidePanel.SelectSidePanelCommand.Execute(SidePanelKind.Bookmarks);
        MarkLine(first, 2);

        viewModel.NewDocumentCommand.Execute(null);

        Assert.Empty(viewModel.SidePanel.Bookmarks);
    }

    /// <summary>印を付けた文書から離れても、戻れば同じ一覧が出る（購読先の張り替えが効く）。</summary>
    [Fact]
    public void MarksStayWithTheirOwnDocument()
    {
        using var storage = new TemporaryStorage();
        var viewModel = CreateViewModel();
        var first = LoadMarkdown(viewModel, "1 行目\n2 行目\n");
        viewModel.SidePanel.SelectSidePanelCommand.Execute(SidePanelKind.Bookmarks);
        MarkLine(first, 2);
        viewModel.NewDocumentCommand.Execute(null);

        viewModel.SelectedTab = first;

        Assert.Equal(2, Assert.Single(viewModel.SidePanel.Bookmarks).LineNumber);
    }

    private static DocumentViewModel LoadMarkdown(MainWindowViewModel viewModel, string text)
    {
        var document = viewModel.Documents.Single();
        document.Load(MarkdownPath, new TextDocumentContent(text, DocumentEncoding.Utf8, "\r\n"));
        return document;
    }

    private static MainWindowViewModel CreateViewModel(AppSettings? settings = null)
        => new(new EmptyDocumentFileService(), new StubDialogService(), settings);

    private sealed class StubDialogService : IEditorDialogService
    {
        public Task<IReadOnlyList<string>> PickOpenPathsAsync()
            => Task.FromResult<IReadOnlyList<string>>([]);

        public Task<string?> PickSavePathAsync(string suggestedFileName) => Task.FromResult<string?>(null);

        public Task<UnsavedDocumentDecision> ConfirmUnsavedAsync(string documentName)
            => Task.FromResult(UnsavedDocumentDecision.Discard);

        public Task ShowErrorAsync(string title, string message) => Task.CompletedTask;

        public Task<int?> PickLineNumberAsync(int currentLine, int maximumLine) => Task.FromResult<int?>(null);

        public Task<string?> PromptTextAsync(string title, string message, string initialText)
            => Task.FromResult<string?>(null);

        public Task<bool> ConfirmAsync(string title, string message) => Task.FromResult(false);

        public Task<GrepQuery?> PickGrepQueryAsync(GrepQuery initial) => Task.FromResult<GrepQuery?>(null);

        public Task CheckForUpdatesAsync(bool manually) => Task.CompletedTask;
    }
}
