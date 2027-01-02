using Avalonia.Collections;
using CommunityToolkit.Mvvm.ComponentModel;
using Fumilume.Services;

namespace Fumilume.ViewModels;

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

    public FolderTreeRows ComputerRows { get; } = new();
    public AvaloniaList<FolderTreeNode> ComputerRoots => ComputerRows.Roots;

    [ObservableProperty] private FolderTreeNode? _selectedComputerNode;

    private FolderTreeNode CreateComputerNode(FolderTreeEntry entry, FolderTreeNode? parent)
        => new(entry, parent, node =>
        {
            ComputerRows.OnExpansionChanged(node);
            if (!node.IsExpanded) return;
            var generation = _computerGeneration;
            StartWhenIdle(ComputerRows, () => _ = LoadComputerNodeAsync(node, generation));
        });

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
        if (SidePanel.IsFolderTreePanel && !_folderDisposed && !SelectedAnotherNodeWhileOpening(computer: true))
            _ = RevealInComputerTreeAsync();
    }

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
            ComputerRows.Merge(null, entries, CreateComputerNode);
        }
        catch (OperationCanceledException) { }
    }

    private TreeLoader? _computerLoader;

    private TreeLoader ComputerLoader => _computerLoader ??= new(
        () => _computerGeneration, () => _computerLifetime.Token, HideSystem: true, ReportListError: false, ComputerRows, CreateComputerNode);

    private Task LoadComputerNodeAsync(FolderTreeNode node, long generation, bool refresh = false)
        => LoadTreeNodeAsync(ComputerLoader, node, generation, refresh);

    private Task RefreshComputerTreeAsync()
    {
        if (_folderDisposed || !_computerLoaded) return Task.CompletedTask;
        _computerRefreshPending = true;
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
                var entries = await _folderTreeService.ListRootsAsync(_computerLifetime.Token);
                if (generation != _computerGeneration || _folderDisposed) return;
                ComputerRows.Merge(null, entries, CreateComputerNode);
                foreach (var root in ComputerRoots.Where(root => root.IsLoaded || root.IsExpanded).ToArray())
                    await LoadComputerNodeAsync(root, generation, refresh: true);
                if (generation == _computerGeneration && SelectedComputerNode is { } selected)
                    SelectedComputerNode = ComputerRows.Current(selected);
            } while (_computerRefreshPending && !_folderDisposed);
        }
        catch (OperationCanceledException) { }
    }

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
            var fullPath = (await _files.ResolvePathAsync(filePath)).FullPath;
            if (generation != _computerGeneration || revealGeneration != _computerRevealGeneration || _folderDisposed) return;
            var rootPath = Path.GetPathRoot(fullPath);
            if (string.IsNullOrEmpty(rootPath)) return;
            var node = ComputerRoots.FirstOrDefault(root => FileNameRules.ArePathsEqual(root.FullPath, rootPath));
            if (node is null) return;
            var segments = Path.GetRelativePath(rootPath, fullPath)
                .Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
            var target = await WalkToNodeAsync(ComputerLoader, node, segments, generation,
                () => generation != _computerGeneration || revealGeneration != _computerRevealGeneration || _folderDisposed);
            if (target is not null) SelectedComputerNode = _followedNode = target;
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
