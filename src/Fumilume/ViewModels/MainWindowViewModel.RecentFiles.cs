using Fumilume.Services;

namespace Fumilume.ViewModels;

public sealed partial class MainWindowViewModel
{
    private const string ClearRecentFilesHeader = "履歴を消去";

    public IReadOnlyList<string> RecentFilePaths => Options.Settings.RecentFiles.ToArray();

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

    public async Task OpenRecentFileAsync(string path)
    {
        if (!await _files.FileExistsAsync(path))
        {
            if (Path.GetDirectoryName(path) is { } parent && !await _files.DirectoryExistsAsync(parent))
            {
                StatusMessage = $"{Path.GetFileName(path)} が見つからないため開けません";
                return;
            }

            Options.Settings.RecentFiles.RemoveAll(item => FileNameRules.ArePathsEqual(item, path));
            Options.Persist();
            StatusMessage = $"{Path.GetFileName(path)} が見つからないため履歴から外しました";
            return;
        }

        await OpenPathsAsync([path]);
    }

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

    private static string RecentFileHeader(string path)
    {
        var folder = Path.GetFileName(Path.GetDirectoryName(path) ?? string.Empty);
        var name = Path.GetFileName(path);
        var header = string.IsNullOrEmpty(folder) ? name : $"{name}  —  {folder}";
        return header.Replace("_", "__", StringComparison.Ordinal);
    }

    private bool RemapRecentFiles(PathRemap remap)
    {
        var list = Options.Settings.RecentFiles;
        var rebuilt = new List<string>(list.Count);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var changed = false;
        foreach (var path in list)
        {
            var mapped = path;
            if (remap.TryFollow(path, out var rebased))
            {
                changed = true;
                if (rebased.Length == 0)
                {
                    continue;
                }

                mapped = rebased;
            }

            if (seen.Add(FileNameRules.NormalizePath(mapped)))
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
