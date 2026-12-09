using Fumilume.Services;
using Fumilume.ViewModels;

namespace Fumilume.Tests;

/// <summary>
/// 保存したマクロとコマンドパレットの接続。壊れた保存でもパレットと編集が使えること。
/// 保存の読み込み規則は <see cref="MacroStoreTests"/>、実ウィンドウでの表示は
/// <see cref="GogoMacroE2ETests"/> が見るので、ここでは画面なしの見え方と再生だけを確かめる。
/// </summary>
public sealed class MacroPaletteTests
{
    private static MainWindowViewModel CreateViewModel()
        => new(
            new EmptyDocumentFileService(),
            new StubDialogService(),
            new AppSettings { CheckUpdatesOnStartup = false, RestoreSession = false });

    /// <summary>読み込めない保存があっても、パレットは開いて閉じられ、組み込みのコマンドで編集できる。</summary>
    [Theory]
    [InlineData("null")]
    [InlineData("{\"Macros\":null}")]
    [InlineData("{\"Macros\":[null]}")]
    [InlineData("{\"Macros\":[{\"Name\":\"破損\",\"Steps\":null}]}")]
    [InlineData("{\"Macros\":[{\"Name\":\"破損\",\"Steps\":[null]}]}")]
    [InlineData("{\"Macros\":[{\"Name\":\"破損\",\"Steps\":[{\"Kind\":\"InsertText\",\"Text\":null}]}]}")]
    [InlineData("{\"Macros\":[{\"Name\":\"途中まで有効\",\"Steps\":[{\"Kind\":\"InsertText\",\"Text\":\"混入\"}]},{\"Name\":\"破損\",\"Steps\":[null]}]}")]
    [InlineData("{\"Macros\":{}}")]
    [InlineData("{\"Macros\":[{\"Name\":\"破損\",\"Steps\":{}}]}")]
    public async Task InvalidLibraryLeavesPaletteAndEditingUsable(string json)
    {
        using var storage = new TemporaryStorage();
        var file = Path.Combine(storage.Path, "macros.json");
        File.WriteAllText(file, json);
        var viewModel = CreateViewModel();
        var document = viewModel.Documents.Single();
        document.Text = "abc";
        document.SelectionStart = 0;
        document.SelectionLength = 3;

        viewModel.OpenCommandPaletteCommand.Execute(null);
        var macrosInThePalette = viewModel.SavedMacros.Count;
        var opened = viewModel.IsCommandPaletteOpen;
        viewModel.CloseCommandPaletteCommand.Execute(null);
        var closed = !viewModel.IsCommandPaletteOpen;
        viewModel.OpenCommandPaletteCommand.Execute(null);
        viewModel.SelectedPaletteCommand = viewModel.CommandPaletteResults.Single(entry => entry.Title == "大文字");
        await viewModel.RunSelectedPaletteCommandCommand.ExecuteAsync(null);

        Assert.Equal((0, true, true), (macrosInThePalette, opened, closed));
        Assert.False(viewModel.IsCommandPaletteOpen);
        Assert.Equal("ABC", document.Text);
        Assert.Equal(json, File.ReadAllText(file));
    }

    [Fact]
    public async Task AValidLibraryIsFilteredByNameRunsAndUndoesAsOneEdit()
    {
        using var storage = new TemporaryStorage();
        Assert.True(MacroStore.Save(new MacroLibrary
        {
            Macros =
            [
                new KeyboardMacro { Name = "保存00", Steps = [new MacroStep { Kind = MacroStepKind.InsertText, Text = "復元" }] },
                new KeyboardMacro { Name = "保存01", Steps = [new MacroStep { Kind = MacroStepKind.InsertText, Text = "別" }] },
            ],
        }));
        var viewModel = CreateViewModel();
        var document = viewModel.Documents.Single();
        viewModel.OpenCommandPaletteCommand.Execute(null);

        viewModel.CommandPaletteQuery = "保存00";
        viewModel.SelectedPaletteCommand = Assert.Single(viewModel.CommandPaletteResults);
        await viewModel.RunSelectedPaletteCommandCommand.ExecuteAsync(null);
        var played = document.Text;
        document.EditorDocument.UndoStack.Undo();

        Assert.Equal("復元", played);
        Assert.Equal(string.Empty, document.Text);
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
