using Fumilume.Models;
using Fumilume.Services;
using Fumilume.ViewModels;

namespace Fumilume.Tests;

/// <summary>
/// 件数の上限（<see cref="OutlineService.MaximumItems"/>）に達しているアウトラインを、本文の編集が壊さないこと。
/// 見出しの拾い方と上限そのものは <see cref="OutlineServiceTests"/>、パネルの切替と追随は
/// <see cref="SidePanelTests"/> が見るので、ここでは上限をまたぐ編集の 2 通りだけを見る。
/// </summary>
public sealed class OutlinePanelEditingTests
{
    private const string Path = @"C:\sample\outline.md";

    private static string Source() => string.Concat(
        Enumerable.Range(0, OutlineService.MaximumItems + 100).Select(index => $"# Item{index}\r\n"));

    private static (MainWindowViewModel ViewModel, DocumentViewModel Document) OpenOutline(string text)
    {
        var viewModel = new MainWindowViewModel(new EmptyDocumentFileService(), new StubDialogService());
        var document = viewModel.Documents.Single();
        document.Load(Path, new TextDocumentContent(text, DocumentEncoding.Utf8, "\r\n"));
        viewModel.SidePanel.SelectSidePanelCommand.Execute(SidePanelKind.Outline);
        return (viewModel, document);
    }

    [Fact]
    public void AnEditAfterTheLimitLeavesTheOutlineUntouchedAndUndoRestoresTheText()
    {
        using var storage = new TemporaryStorage();
        var text = Source();
        var (viewModel, document) = OpenOutline(text);
        var original = viewModel.SidePanel.Outline.ToArray();
        var replacements = 0;
        viewModel.SidePanel.Outline.CollectionChanged += (_, _) => replacements++;

        document.EditorDocument.Insert(document.EditorDocument.TextLength, " ");
        var afterTheEdit = viewModel.SidePanel.Outline.ToArray();
        document.EditorDocument.UndoStack.Undo();

        Assert.Equal(original, afterTheEdit);
        Assert.Equal(0, replacements);
        Assert.Equal(text, document.Text);
    }

    [Fact]
    public void AnEditBeforeTheLimitPushesTheLastHeadingOutOfTheList()
    {
        using var storage = new TemporaryStorage();
        var (viewModel, document) = OpenOutline(Source());

        document.EditorDocument.Insert(0, "# New\r\n");

        var outline = viewModel.SidePanel.Outline;
        Assert.Equal(
            (OutlineService.MaximumItems, new OutlineItem(1, "New", 1), new OutlineItem(1, "Item1998", 2000)),
            (outline.Count, outline[0], outline[^1]));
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

        public Task<string?> PromptTextAsync(string title, string message, string initialText)
            => Task.FromResult<string?>(null);

        public Task<bool> ConfirmAsync(string title, string message) => Task.FromResult(false);

        public Task<GrepQuery?> PickGrepQueryAsync(GrepQuery initial) => Task.FromResult<GrepQuery?>(null);

        public Task CheckForUpdatesAsync(bool manually) => Task.CompletedTask;
    }
}
