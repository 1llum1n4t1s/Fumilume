using Fumilume.Services;

namespace Fumilume.ViewModels;

public sealed partial class MainWindowViewModel
{
    private enum SaveOutcome
    {
        Saved,
        Unneeded,
        Gone,
        Stopped,
    }

    internal WorkOrder Order { get; } = new();

    private void Announce(string? previous, string? next)
    {
        if (next is not null)
        {
            StatusMessage = next;
        }
        else if (string.Equals(StatusMessage, previous, StringComparison.Ordinal))
        {
            StatusMessage = string.Empty;
        }
    }

    private Work AcceptSave(DocumentViewModel document, bool saveAs)
    {
        document.IsPreview = false;
        return Order.Accept(
            saveAs ? WorkKind.SaveAs : WorkKind.Save,
            $"{document.DisplayName} の保存",
            document,
            () => saveAs ? [] : PathOf(document),
            withBackup: () => Options.CreateBackupOnSave,
            companions: _files.BackupPathsAsync,
            notice: _ => $"{document.DisplayName} の保存は、実行中のファイル操作の完了を待っています");
    }

    private Work AcceptReload(DocumentViewModel document)
        => Order.Accept(WorkKind.Reload, $"{document.DisplayName} の開き直し", document, () => PathOf(document));

    private Work AcceptRead(Func<string?> path, DocumentViewModel? document = null)
        => Order.Accept(WorkKind.Read, "読み込み", document, () => path() is { } current ? [current] : []);

    private static IEnumerable<string> PathOf(DocumentViewModel document)
        => document.FilePath is { } path ? [path] : [];

    private async Task<(int Done, bool Stopped)> RunInTurnsAsync(
        IReadOnlyList<DocumentViewModel> documents,
        Func<DocumentViewModel, Work> accept,
        Func<DocumentViewModel, Work, Task<SaveOutcome>> run)
    {
        var works = documents.Select(accept).ToArray();
        var started = new List<Task<SaveOutcome>>();
        var stopped = false;

        async Task<SaveOutcome> RunOneAsync(int index)
        {
            using var work = works[index];
            var outcome = SaveOutcome.Stopped;
            try
            {
                outcome = await run(documents[index], work);
            }
            finally
            {
                if (outcome == SaveOutcome.Stopped)
                {
                    stopped = true;
                    Order.WithdrawNotStarted(works[(index + 1)..].Where(later => !later.Joined));
                }
            }

            return outcome;
        }

        try
        {
            for (var index = 0; index < works.Length; index++)
            {
                if (stopped && !works[index].Joined)
                {
                    continue;
                }

                if (!Tabs.Contains(documents[index]))
                {
                    works[index].Dispose();
                    continue;
                }

                var task = RunOneAsync(index);
                started.Add(task);
                await Task.WhenAny(task, works[index].Blocked);
            }

            var outcomes = await Task.WhenAll(started);
            return (
                outcomes.Count(outcome => outcome is SaveOutcome.Saved or SaveOutcome.Unneeded),
                outcomes.Contains(SaveOutcome.Stopped));
        }
        finally
        {
            Array.ForEach(works, work => work.Dispose());
        }
    }
}
