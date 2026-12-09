using Fumilume.Models;
using Fumilume.Services;
using Fumilume.ViewModels;

namespace Fumilume.Tests;

/// <summary>設定タブを文書と同じ一覧へ並べたことで生じる境界（重複・閉じる・コマンドの可否）の検証。</summary>
[Collection(HeadlessAppCollection.Name)] // 設定の保存先を差し替えるテスト（TemporaryStorage）を、ヘッドレスの他のクラスと同じ集まりにまとめる。
public sealed class WorkspaceTabTests
{
    // ---- 設定タブを開く ----

    [Fact]
    public void SettingsOpensAsASingleTabEvenWhenOpenedTwice()
    {
        var viewModel = CreateViewModel();

        viewModel.OpenSettingsCommand.Execute(null);
        viewModel.OpenSettingsCommand.Execute(null);

        Assert.Single(viewModel.Tabs, tab => tab.IsSettingsTab);
    }

    [Fact]
    public void OpeningSettingsSelectsIt()
    {
        var viewModel = CreateViewModel();

        viewModel.OpenSettingsCommand.Execute(null);

        Assert.True(viewModel.IsSettingsSelected);
    }

    [Fact]
    public void OpeningSettingsDeselectsTheDocument()
    {
        var viewModel = CreateViewModel();

        viewModel.OpenSettingsCommand.Execute(null);

        Assert.False(viewModel.IsDocumentSelected);
    }

    [Fact]
    public void OpeningSettingsLeavesNoSelectedDocument()
    {
        var viewModel = CreateViewModel();

        viewModel.OpenSettingsCommand.Execute(null);

        Assert.Null(viewModel.SelectedDocument);
    }

    [Fact]
    public void SettingsTabSitsAfterDocumentsWhenNewOnesAreAdded()
    {
        var viewModel = CreateViewModel();

        viewModel.OpenSettingsCommand.Execute(null);
        viewModel.NewDocumentCommand.Execute(null);

        Assert.True(viewModel.Tabs[^1].IsSettingsTab);
    }

    [Fact]
    public void ANewDocumentIsAddedAlongsideTheFirstOne()
    {
        var viewModel = CreateViewModel();

        viewModel.OpenSettingsCommand.Execute(null);
        viewModel.NewDocumentCommand.Execute(null);

        Assert.Equal(2, viewModel.Tabs.Count(tab => tab.IsDocumentTab));
    }

    // ---- ピン留め ----

    /// <summary>[first, second, third, settings] を作り、third → second の順にピン留めした状態。</summary>
    private static (MainWindowViewModel ViewModel, DocumentViewModel First, DocumentViewModel Second, DocumentViewModel Third)
        PinnedSecondAndThird()
    {
        var viewModel = CreateViewModel();
        var first = viewModel.SelectedDocument!;
        viewModel.NewDocumentCommand.Execute(null);
        var second = viewModel.SelectedDocument!;
        viewModel.NewDocumentCommand.Execute(null);
        var third = viewModel.SelectedDocument!;
        viewModel.OpenSettingsCommand.Execute(null);
        third.TogglePinCommand.Execute(null);
        second.TogglePinCommand.Execute(null);
        return (viewModel, first, second, third);
    }

    [Fact]
    public void PinnedTabsMoveToTheFrontInPinningOrder()
    {
        var (viewModel, first, second, third) = PinnedSecondAndThird();

        Assert.Equal([third, second, first], viewModel.Tabs.Where(tab => !tab.IsSettingsTab));
    }

    [Fact]
    public void PinnedTabsAreMarkedPinned()
    {
        var (viewModel, _, _, _) = PinnedSecondAndThird();

        Assert.All(viewModel.Tabs.Take(2), tab => Assert.True(tab.IsPinned));
    }

    [Fact]
    public void PinnedTabsStayBeforeTheSettingsTab()
    {
        var (viewModel, _, _, _) = PinnedSecondAndThird();

        Assert.True(viewModel.Tabs[^1].IsSettingsTab);
    }

