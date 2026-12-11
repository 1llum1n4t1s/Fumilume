using Fumilume.Services;

namespace Fumilume.ViewModels;

/// <summary>
/// 開いたファイルの履歴（文書ツールバーの履歴ボタンのメニュー）。閉じたタブの履歴と違い、
/// 開いた時点で記録して settings.json へ保存し、次回起動後も辿れるようにする。
/// </summary>
public sealed partial class MainWindowViewModel
{
    private const string ClearRecentFilesHeader = "履歴を消去";

    /// <summary>開いたファイルの履歴（新しい順、最大 <see cref="AppSettingsDefaults.MaximumRecentFiles"/> 件）。</summary>
    public IReadOnlyList<string> RecentFilePaths => Options.Settings.RecentFiles.ToArray();

    /// <summary>履歴の先頭へ記録する（保存はしない）。既にあれば先頭へ移す。</summary>
    private void RecordRecentFile(string fullPath, bool record = true)
    {
        if (!record)
        {
            return;
        }

        var list = Options.Settings.RecentFiles;
        list.RemoveAll(item => FileNameRules.ArePathsEqual(item, fullPath));
        list.Insert(0, fullPath);
        if (list.Count > AppSettingsDefaults.MaximumRecentFiles)
        {
            list.RemoveRange(AppSettingsDefaults.MaximumRecentFiles, list.Count - AppSettingsDefaults.MaximumRecentFiles);
        }
    }

    /// <summary>履歴のファイルを開く。ディスク上に無いものは履歴から外して通知する。</summary>
    public async Task OpenRecentFileAsync(string path)
    {
        if (!File.Exists(path))
        {
            Options.Settings.RecentFiles.RemoveAll(item => FileNameRules.ArePathsEqual(item, path));
            Options.Persist();
            StatusMessage = $"{Path.GetFileName(path)} が見つからないため履歴から外しました";
            return;
        }

        await OpenPathsAsync([path]);
    }

    /// <summary>履歴をすべて消す。</summary>
    public void ClearRecentFiles()
    {
        if (Options.Settings.RecentFiles.Count == 0)
        {
            return;
        }

        Options.Settings.RecentFiles.Clear();
        Options.Persist();
        StatusMessage = "開いたファイルの履歴を消去しました";
    }

    /// <summary>履歴ボタンのメニュー。項目名はファイル名、ツールチップは絶対パス。</summary>
    public IReadOnlyList<ContextMenuEntry> BuildRecentFilesMenu()
    {
        var paths = RecentFilePaths;
        if (paths.Count == 0)
        {
            return [Item(NoneHeader, () => Task.CompletedTask, false)];
        }

        return
        [
            .. paths.Select(path => Item(RecentFileHeader(path), () => OpenRecentFileAsync(path), toolTip: path)),
            ContextMenuEntry.Separator,
            Item(ClearRecentFilesHeader, ClearRecentFiles),
        ];
    }

    /// <summary>ファイル名と親フォルダ名を並べ、同名ファイルを見分けられるようにする。</summary>
    private static string RecentFileHeader(string path)
    {
        var folder = Path.GetFileName(Path.GetDirectoryName(path) ?? string.Empty);
        var name = Path.GetFileName(path);
        // MenuItem の Header は "_" をアクセスキーとして扱うため重ねて逃がす。
        var header = string.IsNullOrEmpty(folder) ? name : $"{name}  —  {folder}";
        return header.Replace("_", "__", StringComparison.Ordinal);
    }

    /// <summary>改名・移動・削除に合わせて履歴を付け替える（削除されたものは外す）。変えたら true。</summary>
    private bool RemapRecentFiles(IReadOnlyList<ShellTransfer> changes)
    {
        var list = Options.Settings.RecentFiles;
        var rebuilt = new List<string>(list.Count);
        var changed = false;
        foreach (var path in list)
        {
            var mapped = path;
            if (TryRebase(path, changes, out var rebased))
            {
                changed = true;
                if (rebased.Length == 0)
                {
                    continue;
                }

                mapped = rebased;
            }

            if (!rebuilt.Any(item => FileNameRules.ArePathsEqual(item, mapped)))
            {
                rebuilt.Add(mapped);
            }
        }

        if (changed)
        {
            Options.Settings.RecentFiles = rebuilt;
        }

        return changed;
    }
}
