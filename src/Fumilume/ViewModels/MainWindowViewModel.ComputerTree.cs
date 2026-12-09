using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Fumilume.Services;

namespace Fumilume.ViewModels;

/// <summary>
/// フォルダツリー面（<see cref="SidePanelKind.FolderTree"/>）。「フォルダを開く」の根を持つエクスプローラーとは別に、
/// ドライブ（macOS はルート）から辿る PC 全体のツリーを出す。初めて面を出すときに根を読み、監視は持たない
/// （ドライブ全体の監視は重いので、シェル操作の後・手動の更新で読み直す）。
/// </summary>
public sealed partial class MainWindowViewModel
{
    private CancellationTokenSource _computerLifetime = new();
    private long _computerGeneration;
    private long _computerRevealGeneration;
    private bool _computerLoaded;
    private bool _computerRevealStale = true;
    private bool _computerRefreshPending;
    private Task? _computerRootsTask;
    private Task? _computerRefreshTask;

    public ObservableCollection<FolderTreeNode> ComputerRoots { get; } = [];

    [ObservableProperty] private FolderTreeNode? _selectedComputerNode;

    private FolderTreeNode CreateComputerNode(FolderTreeEntry entry)
        => new(entry, node => _ = LoadComputerNodeAsync(node, _computerGeneration));

    private void OnComputerTreeKindChanged(bool visible)
    {
        if (_folderDisposed) return;
        if (visible)
        {
            EnsureComputerTree();
            if (_computerRevealStale) _ = RevealInComputerTreeAsync();
        }
        else
        {
            ++_computerRevealGeneration;
            _computerRevealStale = true;
        }
    }

    private void OnComputerTreeSelectedTabChanged()
    {
        _computerRevealStale = true;
        if (SidePanel.IsFolderTreePanel && !_folderDisposed) _ = RevealInComputerTreeAsync();
    }

    /// <summary>根を一度だけ読み込む。起動時に前回の面がフォルダツリーだったときにも呼ぶ。</summary>
    private void EnsureComputerTree()
    {
        if (_computerLoaded || _folderDisposed) return;
        _computerLoaded = true;
        _computerRootsTask = LoadComputerRootsAsync();
    }

    private async Task LoadComputerRootsAsync()
    {
        var generation = _computerGeneration;
        try
        {
            var entries = await _folderTreeService.ListRootsAsync(_computerLifetime.Token);
            if (generation != _computerGeneration || _folderDisposed) return;
            MergeNodes(ComputerRoots, entries, CreateComputerNode);
        }
        catch (OperationCanceledException) { }
    }

    private async Task LoadComputerNodeAsync(FolderTreeNode node, long generation, bool refresh = false)
    {
        if (node.LoadingTask is { IsCompleted: false } loading)
        {
            await loading;
            if (!refresh) return;
        }
        if (!node.CanExpand || (node.IsLoaded && !refresh) || _folderDisposed
            || generation != _computerGeneration) return;
        var task = LoadComputerNodeCoreAsync(node, generation, refresh);
        node.LoadingTask = task;
        await task;
    }

    private async Task LoadComputerNodeCoreAsync(FolderTreeNode node, long generation, bool refresh)
    {
        node.IsLoading = true;
        var version = ++node.LoadVersion;
        try
        {
            var listing = await _folderTreeService.ListAsync(node.FullPath, _computerLifetime.Token, hideSystem: true);
            if (generation != _computerGeneration || version != node.LoadVersion || _folderDisposed) return;
            var next = MergeNodes(node.Children, listing.Entries, CreateComputerNode);
            node.ErrorMessage = listing.ErrorMessage;
            node.IsLoaded = true;
            if (refresh)
            {
                foreach (var child in next.Where(child => child.IsLoaded || child.IsExpanded))
                    await LoadComputerNodeAsync(child, generation, refresh: true);
            }
        }
        catch (OperationCanceledException) { }
        finally { if (version == node.LoadVersion) node.IsLoading = false; }
    }

    private Task RefreshComputerTreeAsync()
    {
        if (_folderDisposed || !_computerLoaded) return Task.CompletedTask;
        _computerRefreshPending = true;
        // 連続した要求は、進行中の読み直しが追加要求まで反映し終えるまでの完了を共有する。
        if (_computerRefreshTask is { IsCompleted: false } running) return running;
        return _computerRefreshTask = RefreshComputerCoreAsync();
    }

    private async Task RefreshComputerCoreAsync()
    {
        try
        {
            do
            {
                _computerRefreshPending = false;
                var generation = _computerGeneration;
                if (_computerRootsTask is { } rootsTask) await rootsTask;
                var selectedPath = SelectedComputerNode?.FullPath;
                var entries = await _folderTreeService.ListRootsAsync(_computerLifetime.Token);
                if (generation != _computerGeneration || _folderDisposed) return;
                MergeNodes(ComputerRoots, entries, CreateComputerNode);
                foreach (var root in ComputerRoots.Where(root => root.IsLoaded || root.IsExpanded).ToArray())
                    await LoadComputerNodeAsync(root, generation, refresh: true);
                // 折りたたみ状態は維持し、同じ世代の選択だけを引き継ぐ。
                if (generation == _computerGeneration && selectedPath is not null)
                    SelectedComputerNode = FindLoadedNode(ComputerRoots, selectedPath);
            } while (_computerRefreshPending && !_folderDisposed);
        }
        catch (OperationCanceledException) { }
    }

    /// <summary>選択中の文書・PDF をツリー上で展開して選ぶ。ツリー外（UNC など）や見つからないときは何もしない。</summary>
    private async Task RevealInComputerTreeAsync()
    {
        _computerRevealStale = false;
        var revealGeneration = ++_computerRevealGeneration;
        var generation = _computerGeneration;
        var filePath = SelectedDocument?.FilePath ?? SelectedPdf?.FilePath;
        if (filePath is null || !_computerLoaded) return;
        try
        {
            if (_computerRootsTask is { } rootsTask) await rootsTask;
            if (generation != _computerGeneration || revealGeneration != _computerRevealGeneration || _folderDisposed) return;
            var fullPath = Path.GetFullPath(filePath);
            var rootPath = Path.GetPathRoot(fullPath);
            if (string.IsNullOrEmpty(rootPath)) return;
            var node = ComputerRoots.FirstOrDefault(root => FileNameRules.ArePathsEqual(root.FullPath, rootPath));
            if (node is null) return;
            var segments = Path.GetRelativePath(rootPath, fullPath)
                .Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
            foreach (var segment in segments)
            {
                await LoadComputerNodeAsync(node, generation);
                if (generation != _computerGeneration || revealGeneration != _computerRevealGeneration || _folderDisposed) return;
                var child = node.Children.FirstOrDefault(item => string.Equals(item.Name, segment, StringComparison.OrdinalIgnoreCase));
                if (child is null) return;
                node.IsExpanded = true;
                node = child;
            }
            SelectedComputerNode = node;
        }
        catch (Exception ex) when (FolderTreeService.IsFileSystemError(ex)) { }
    }

    private void DisposeComputerTree()
    {
        ++_computerGeneration;
        ++_computerRevealGeneration;
        _computerLifetime.Cancel();
        _computerLifetime.Dispose();
    }
}
