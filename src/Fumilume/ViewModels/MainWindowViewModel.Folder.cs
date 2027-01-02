using System.ComponentModel;
using Avalonia.Collections;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Fumilume.Services;

namespace Fumilume.ViewModels;

public sealed partial class MainWindowViewModel
{
    private readonly FolderTreeService _folderTreeService = new();
    private readonly FolderListingQueue _listings = new();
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

    public FolderTreeRows FolderRows { get; } = new();
    public AvaloniaList<FolderTreeNode> FolderRoots => FolderRows.Roots;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFolder))]
    private string? _folderPath;
    public bool HasFolder => FolderPath is not null;
    [ObservableProperty] private FolderTreeNode? _selectedFolderNode;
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
            var root = CreateFolderNode(new(fullPath, string.IsNullOrEmpty(name) ? fullPath : name, true, false), null);
            FolderRows.AddRoot(root);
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
                if (generation == _folderGeneration && !_folderDisposed)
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

    private void StartWhenIdle(FolderTreeRows rows, Action start)
    {
        if (rows.IsBatching) _ = _listings.ApplyAsync(rows, start);
        else start();
    }

    private FolderTreeNode CreateFolderNode(FolderTreeEntry entry, FolderTreeNode? parent)
        => new(entry, parent, node =>
        {
            FolderRows.OnExpansionChanged(node);
            if (!node.IsExpanded) return;
            var generation = _folderGeneration;
            StartWhenIdle(FolderRows, () => _ = LoadFolderNodeAsync(node, generation));
        });

    private readonly List<(string Path, bool Computer, long Selections)> _treeOpenings = [];
    private long _treeSelections;
    private FolderTreeNode? _followedNode;

    private bool SelectedAnotherNodeWhileOpening(bool computer)
        => (SelectedDocument?.FilePath ?? SelectedPdf?.FilePath) is { } path
           && _treeOpenings.FindLast(opening => opening.Computer == computer && FileNameRules.ArePathsEqual(opening.Path, path))
               is { Path: not null } last
           && last.Selections != _treeSelections;

    internal void KeepTreeSelection()
    {
        ++_treeSelections;
        if (SidePanel.IsFolderTreePanel) ++_computerRevealGeneration;
        else ++_folderRevealGeneration;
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
        FolderRows.Reset();
        SelectedFolderNode = null;
    }

    private sealed record TreeLoader(
        Func<long> CurrentGeneration,
        Func<CancellationToken> Token,
        bool HideSystem,
        bool ReportListError,
        FolderTreeRows Rows,
        Func<FolderTreeEntry, FolderTreeNode?, FolderTreeNode> Create);

    private TreeLoader? _explorerLoader;

    private TreeLoader ExplorerLoader => _explorerLoader ??= new(
        () => _folderGeneration, () => _folderLifetime.Token, HideSystem: false, ReportListError: true, FolderRows, CreateFolderNode);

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
            FolderTreeNode[]? next = null;
            string? error = null;
            await _listings.ApplyListingAsync(
                loader.Rows,
                _folderTreeService.ListAsync(node.FullPath, loader.Token(), loader.HideSystem),
                listing =>
                {
                    if (generation != loader.CurrentGeneration() || version != node.LoadVersion || _folderDisposed) return;
                    next = loader.Rows.Merge(node, listing.Entries, loader.Create);
                    node.ErrorMessage = error = listing.ErrorMessage;
                    node.IsLoaded = true;
                });
            if (next is null || generation != loader.CurrentGeneration()) return;
            if (error is not null
                && (loader.ReportListError || (await _files.ResolvePathAsync(node.FullPath)).UnusableName is not null))
                StatusMessage = error;
            if (refresh)
            {
                foreach (var child in next.Where(child => child.IsLoaded || child.IsExpanded))
                    await LoadTreeNodeAsync(loader, child, generation, refresh: true);
            }
        }
        catch (OperationCanceledException) { }
        finally { if (version == node.LoadVersion) node.IsLoading = false; }
    }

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

    [RelayCommand]
    private Task RefreshFolderAsync()
        => Task.WhenAll(RefreshExplorerTreeAsync(), RefreshComputerTreeAsync());

    private Task RefreshExplorerTreeAsync()
    {
        if (_folderDisposed || !HasFolder) return Task.CompletedTask;
        _folderRefreshPending = true;
        if (_folderRefreshTask is { IsCompleted: false } running) return running;
        return _folderRefreshTask = RefreshFolderCoreAsync();
    }

    private async Task RefreshFolderCoreAsync()
    {
        do
        {
            _folderRefreshPending = false;
            var generation = _folderGeneration;
            foreach (var root in FolderRoots.ToArray())
                await LoadFolderNodeAsync(root, generation, refresh: true);
            if (generation == _folderGeneration && SelectedFolderNode is { } selected)
                SelectedFolderNode = FolderRows.Current(selected);
        } while (_folderRefreshPending && !_folderDisposed && HasFolder);
    }

    private FolderTreeNode? FindLoadedFolderNode(string path) => FindLoadedNode(FolderRoots, path);

    private static FolderTreeNode? FindLoadedNode(IEnumerable<FolderTreeNode> roots, string path)
    {
        if (path.Length == 0) return null;
        var sources = roots.ToArray();
        return Search(StringComparison.Ordinal) ?? Search(StringComparison.OrdinalIgnoreCase);

        FolderTreeNode? Search(StringComparison comparison)
            => sources.Select(root => Find(root, comparison)).FirstOrDefault(found => found is not null);

        FolderTreeNode? Find(FolderTreeNode node, StringComparison comparison)
        {
            if (string.Equals(node.FullPath, path, comparison)) return node;
            foreach (var child in node.Children)
            {
                var found = Find(child, comparison);
                if (found is not null) return found;
            }
            return null;
        }
    }

    [RelayCommand]
    private void CollapseFolders()
    {
        var rows = SidePanel.IsFolderTreePanel ? ComputerRows : FolderRows;
        rows.RunBatch(() =>
        {
            foreach (var root in rows.Roots) Collapse(root);
        });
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
        var opening = (node.FullPath, SidePanel.IsFolderTreePanel, _treeSelections);
        _treeOpenings.Add(opening);
        try
        {
            await OpenFolderFileAsync(node.FullPath, permanent);
        }
        finally
        {
            _treeOpenings.Remove(opening);
        }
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
        if (IsFolderTreeVisible && !SelectedAnotherNodeWhileOpening(computer: false)) _ = RevealSelectedFileAsync();
        OnComputerTreeSelectedTabChanged();
    }

    internal FolderTreeNode? SelectedTreeNode
    {
        get => SidePanel.IsFolderTreePanel ? SelectedComputerNode : SelectedFolderNode;
        set
        {
            for (var ancestor = value?.Parent; ancestor is not null; ancestor = ancestor.Parent) ancestor.IsExpanded = true;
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
        if (node is not null) SelectedFolderNode = _followedNode = node;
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
