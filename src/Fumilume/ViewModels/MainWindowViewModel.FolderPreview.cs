namespace Fumilume.ViewModels;

public sealed partial class MainWindowViewModel
{
    // 旧セッションの値を往復させるだけで、現行のレイアウトには使わない。
    private double _folderTreeWidth = 240;

    /// <summary>既存の直列オープン経路へ接続し、読込成功後にのみ以前の一時タブを置換する。</summary>
    public async Task OpenFolderFileAsync(string path, bool permanent)
    {
        await WaitForInitializationAsync();
        await _openPathsGate.WaitAsync();
        try
        {
            var fullPath = Path.GetFullPath(path);
            if (FindOpenFileTab(fullPath) is { } existing)
            {
                if (permanent)
                {
                    existing.IsPreview = false;
                    RecordRecentFile(fullPath);
                    Options.Persist();
                }
                SelectedTab = existing;
                return;
            }

            var previousPreview = Tabs.FirstOrDefault(tab => tab.IsPreview);
            // 一時タブ（シングルクリックの下見）は履歴へ記録しない。
            await OpenPathsCoreAsync([fullPath], recordRecent: permanent);
            if (FindOpenFileTab(fullPath) is not { } opened)
            {
                return;
            }

            opened.IsPreview = !permanent;
            if (!permanent && previousPreview is { IsPreview: true, IsPinned: false }
                && previousPreview is not DocumentViewModel { IsModified: true })
            {
                // 変更のある文書は上の条件で除いており、確認は出ない（ゲート内から呼べる）。閉じた履歴にも残さない。
                await CloseTabCoreAsync(previousPreview, recordClosed: false);
            }
        }
        finally
        {
            _openPathsGate.Release();
        }
    }
}
