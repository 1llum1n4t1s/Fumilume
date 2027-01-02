using Fumilume.Services;

namespace Fumilume.ViewModels;

public sealed partial class MainWindowViewModel
{
    private const int ClosedTabHistoryLimit = 25;
    private const int ClosedTabMenuLimit = 10;

    private readonly List<string> _closedTabPaths = [];

    public IReadOnlyList<string> RecentClosedTabPaths => _closedTabPaths.Take(ClosedTabMenuLimit).ToArray();

    public Task ReopenClosedTabAsync()
        => _closedTabPaths.Count == 0 ? Task.CompletedTask : ReopenClosedTabAsync(_closedTabPaths[0]);

    public async Task ReopenClosedTabAsync(string path)
    {
        var entry = _closedTabPaths.FirstOrDefault(item => FileNameRules.ArePathsEqual(item, path));
        if (entry is null)
        {
            return;
        }

        var position = _closedTabPaths.IndexOf(entry);
        _closedTabPaths.RemoveAt(position);
        if (!await _files.FileExistsAsync(entry))
        {
            StatusMessage = $"{Path.GetFileName(entry)} が見つからないため開けません";
            return;
        }

        await OpenPathsAsync([entry]);
        if (FindOpenFileTab(entry) is null
            && !_closedTabPaths.Any(item => FileNameRules.ArePathsEqual(item, entry)))
        {
            _closedTabPaths.Insert(Math.Min(position, _closedTabPaths.Count), entry);
        }
    }

    private void RecordClosedTab(string path)
    {
        _closedTabPaths.RemoveAll(item => FileNameRules.ArePathsEqual(item, path));
        _closedTabPaths.Insert(0, path);
        if (_closedTabPaths.Count > ClosedTabHistoryLimit)
        {
            _closedTabPaths.RemoveRange(ClosedTabHistoryLimit, _closedTabPaths.Count - ClosedTabHistoryLimit);
        }
    }

    private void RemapClosedTabPaths(PathRemap remap)
    {
        var remapped = new List<string>(_closedTabPaths.Count);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in _closedTabPaths)
        {
            var mapped = remap.TryFollow(entry, out var rebased) && rebased.Length > 0 ? rebased : entry;
            if (seen.Add(FileNameRules.NormalizePath(mapped)))
            {
                remapped.Add(mapped);
            }
        }

