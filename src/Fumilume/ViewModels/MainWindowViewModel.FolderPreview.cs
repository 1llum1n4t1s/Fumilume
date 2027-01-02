using Fumilume.Services;
namespace Fumilume.ViewModels;

public sealed partial class MainWindowViewModel
{
    private double _folderTreeWidth = 240;

    public async Task OpenFolderFileAsync(string path, bool permanent)
    {
        var batch = new OpenBatch(++_openSequence) { RecordRecent = permanent };
        await WaitForInitializationAsync();
        if (await UsablePathAsync(path) is not { } fullPath)
        {
            return;
        }

        var (responded, loaded) = await ProbeAsync(fullPath);
        if (!responded)
        {
            return;
        }

        using var work = AcceptRead(() => fullPath);
        await work.StartAsync();
        await ShowFolderFileInGateAsync(fullPath, permanent, batch, loaded);
    }

    private async Task ShowFolderFileInGateAsync(string fullPath, bool permanent, OpenBatch batch, LoadedFile? loaded)
    {
        if (!permanent && batch.Request != _openSequence)
        {
            return;
        }

        if (FindOpenFileTab(fullPath) is { } existing)
        {
            if (await RefuseOtherItemAsync(existing, fullPath))
            {
                return;
            }

            if (permanent)
            {
                existing.IsPreview = false;
                RecordRecentFile(fullPath);
                Options.Persist();
            }
            SelectOpened(existing, batch);
            return;
        }

        var previousPreview = Tabs.FirstOrDefault(tab => tab.IsPreview);
        BeginDeferMonitoredFilesRefresh();
        try
        {
            await OpenResolvedAsync(fullPath, batch, loaded);
            FinishOpening(batch);
        }
        finally
        {
            EndDeferMonitoredFilesRefresh();
        }

        if (FindOpenFileTab(fullPath) is not { } opened)
        {
            return;
        }

        opened.IsPreview = !permanent;
        if (!permanent && previousPreview is { IsPreview: true, IsPinned: false }
            && previousPreview is not DocumentViewModel { IsModified: true })
        {
            StopMacro();
            RemoveTabCore(previousPreview);
        }
    }
}