    [Fact]
    public void UnpinningATabMovesItAfterTheRemainingPinnedTabs()
    {
        var (viewModel, first, second, third) = PinnedSecondAndThird();

        third.TogglePinCommand.Execute(null);

        Assert.Equal([second, third, first], viewModel.Tabs.Where(tab => !tab.IsSettingsTab));
    }

    [Fact]
    public void UnpinningATabLeavesTheOtherPinned()
    {
        var (_, _, second, third) = PinnedSecondAndThird();

        third.TogglePinCommand.Execute(null);

        Assert.Equal((true, false), (second.IsPinned, third.IsPinned));
    }

    [Fact]
    public void AnUnpinnedTabOffersToPinAgain()
    {
        var (_, _, _, third) = PinnedSecondAndThird();

        third.TogglePinCommand.Execute(null);

        Assert.Equal("タブをピン留め", third.PinTooltip);
    }

    [Fact]
    public void UnpinningReportsItInTheStatusMessage()
    {
        var (viewModel, _, _, third) = PinnedSecondAndThird();

        third.TogglePinCommand.Execute(null);

        Assert.Contains("ピン留めを解除", viewModel.StatusMessage);
    }

    [Fact]
    public void SettingsCannotOfferPinning()
    {
        var viewModel = CreateViewModel();
        viewModel.OpenSettingsCommand.Execute(null);
        var settings = Assert.IsType<SettingsTabViewModel>(viewModel.SettingsTab);

        Assert.False(settings.CanPin);
    }

    [Fact]
    public void SettingsCannotRunThePinCommand()
    {
        var viewModel = CreateViewModel();
        viewModel.OpenSettingsCommand.Execute(null);
        var settings = Assert.IsType<SettingsTabViewModel>(viewModel.SettingsTab);

        Assert.False(settings.TogglePinCommand.CanExecute(null));
    }

    [Fact]
    public void SettingsIsNeverPinned()
    {
        var viewModel = CreateViewModel();
        viewModel.OpenSettingsCommand.Execute(null);
        var settings = Assert.IsType<SettingsTabViewModel>(viewModel.SettingsTab);

        Assert.False(settings.IsPinned);
    }

    // ---- ファイルを開く ----

    [Fact]
    public async Task APinnedEmptyDocumentIsKeptWhenAFileOpens()
    {
        var viewModel = CreateViewModel();
        var pinned = viewModel.SelectedDocument!;
        pinned.TogglePinCommand.Execute(null);

        await viewModel.OpenPathsAsync([Path.Combine(Path.GetTempPath(), "Fumilume", "opened.txt")]);

        Assert.Contains(pinned, viewModel.Documents);
    }

    [Fact]
    public async Task APinnedEmptyDocumentStaysPinnedWhenAFileOpens()
    {
        var viewModel = CreateViewModel();
        var pinned = viewModel.SelectedDocument!;
        pinned.TogglePinCommand.Execute(null);

        await viewModel.OpenPathsAsync([Path.Combine(Path.GetTempPath(), "Fumilume", "opened.txt")]);

        Assert.True(pinned.IsPinned);
    }

    [Fact]
    public async Task APinnedEmptyDocumentIsJoinedByTheOpenedFile()
    {
        var viewModel = CreateViewModel();
        viewModel.SelectedDocument!.TogglePinCommand.Execute(null);

        await viewModel.OpenPathsAsync([Path.Combine(Path.GetTempPath(), "Fumilume", "opened.txt")]);

        Assert.Equal(2, viewModel.Documents.Count());
    }

    [Fact]
    public async Task OpeningAnOpenFileSelectsItsExistingTab()
    {
        var viewModel = CreateViewModel();
        var path = Path.Combine(Path.GetTempPath(), "Fumilume", "already-open.txt");
        await viewModel.OpenPathsAsync([path]);
        var opened = viewModel.SelectedDocument!;
        viewModel.NewDocumentCommand.Execute(null);

        await viewModel.OpenPathsAsync([path.ToUpperInvariant()]);

        Assert.Same(opened, viewModel.SelectedTab);
    }

