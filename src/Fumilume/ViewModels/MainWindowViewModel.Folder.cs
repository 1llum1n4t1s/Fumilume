using System.Collections.ObjectModel;
using System.ComponentModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Fumilume.Services;

namespace Fumilume.ViewModels;

public sealed partial class MainWindowViewModel
{
    private readonly FolderTreeService _folderTreeService = new();
    private CancellationTokenSource _folderLifetime = new();
    private IDisposable? _folderWatcher;
    private long _folderGeneration;
    private long _folderOpenGeneration;
    private long _folderRevealGeneration;
    private bool _folderDisposed;
    private Task? _folderRefreshTask;
    private bool _folderRefreshPending;
    private bool _folderRevealStale;
    private bool _folderTreeVisibleCache;

    public ObservableCollection<FolderTreeNode> FolderRoots { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFolder))]
    private string? _folderPath;
    public bool HasFolder => FolderPath is not null;
    [ObservableProperty] private FolderTreeNode? _selectedFolderNode;
    /// <summary>
    /// エクスプローラー面を選んでいるか。左ペインは 1 面だけを出すので <see cref="SidePanel"/> の選択と同義。
    /// false にすると直前の面（無ければアウトライン）へ戻す。
    /// </summary>
    public bool IsFolderTreeVisible
    {
        get => SidePanel.IsExplorerPanel;
        set
        {
            if (value)
            {
                SidePanel.IsOpen = true;
                SidePanel.Kind = SidePanelKind.Explorer;
            }
            else if (SidePanel.IsExplorerPanel) SidePanel.Kind = SidePanel.LastContentKind;
        }
    }

    /// <summary>保存形式の互換のためだけに残す。左ペインは上下に分割しない。</summary>
    [ObservableProperty] private double _sidebarSplitRatio = 0.5;

    [RelayCommand]
    private async Task OpenFolderAsync()
    {
        var path = await _dialogs.PickFolderPathAsync();
        if (path is not null) await OpenFolderPathAsync(path);
    }

    public async Task OpenFolderPathAsync(string path)
    {
        await WaitForInitializationAsync();
        await OpenFolderPathCoreAsync(path);
    }

    /// <param name="openSidePanel">起動時の復元では false。利用者が閉じたサイドパネルは開かず、面だけを切り替える。</param>
    private async Task OpenFolderPathCoreAsync(string path, bool openSidePanel = true)
    {
        if (_folderDisposed) return;
        var request = ++_folderOpenGeneration;
        var generation = _folderGeneration;
        try
        {
            var fullPath = await _folderTreeService.ValidateFolderAsync(path, _folderLifetime.Token);
            if (request != _folderOpenGeneration || _folderDisposed) return;
            generation = ++_folderGeneration;
            ResetFolderTree();
            FolderPath = fullPath;
            if (openSidePanel) IsFolderTreeVisible = true;
            else SidePanel.Kind = SidePanelKind.Explorer;
            var name = Path.GetFileName(fullPath);
            var root = CreateFolderNode(new(fullPath, string.IsNullOrEmpty(name) ? fullPath : name, true, false));
            FolderRoots.Add(root);
            try
            {
                var token = _folderLifetime.Token;
                var watcher = await Task.Run(() => _folderTreeService.Watch(fullPath,
                    () => Dispatcher.UIThread.Post(() =>
                    {
                        if (generation == _folderGeneration && !_folderDisposed)
                            _ = RefreshExplorerTreeAsync();
                    })), token);
                if (generation != _folderGeneration || _folderDisposed || token.IsCancellationRequested)
                {
                    watcher.Dispose();
                    return;
                }
                _folderWatcher = watcher;
            }
            catch (Exception ex) when (FolderTreeService.IsFileSystemError(ex))
            {
                StatusMessage = $"フォルダーの変更を監視できません: {ex.Message}";
            }
            if (generation != _folderGeneration || _folderDisposed) return;
            root.IsExpanded = true;
            await LoadFolderNodeAsync(root, generation);
            await RevealSelectedFileAsync();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (FolderTreeService.IsFileSystemError(ex))
        {
            if (request == _folderOpenGeneration && !_folderDisposed)
                StatusMessage = $"フォルダーを開けません: {ex.Message}";
        }
    }

    private FolderTreeNode CreateFolderNode(FolderTreeEntry entry)
        => new(entry, node => _ = LoadFolderNodeAsync(node, _folderGeneration));

    /// <summary>
    /// 列挙結果に合わせて <paramref name="target"/> を更新する。同一ノードを外さず更新し、
    /// TreeView の選択・キーボードフォーカスと展開状態を維持する。
    /// </summary>
    private static FolderTreeNode[] MergeNodes(
        ObservableCollection<FolderTreeNode> target,
        IReadOnlyList<FolderTreeEntry> entries,
        Func<FolderTreeEntry, FolderTreeNode> create)
    {
        var previous = new Dictionary<string, FolderTreeNode>(StringComparer.OrdinalIgnoreCase);
        foreach (var child in target.Where(child => !child.IsPlaceholder))
            previous.TryAdd(child.FullPath, child);
        var next = new FolderTreeNode[entries.Count];
        var isNew = new bool[entries.Count];
        for (var index = 0; index < next.Length; index++)
        {
            var entry = entries[index];
            if (previous.TryGetValue(entry.FullPath, out var old)
                && old.Name == entry.Name && old.IsDirectory == entry.IsDirectory
                && old.IsReparsePoint == entry.IsReparsePoint)
            {
                next[index] = old;
            }
            else
            {
                next[index] = create(entry);
                isNew[index] = true;
            }
        }
        for (var index = 0; index < next.Length; index++)
        {
            var child = next[index];
            if (isNew[index])
            {
                // 作り直した節は target にまだ無いので、位置を探さず挿入だけする。
                target.Insert(index, child);
                continue;
            }
            if (index < target.Count && ReferenceEquals(target[index], child))
                continue;
            var oldIndex = target.IndexOf(child);
            if (oldIndex < 0) target.Insert(index, child);
            else if (oldIndex != index) target.Move(oldIndex, index);
        }
        while (target.Count > next.Length) target.RemoveAt(target.Count - 1);
        return next;
    }

    [RelayCommand]
    private void CloseFolder()
    {
        ++_folderOpenGeneration;
        ++_folderGeneration;
        ResetFolderTree();
        FolderPath = null;
        IsFolderTreeVisible = true;
    }

    private void ResetFolderTree()
    {
        _folderWatcher?.Dispose();
        _folderWatcher = null;
        _folderLifetime.Cancel();
        _folderLifetime.Dispose();
        _folderLifetime = new();
        FolderRoots.Clear();
        SelectedFolderNode = null;
    }

    /// <summary>
    /// エクスプローラーとフォルダツリー（PC 全体）が共有するノード読込の差分。
    /// 世代と中止トークンは読み込みのたびに今の値を読み直すため、関数で受ける。
    /// </summary>
    private sealed record TreeLoader(
        Func<long> CurrentGeneration,
        Func<CancellationToken> Token,
        bool HideSystem,
        bool ReportListError,
        Func<FolderTreeEntry, FolderTreeNode> Create);

    private TreeLoader? _explorerLoader;

    private TreeLoader ExplorerLoader => _explorerLoader ??= new(
        () => _folderGeneration, () => _folderLifetime.Token, HideSystem: false, ReportListError: true, CreateFolderNode);

    private Task LoadFolderNodeAsync(FolderTreeNode node, long generation, bool refresh = false)
        => LoadTreeNodeAsync(ExplorerLoader, node, generation, refresh);

    private async Task LoadTreeNodeAsync(TreeLoader loader, FolderTreeNode node, long generation, bool refresh = false)
    {
        if (node.LoadingTask is { IsCompleted: false } loading)
        {
            await loading;
            if (!refresh) return;
        }
        if (!node.CanExpand || (node.IsLoaded && !refresh) || _folderDisposed
            || generation != loader.CurrentGeneration()) return;
        var task = LoadTreeNodeCoreAsync(loader, node, generation, refresh);
        node.LoadingTask = task;
        await task;
    }

    private async Task LoadTreeNodeCoreAsync(TreeLoader loader, FolderTreeNode node, long generation, bool refresh)
    {
        node.IsLoading = true;
        var version = ++node.LoadVersion;
        try
        {
            var listing = await _folderTreeService.ListAsync(node.FullPath, loader.Token(), loader.HideSystem);
            if (generation != loader.CurrentGeneration() || version != node.LoadVersion || _folderDisposed) return;
            var next = MergeNodes(node.Children, listing.Entries, loader.Create);
            node.ErrorMessage = listing.ErrorMessage;
            node.IsLoaded = true;
            if (loader.ReportListError && listing.ErrorMessage is not null) StatusMessage = listing.ErrorMessage;
            if (refresh)
            {
                foreach (var child in next.Where(child => child.IsLoaded || child.IsExpanded))
                    await LoadTreeNodeAsync(loader, child, generation, refresh: true);
            }
        }
        catch (OperationCanceledException) { }
        finally { if (version == node.LoadVersion) node.IsLoading = false; }
    }

    /// <summary>
    /// <paramref name="node"/> から <paramref name="segments"/> を順に読み込んで展開し、最後のノードを返す。
    /// 途中で世代が変わった・見つからないときは <see langword="null"/>。
    /// </summary>
    private async Task<FolderTreeNode?> WalkToNodeAsync(
        TreeLoader loader, FolderTreeNode node, string[] segments, long generation, Func<bool> isStale)
    {
        foreach (var segment in segments)
        {
            await LoadTreeNodeAsync(loader, node, generation);
            if (isStale()) return null;
            var child = node.Children.FirstOrDefault(item => string.Equals(item.Name, segment, StringComparison.OrdinalIgnoreCase));
            if (child is null) return null;
            node.IsExpanded = true;
            node = child;
        }
        return node;
    }

    /// <summary>開いているツリー（エクスプローラー・フォルダツリー）をすべて読み直す。</summary>
    [RelayCommand]
    private Task RefreshFolderAsync()
        => Task.WhenAll(RefreshExplorerTreeAsync(), RefreshComputerTreeAsync());

    private Task RefreshExplorerTreeAsync()
    {
        if (_folderDisposed || !HasFolder) return Task.CompletedTask;
        _folderRefreshPending = true;
        // 監視処理と手動更新で、追加要求を反映し終えるまでの完了を共有する。
        if (_folderRefreshTask is { IsCompleted: false } running) return running;
        return _folderRefreshTask = RefreshFolderCoreAsync();
    }

    private async Task RefreshFolderCoreAsync()
    {
        do
        {
            _folderRefreshPending = false;
            var generation = _folderGeneration;
            var selectedPath = SelectedFolderNode?.FullPath;
            foreach (var root in FolderRoots.ToArray())
                await LoadFolderNodeAsync(root, generation, refresh: true);
            // 再読込ではユーザーの折りたたみ状態を維持し、同じ世代の選択だけを引き継ぐ。
            if (generation == _folderGeneration && selectedPath is not null)
                SelectedFolderNode = FindLoadedFolderNode(selectedPath);
        } while (_folderRefreshPending && !_folderDisposed && HasFolder);
    }

    private FolderTreeNode? FindLoadedFolderNode(string path) => FindLoadedNode(FolderRoots, path);

    private static FolderTreeNode? FindLoadedNode(IEnumerable<FolderTreeNode> roots, string path)
    {
        foreach (var root in roots)
        {
            var found = Find(root);
            if (found is not null) return found;
        }
        return null;

        FolderTreeNode? Find(FolderTreeNode node)
        {
            if (string.Equals(node.FullPath, path, StringComparison.OrdinalIgnoreCase)) return node;
            foreach (var child in node.Children)
            {
                var found = Find(child);
                if (found is not null) return found;
            }
            return null;
        }
    }

    [RelayCommand]
    private void CollapseFolders()
    {
        // 見えている面のツリーだけを畳む。
        foreach (var root in SidePanel.IsFolderTreePanel ? ComputerRoots : FolderRoots) Collapse(root);
        static void Collapse(FolderTreeNode node)
        {
            node.IsExpanded = false;
            foreach (var child in node.Children) Collapse(child);
        }
    }

    [RelayCommand]
    private void ToggleFolderTree() => IsFolderTreeVisible = !SidePanel.IsOpen || !IsFolderTreeVisible;

    private void OnSidePanelPropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName != nameof(SidePanelViewModel.Kind)) return;
        OnComputerTreeKindChanged(SidePanel.IsFolderTreePanel);
        var visible = SidePanel.IsExplorerPanel;
        if (visible == _folderTreeVisibleCache) return;
        _folderTreeVisibleCache = visible;
        OnPropertyChanged(nameof(IsFolderTreeVisible));
        OnIsFolderTreeVisibleChanged(visible);
    }

    public async Task OpenFolderNodeAsync(FolderTreeNode node, bool permanent)
    {
        if (node.IsPlaceholder) return;
        if (node.IsDirectory)
        {
            if (node.CanExpand) node.IsExpanded = !node.IsExpanded;
            return;
        }
        await OpenFolderFileAsync(node.FullPath, permanent);
    }

    [RelayCommand]
    private async Task RevealFileInFolderAsync()
    {
        IsFolderTreeVisible = true;
        await RevealSelectedFileAsync();
    }

    private void OnFolderSelectedTabChanged()
    {
        _folderRevealStale = true;
        if (IsFolderTreeVisible) _ = RevealSelectedFileAsync();
        OnComputerTreeSelectedTabChanged();
    }

    /// <summary>見えている面のツリーで選択されているノード（右クリック・Enter・クリックの対象）。</summary>
    internal FolderTreeNode? SelectedTreeNode
    {
        get => SidePanel.IsFolderTreePanel ? SelectedComputerNode : SelectedFolderNode;
        set
        {
            if (SidePanel.IsFolderTreePanel) SelectedComputerNode = value;
            else SelectedFolderNode = value;
        }
    }

    private void OnIsFolderTreeVisibleChanged(bool value)
    {
        if (value && _folderRevealStale) _ = RevealSelectedFileAsync();
        else if (!value)
        {
            ++_folderRevealGeneration;
            _folderRevealStale = true;
        }
    }

    private async Task RevealSelectedFileAsync()
    {
        _folderRevealStale = false;
        var revealGeneration = ++_folderRevealGeneration;
        var generation = _folderGeneration;
        var filePath = SelectedDocument?.FilePath ?? SelectedPdf?.FilePath;
        if (FolderPath is null || filePath is null || FolderRoots.Count == 0) return;
        var relative = Path.GetRelativePath(FolderPath, filePath);
        if (Path.IsPathRooted(relative) || relative == ".."
            || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)) return;
        var segments = relative.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
            StringSplitOptions.RemoveEmptyEntries);
        var node = await WalkToNodeAsync(ExplorerLoader, FolderRoots[0], segments, generation,
            () => generation != _folderGeneration || revealGeneration != _folderRevealGeneration || _folderDisposed);
        if (node is not null) SelectedFolderNode = node;
    }

    public void DisposeFolderTree()
    {
        if (_folderDisposed) return;
        _folderDisposed = true;
        ++_folderOpenGeneration;
        ++_folderGeneration;
        ResetFolderTree();
        _folderLifetime.Dispose();
        DisposeComputerTree();
    }
}
