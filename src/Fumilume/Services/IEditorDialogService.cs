namespace Fumilume.Services;

public enum UnsavedDocumentDecision
{
    Save,
    Discard,
    Cancel,
}

public interface IEditorDialogService
{
    Task<IReadOnlyList<string>> PickOpenPathsAsync();

    Task<string?> PickFolderPathAsync() => Task.FromResult<string?>(null);

    Task<string?> PickSavePathAsync(string suggestedFileName);

    Task<UnsavedDocumentDecision> ConfirmUnsavedAsync(string documentName);

    async Task<UnsavedDocumentDecision?> ConfirmUnsavedAsync(Func<string> documentName, Func<bool> stillNeeded)
        => stillNeeded() ? await ConfirmUnsavedAsync(documentName()) : null;

    Task ShowErrorAsync(string title, string message);

    Task<int?> PickLineNumberAsync(int currentLine, int maximumLine);

    Task<int?> PickPageNumberAsync(int currentPage, int maximumPage)
        => PickLineNumberAsync(currentPage, maximumPage);

    Task<string?> PromptTextAsync(string title, string message, string initialText);

    Task<bool> ConfirmAsync(string title, string message);

    async Task<bool?> ConfirmAsync(string title, string message, Func<bool> stillNeeded)
        => stillNeeded() ? await ConfirmAsync(title, message) : null;

    Task<bool> ConfirmDiscardUnseenAsync(int? count) => Task.FromResult(false);

    async Task<bool?> ConfirmDiscardUnseenAsync(Func<int?> count, Func<bool> stillNeeded)
        => stillNeeded() ? await ConfirmDiscardUnseenAsync(count()) : null;

    Task<GrepQuery?> PickGrepQueryAsync(GrepQuery initial);

    Task CheckForUpdatesAsync(bool manually);

    Task CopyTextAsync(string text) => throw new NotSupportedException("クリップボードを利用できません。");
}