    [Fact]
    public async Task OpeningAnOpenFileUnderAnotherCaseDoesNotAddATab()
    {
        var viewModel = CreateViewModel();
        var path = Path.Combine(Path.GetTempPath(), "Fumilume", "already-open.txt");
        await viewModel.OpenPathsAsync([path]);
        viewModel.NewDocumentCommand.Execute(null);

        await viewModel.OpenPathsAsync([path.ToUpperInvariant()]);

        Assert.Single(
            viewModel.Documents,
            document => string.Equals(document.FilePath, path, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task ConcurrentOpenRequestsOpenOneTab()
    {
        var files = new BlockingFileService();
        var viewModel = new MainWindowViewModel(files, new StubDialogService());
        var path = Path.Combine(Path.GetTempPath(), "Fumilume", "concurrent.txt");
        var firstOpen = viewModel.OpenPathsAsync([path]);
        var secondOpen = viewModel.OpenPathsAsync([path]);
        files.ReleaseRead();

        await Task.WhenAll(firstOpen, secondOpen);

        Assert.Single(
            viewModel.Documents,
            document => string.Equals(document.FilePath, path, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task ConcurrentOpenRequestsSelectTheOpenedTab()
    {
        var files = new BlockingFileService();
        var viewModel = new MainWindowViewModel(files, new StubDialogService());
        var path = Path.Combine(Path.GetTempPath(), "Fumilume", "concurrent.txt");
        var firstOpen = viewModel.OpenPathsAsync([path]);
        var secondOpen = viewModel.OpenPathsAsync([path]);
        files.ReleaseRead();

        await Task.WhenAll(firstOpen, secondOpen);

        Assert.Same(
            viewModel.Documents.Single(document => string.Equals(document.FilePath, path, StringComparison.OrdinalIgnoreCase)),
            viewModel.SelectedTab);
    }

    // ---- 閉じる ----

    [Fact]
    public async Task ClosingSettingsRemovesTheSettingsTab()
    {
        var viewModel = CreateViewModel();
        viewModel.OpenSettingsCommand.Execute(null);

        await viewModel.SettingsTab!.CloseTabCommand.ExecuteAsync(null);

        Assert.DoesNotContain(viewModel.Tabs, tab => tab.IsSettingsTab);
    }

    [Fact]
    public async Task ClosingSettingsClearsTheSettingsTabReference()
    {
        var viewModel = CreateViewModel();
        viewModel.OpenSettingsCommand.Execute(null);

        await viewModel.SettingsTab!.CloseTabCommand.ExecuteAsync(null);

        Assert.Null(viewModel.SettingsTab);
    }

    [Fact]
    public async Task ClosingSettingsKeepsTheDocumentOpen()
    {
        var viewModel = CreateViewModel();
        viewModel.OpenSettingsCommand.Execute(null);

        await viewModel.SettingsTab!.CloseTabCommand.ExecuteAsync(null);

        Assert.Single(viewModel.Documents);
    }

    [Fact]
    public async Task ClosingSettingsSelectsTheDocumentAgain()
    {
        var viewModel = CreateViewModel();
        viewModel.OpenSettingsCommand.Execute(null);

        await viewModel.SettingsTab!.CloseTabCommand.ExecuteAsync(null);

        Assert.True(viewModel.IsDocumentSelected);
    }

    [Fact]
    public async Task ClosingTheLastDocumentLeavesOneEmptyDocument()
    {
        var viewModel = CreateViewModel();
        viewModel.OpenSettingsCommand.Execute(null);
        var document = viewModel.Documents.Single();

        await document.CloseTabCommand.ExecuteAsync(null);

        Assert.NotSame(document, viewModel.Documents.Single());
    }

    [Fact]
    public async Task ClosingTheLastDocumentKeepsTheSettingsTab()
    {
        var viewModel = CreateViewModel();
        viewModel.OpenSettingsCommand.Execute(null);

        await viewModel.Documents.Single().CloseTabCommand.ExecuteAsync(null);

        Assert.Contains(viewModel.Tabs, tab => tab.IsSettingsTab);
    }

    [Fact]
    public async Task ClosingSettingsDoesNotRequestToCloseTheApp()
    {
        // 設定タブは「最後のタブ」に数えない。文書が残っていれば閉じない。
        var viewModel = CreateViewModel();
        viewModel.OpenSettingsCommand.Execute(null);
        var requests = 0;
        viewModel.LastTabClosed += () => requests++;

        await viewModel.SettingsTab!.CloseTabCommand.ExecuteAsync(null);

        Assert.Equal(0, requests);
    }

    [Fact]
    public async Task ClosingTheLastContentTabRequestsToCloseTheApp()
    {
        var viewModel = CreateViewModel();
        var requests = 0;
        viewModel.LastTabClosed += () => requests++;

        await viewModel.Documents.Single().CloseTabCommand.ExecuteAsync(null);

        Assert.Equal(1, requests);
    }

    [Fact]
    public async Task ClosingTheLastContentTabWhileSettingsIsOpenKeepsTheAppAndSelectsSettings()
    {
        // 設定タブが残っているのにアプリが終了してしまう不具合の再発防止。
        var viewModel = CreateViewModel();
        viewModel.OpenSettingsCommand.Execute(null);
        viewModel.SelectedTab = viewModel.Documents.Single();
        var requests = 0;
        viewModel.LastTabClosed += () => requests++;

        await viewModel.Documents.Single().CloseTabCommand.ExecuteAsync(null);

        Assert.Equal(0, requests);
        Assert.Same(viewModel.SettingsTab, viewModel.SelectedTab);
    }

    [Fact]
    public async Task ClosingTheLastContentTabLeavesAnEmptyDocument()
    {
        // 終了の確認で取り消されても困らないよう、空文書は補っておく。
        var viewModel = CreateViewModel();

        await viewModel.Documents.Single().CloseTabCommand.ExecuteAsync(null);

        Assert.Single(viewModel.Documents);
    }

    [Fact]
    public async Task TheEmptyDocumentLeftByClosingTheLastTabIsNotKeptInTheSession()
    {
        // 控えると、次回起動でダブルクリックしたファイルの隣に空の「無題」が必ず出てしまう。
        var viewModel = CreateViewModel();

        await viewModel.Documents.Single().CloseTabCommand.ExecuteAsync(null);

        Assert.Empty(viewModel.CaptureSession().Tabs);
    }

    [Fact]
    public void AnUntouchedEmptyDocumentAloneIsNotKeptInTheSession()
    {
        var viewModel = CreateViewModel();

        Assert.Empty(viewModel.CaptureSession().Tabs);
    }

    [Fact]
    public void AnEmptyDocumentNextToAnotherTabIsStillKeptInTheSession()
    {
        var viewModel = CreateViewModel();
        viewModel.NewDocumentCommand.Execute(null);
        viewModel.Documents.Last().EditorDocument.Text = "書きかけ";

        Assert.Equal(2, viewModel.CaptureSession().Tabs.Count);
    }

    [Fact]
    public async Task ClosingOneOfSeveralTabsDoesNotRequestToCloseTheApp()
    {
        var viewModel = CreateViewModel();
        viewModel.NewDocumentCommand.Execute(null);
        var requests = 0;
        viewModel.LastTabClosed += () => requests++;

        await viewModel.Documents.First().CloseTabCommand.ExecuteAsync(null);

        Assert.Equal(0, requests);
    }

    [Fact]
    public async Task ClosingTheRemainingTabAfterAnotherRequestsToCloseTheApp()
    {
        var viewModel = CreateViewModel();
        viewModel.NewDocumentCommand.Execute(null);
        var requests = 0;
        viewModel.LastTabClosed += () => requests++;
        await viewModel.Documents.First().CloseTabCommand.ExecuteAsync(null);

        await viewModel.Documents.Single().CloseTabCommand.ExecuteAsync(null);

        Assert.Equal(1, requests);
    }

    // ---- コマンドの可否 ----

    [Fact]
    public void SaveIsDisabledWhileTheSettingsTabIsSelected()
    {
        var viewModel = CreateViewModel();

        viewModel.OpenSettingsCommand.Execute(null);

        Assert.False(viewModel.SaveCommand.CanExecute(null));
    }

    [Fact]
    public void SaveAsIsDisabledWhileTheSettingsTabIsSelected()
    {
        var viewModel = CreateViewModel();

        viewModel.OpenSettingsCommand.Execute(null);

        Assert.False(viewModel.SaveAsCommand.CanExecute(null));
    }

    [Fact]
    public void GoToLineIsDisabledWhileTheSettingsTabIsSelected()
    {
        var viewModel = CreateViewModel();

        viewModel.OpenSettingsCommand.Execute(null);

        Assert.False(viewModel.GoToLineCommand.CanExecute(null));
    }

    [Fact]
    public void UndoIsDisabledWhileTheSettingsTabIsSelected()
    {
        var viewModel = CreateViewModel();

        viewModel.OpenSettingsCommand.Execute(null);

        Assert.False(viewModel.UndoCommand.CanExecute(null));
    }

    [Fact]
    public void SelectingADocumentAgainEnablesSave()
    {
        var viewModel = CreateViewModel();
        var document = viewModel.Documents.Single();
        viewModel.OpenSettingsCommand.Execute(null);

        viewModel.SelectedTab = document;

        Assert.True(viewModel.SaveCommand.CanExecute(null));
    }

    [Fact]
    public void SelectingADocumentAgainEnablesGoToLine()
    {
        var viewModel = CreateViewModel();
        var document = viewModel.Documents.Single();
        viewModel.OpenSettingsCommand.Execute(null);

        viewModel.SelectedTab = document;

        Assert.True(viewModel.GoToLineCommand.CanExecute(null));
    }

    [Fact]
    public void SelectingADocumentAgainRestoresTheSelectedDocument()
    {
        var viewModel = CreateViewModel();
        var document = viewModel.Documents.Single();
        viewModel.OpenSettingsCommand.Execute(null);

        viewModel.SelectedTab = document;

        Assert.Same(document, viewModel.SelectedDocument);
    }

    // ---- 設定・タイトル ----

    [Fact]
    public void WordWrapIsWrittenThroughToTheSettingsObject()
    {
        using var storage = new TemporaryStorage();
        var settings = new AppSettings();
        var viewModel = CreateViewModel(settings);

        viewModel.Options.WordWrap = true;

        Assert.True(settings.WordWrap);
    }

    [Fact]
    public void ATooSmallUiFontSizeIsRoundedUpToTheMinimum()
    {
        using var storage = new TemporaryStorage();
        var settings = new AppSettings();
        var viewModel = CreateViewModel(settings);

        viewModel.Options.UiFontSize = 1;

        Assert.Equal(8, settings.UiFontSize);
    }

    [Fact]
    public void ATooLargeEditorFontSizeIsRoundedDownToTheMaximum()
    {
        using var storage = new TemporaryStorage();
        var settings = new AppSettings();
        var viewModel = CreateViewModel(settings);

        viewModel.Options.EditorFontSize = 999;

        Assert.Equal(48, settings.FontSize);
    }

    [Fact]
    public void TheRoundedUiFontSizeIsSavedToDisk()
    {
        using var storage = new TemporaryStorage();
        var viewModel = CreateViewModel(new AppSettings());

        viewModel.Options.UiFontSize = 1;

        Assert.Equal(8, SettingsService.Load().UiFontSize);
    }

    [Fact]
    public void TheRoundedEditorFontSizeIsSavedToDisk()
    {
        using var storage = new TemporaryStorage();
        var viewModel = CreateViewModel(new AppSettings());

        viewModel.Options.EditorFontSize = 999;

        Assert.Equal(48, SettingsService.Load().FontSize);
    }

    [Fact]
    public void TabTitleFollowsTheDocumentDirtyMarker()
    {
        var viewModel = CreateViewModel();
        var document = viewModel.Documents.Single();

        document.Text = "変更";

        Assert.Equal(document.DisplayTitle, document.TabTitle);
    }

    [Fact]
    public void ADirtyDocumentTitleCarriesTheMarker()
    {
        var viewModel = CreateViewModel();
        var document = viewModel.Documents.Single();

        document.Text = "変更";

        Assert.Contains("●", document.TabTitle);
    }

    // ---- 関連付け ----

    /// <summary>
    /// 関連付けは別ダイアログをやめて設定タブへ直接並べた。一覧が
    /// <see cref="FileAssociationService.SupportedTypes"/> と 1 対 1 で対応していないと、
    /// トグルの位置と実際に書き換わる拡張子がずれる。
    ///
    /// トグルの操作そのものは実レジストリを書き換えてしまうため、ここでは検証しない。
    /// </summary>
    [Fact]
    public void AssociationRowsMirrorTheSupportedExtensions()
    {
        var viewModel = CreateViewModel();
        viewModel.OpenSettingsCommand.Execute(null);
        var settingsTab = Assert.IsType<SettingsTabViewModel>(viewModel.SettingsTab);

        Assert.Equal(
            FileAssociationService.SupportedTypes.Select(type => type.Extension),
            settingsTab.Associations.Select(item => item.Extension));
    }

    [Fact]
    public void AssociationRowsMirrorTheSupportedDescriptions()
    {
        var viewModel = CreateViewModel();
        viewModel.OpenSettingsCommand.Execute(null);
        var settingsTab = Assert.IsType<SettingsTabViewModel>(viewModel.SettingsTab);

        Assert.Equal(
            FileAssociationService.SupportedTypes.Select(type => type.Description),
            settingsTab.Associations.Select(item => item.Description));
    }

    private static MainWindowViewModel CreateViewModel(AppSettings? settings = null)
        => new(new EmptyDocumentFileService(), new StubDialogService(), settings);

    private sealed class BlockingFileService : IDocumentFileService
    {
        private readonly TaskCompletionSource<TextDocumentContent> _read = new();

        public Task<TextDocumentContent> ReadAsync(
            string path,
            CancellationToken cancellationToken = default)
            => _read.Task;

        public Task WriteAsync(
            string path,
            TextDocumentContent content,
            bool createBackup = false,
            CancellationToken cancellationToken = default)
            => Task.CompletedTask;

        public void ReleaseRead()
            => _read.SetResult(new TextDocumentContent(string.Empty, DocumentEncoding.Utf8, Environment.NewLine));
    }

    private sealed class StubDialogService : IEditorDialogService
    {
        public Task<IReadOnlyList<string>> PickOpenPathsAsync()
            => Task.FromResult<IReadOnlyList<string>>([]);

        public Task<string?> PickSavePathAsync(string suggestedFileName) => Task.FromResult<string?>(null);

        public Task<UnsavedDocumentDecision> ConfirmUnsavedAsync(string documentName)
            => Task.FromResult(UnsavedDocumentDecision.Discard);

        public Task ShowErrorAsync(string title, string message) => Task.CompletedTask;

        public Task<int?> PickLineNumberAsync(int currentLine, int maximumLine) => Task.FromResult<int?>(null);

        public Task<string?> PromptTextAsync(string title, string message, string initialText) => Task.FromResult<string?>(null);

        public Task<bool> ConfirmAsync(string title, string message) => Task.FromResult(true);

        public Task<GrepQuery?> PickGrepQueryAsync(GrepQuery initial) => Task.FromResult<GrepQuery?>(null);

        public Task CheckForUpdatesAsync(bool manually) => Task.CompletedTask;
    }
}