        _closedTabPaths.Clear();
        _closedTabPaths.AddRange(remapped);
    }

    internal static string? GetTabFilePath(WorkspaceTabViewModel tab) => tab switch
    {
        DocumentViewModel document => document.FilePath,
        PdfDocumentViewModel pdf => pdf.FilePath,
        _ => null,
    };

    public void NewTabBelow(WorkspaceTabViewModel tab)
    {
        var pinnedCount = PinnedCount();
        var anchor = Tabs.IndexOf(tab);
        NewDocument();
        var created = SelectedTab!;
        var target = Math.Min(Math.Max(anchor + 1, pinnedCount), Tabs.IndexOf(created));
        MoveTab(created, target);
    }

    public void TogglePinTab(WorkspaceTabViewModel tab)
    {
        if (tab.CanPin)
        {
            tab.IsPinned = !tab.IsPinned;
        }
    }

    public bool CanPinAllTabs() => Tabs.Any(CanBePinned);

    public bool CanPinTabsAbove(WorkspaceTabViewModel tab) => TabsAbove(tab).Any(CanBePinned);

    public bool CanPinTabsBelow(WorkspaceTabViewModel tab) => TabsBelow(tab).Any(CanBePinned);

    public bool CanUnpinAllTabs() => Tabs.Any(tab => tab.IsPinned && !tab.IsSettingsTab);

    public void PinAllTabs() => PinTabs(Tabs.ToArray());

    public void PinTabsAbove(WorkspaceTabViewModel tab) => PinTabs(TabsAbove(tab));

    public void PinTabsBelow(WorkspaceTabViewModel tab) => PinTabs(TabsBelow(tab));

    public void UnpinAllTabs()
    {
        var pinned = Tabs.Where(tab => tab.IsPinned && !tab.IsSettingsTab).Reverse().ToArray();
        foreach (var tab in pinned)
        {
            tab.IsPinned = false;
        }

        StatusMessage = $"{pinned.Length:N0} 件のピン留めを解除しました";
    }

    private static bool CanBePinned(WorkspaceTabViewModel tab) => tab.CanPin && !tab.IsPinned;

    private void PinTabs(IReadOnlyList<WorkspaceTabViewModel> candidates)
    {
        var targets = candidates.Where(CanBePinned).ToArray();
        foreach (var tab in targets)
        {
            tab.IsPinned = true;
        }

        StatusMessage = $"{targets.Length:N0} 件のタブをピン留めしました";
    }

    public bool CanCloseTabsBelow(WorkspaceTabViewModel tab) => TabsBelow(tab).Any(IsClosableInBulk);

    public bool CanCloseTabsAbove(WorkspaceTabViewModel tab) => TabsAbove(tab).Any(IsClosableInBulk);

    public bool CanCloseOtherTabs(WorkspaceTabViewModel tab)
        => Tabs.Any(item => !ReferenceEquals(item, tab) && IsClosableInBulk(item));

    public bool CanCloseUnpinnedTabs() => Tabs.Any(tab => !tab.IsSettingsTab && IsClosableInBulk(tab));

    public Task CloseTabsBelowAsync(WorkspaceTabViewModel tab) => CloseTabsInOrderAsync(TabsBelow(tab));

    public Task CloseTabsAboveAsync(WorkspaceTabViewModel tab) => CloseTabsInOrderAsync(TabsAbove(tab));

    public Task CloseOtherTabsAsync(WorkspaceTabViewModel tab)
        => CloseTabsInOrderAsync(Tabs.Where(item => !ReferenceEquals(item, tab)).ToArray());

    public Task CloseUnpinnedTabsAsync()
        => CloseTabsInOrderAsync(Tabs.Where(tab => !tab.IsSettingsTab).ToArray());

    private static bool IsClosableInBulk(WorkspaceTabViewModel tab) => !tab.IsPinned;

    private async Task CloseTabsInOrderAsync(IReadOnlyList<WorkspaceTabViewModel> candidates)
    {
        var closed = 0;
        foreach (var tab in candidates.Where(IsClosableInBulk))
        {
            if (!Tabs.Contains(tab) || _closingTabs.Contains(tab))
            {
                continue;
            }

            await CloseTabCoreAsync(tab, recordClosed: true);
            if (Tabs.Contains(tab))
            {
                StatusMessage = $"{closed:N0} 件のタブを閉じ、残りを中止しました";
                return;
            }

            closed++;
        }

        StatusMessage = $"{closed:N0} 件のタブを閉じました";
    }

    public bool CanReloadAllTabs() => Tabs.Any(CanReloadTab);

    public bool CanReloadTabsAbove(WorkspaceTabViewModel tab) => TabsAbove(tab).Any(CanReloadTab);

    public bool CanReloadTabsBelow(WorkspaceTabViewModel tab) => TabsBelow(tab).Any(CanReloadTab);

    public Task ReloadAllTabsAsync() => ReloadTabsAsync(Tabs.ToArray());

    public Task ReloadTabsAboveAsync(WorkspaceTabViewModel tab) => ReloadTabsAsync(TabsAbove(tab));

    public Task ReloadTabsBelowAsync(WorkspaceTabViewModel tab) => ReloadTabsAsync(TabsBelow(tab));

    private static bool CanReloadTab(WorkspaceTabViewModel tab) => tab is DocumentViewModel { FilePath: not null };

    private async Task ReloadTabsAsync(IReadOnlyList<WorkspaceTabViewModel> candidates)
    {
        var documents = candidates.Where(CanReloadTab).Cast<DocumentViewModel>()
            .Where(document => !Order.HasPending(document, WorkKind.Reload))
            .ToArray();
        if (documents.Length == 0)
        {
            return;
        }

        var (reloaded, stopped) = await RunInTurnsAsync(
            documents,
            AcceptReload,
            ReloadDocumentAsync);
        StatusMessage = stopped
            ? $"{reloaded:N0} 件を開き直し、残りを中止しました"
            : $"{reloaded:N0} 件の文書を開き直しました";
    }

    public bool CanMoveTabToStart(WorkspaceTabViewModel tab)
        => !tab.IsSettingsTab && Tabs.IndexOf(tab) > GroupStart(tab);

    public bool CanMoveTabToEnd(WorkspaceTabViewModel tab)
        => !tab.IsSettingsTab && Tabs.IndexOf(tab) is var index and >= 0 && index < GroupEnd(tab);

    public void MoveTabToStart(WorkspaceTabViewModel tab)
    {
        if (CanMoveTabToStart(tab))
        {
            MoveTab(tab, GroupStart(tab));
        }
    }

    public void MoveTabToEnd(WorkspaceTabViewModel tab)
    {
        if (CanMoveTabToEnd(tab))
        {
            MoveTab(tab, GroupEnd(tab));
        }
    }

    public bool CanMoveTabTo(WorkspaceTabViewModel tab, int index)
        => !tab.IsSettingsTab && Tabs.IndexOf(tab) is var current and >= 0 && ClampToGroup(tab, index) != current;

    public void MoveTabTo(WorkspaceTabViewModel tab, int index)
    {
        if (CanMoveTabTo(tab, index))
        {
            MoveTab(tab, ClampToGroup(tab, index));
        }
    }

    private int ClampToGroup(WorkspaceTabViewModel tab, int index)
        => Math.Clamp(index, GroupStart(tab), Math.Max(GroupStart(tab), GroupEnd(tab)));

    public bool CanSortTabs() => Tabs.Count(tab => !tab.IsSettingsTab) > 1;

    public void SortTabsByName()
        => ApplyTabOrder(group => group.OrderBy(TabNameOf, StringComparer.OrdinalIgnoreCase));

    public void SortTabsByPath()
        => ApplyTabOrder(group => group
            .OrderBy(tab => GetTabFilePath(tab) is null)
            .ThenBy(tab => GetTabFilePath(tab) ?? TabNameOf(tab), StringComparer.OrdinalIgnoreCase));

    public void ReverseTabOrder() => ApplyTabOrder(group => group.Reverse());

    private static string TabNameOf(WorkspaceTabViewModel tab)
        => tab is DocumentViewModel document ? document.DisplayName : tab.TabTitle;

    private void ApplyTabOrder(Func<IEnumerable<WorkspaceTabViewModel>, IEnumerable<WorkspaceTabViewModel>> arrange)
    {
        var selected = SelectedTab;
        var pinned = arrange(Tabs.Where(tab => tab.IsPinned && !tab.IsSettingsTab).ToArray());
        var normal = arrange(Tabs.Where(tab => !tab.IsPinned && !tab.IsSettingsTab).ToArray());
        var desired = pinned.Concat(normal).Concat(Tabs.Where(tab => tab.IsSettingsTab)).ToArray();
        for (var index = 0; index < desired.Length; index++)
        {
            var current = Tabs.IndexOf(desired[index]);
            if (current != index)
            {
                Tabs.Move(current, index);
            }
        }

        RestoreSelection(selected);
    }

    private void MoveTab(WorkspaceTabViewModel tab, int targetIndex)
    {
        var selected = SelectedTab;
        var current = Tabs.IndexOf(tab);
        if (current >= 0 && current != targetIndex)
        {
            Tabs.Move(current, targetIndex);
        }

        RestoreSelection(selected);
    }

    private void RestoreSelection(WorkspaceTabViewModel? selected)
    {
        if (selected is not null && !ReferenceEquals(SelectedTab, selected) && Tabs.Contains(selected))
        {
            SelectedTab = selected;
        }
    }

    private int PinnedCount() => Tabs.TakeWhile(tab => tab.IsPinned && !tab.IsSettingsTab).Count();

    private int GroupStart(WorkspaceTabViewModel tab) => tab.IsPinned ? 0 : PinnedCount();

    private int GroupEnd(WorkspaceTabViewModel tab)
        => tab.IsPinned ? PinnedCount() - 1 : Tabs.Count(item => !item.IsSettingsTab) - 1;

    private IReadOnlyList<WorkspaceTabViewModel> TabsAbove(WorkspaceTabViewModel tab)
        => Tabs.Take(Math.Max(Tabs.IndexOf(tab), 0)).ToArray();

    private IReadOnlyList<WorkspaceTabViewModel> TabsBelow(WorkspaceTabViewModel tab)
        => Tabs.IndexOf(tab) is var index and >= 0 ? Tabs.Skip(index + 1).ToArray() : [];

    public bool CanOpenParentFolder(WorkspaceTabViewModel tab) => GetTabFilePath(tab) is not null;

    public async Task OpenParentFolderAsync(WorkspaceTabViewModel tab)
    {
        if (GetTabFilePath(tab) is { } path && Path.GetDirectoryName(path) is { Length: > 0 } folder)
        {
            await OpenFolderPathAsync(folder);
        }
    }

    public bool CanCopyTabPathText(WorkspaceTabViewModel tab) => GetTabFilePath(tab) is not null;

    public bool CanCopyAllTabPaths() => Tabs.Any(tab => GetTabFilePath(tab) is not null);

    public Task CopyTabNameAsync(WorkspaceTabViewModel tab) => CopyTabTextAsync(TabNameOf(tab));

    public Task CopyTabFileUriAsync(WorkspaceTabViewModel tab)
        => GetTabFilePath(tab) is { } path && FileNameRules.ToFileUri(path) is { } uri
            ? CopyTabTextAsync(uri)
            : Task.CompletedTask;

    public Task CopyTabMarkdownLinkAsync(WorkspaceTabViewModel tab)
        => GetTabFilePath(tab) is { } path && FileNameRules.ToMarkdownLink(Path.GetFileName(path), path) is { } link
            ? CopyTabTextAsync(link)
            : Task.CompletedTask;

    public Task CopyAllTabPathsAsync()
    {
        var paths = Tabs.Select(GetTabFilePath).OfType<string>().ToArray();
        return paths.Length == 0 ? Task.CompletedTask : CopyTabTextAsync(string.Join(Environment.NewLine, paths));
    }

    private async Task CopyTabTextAsync(string text)
    {
        _copyNumber++;
        _latestCopy = null;
        try
        {
            await InClipboardOrderAsync(() => WriteOwnClipboardAsync(async () =>
            {
                await _dialogs.CopyTextAsync(text);
                return true;
            }));
        }
        catch (Exception ex)
        {
            await _dialogs.ShowErrorAsync("クリップボードへコピーできませんでした", ex.Message);
        }
    }
}
