using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Fumilume.ViewModels;

namespace Fumilume.Views;

public sealed partial class MainWindow
{
    private bool _openingFolderNode;

    private void InitializeFolderExplorer()
    {
        ApplySidebarLayout();
        PropertyChanged += (_, args) =>
        {
            if (args.Property == BoundsProperty) ApplySidebarLayout();
        };
        this.FindControl<TreeView>("FolderTree")?.AddHandler(KeyDownEvent,
            FolderTree_KeyDown, RoutingStrategies.Tunnel);
    }

    /// <summary>左ペインは 1 面だけを全高で使うので、残すのは幅の上限だけ。</summary>
    private void ApplySidebarLayout()
    {
        var windowWidth = Bounds.Width > 0 ? Bounds.Width : Width;
        // 本文列480px、幅分割線4px、右端余白6pxを残す。
        _sidePanelColumn.MaxWidth = Math.Clamp(windowWidth - 490, 120, 480);
    }

    private async void FolderNode_PointerPressed(object? sender, PointerPressedEventArgs args)
    {
        if (sender is not Control { DataContext: FolderTreeNode node } control
            || !args.GetCurrentPoint(this).Properties.IsLeftButtonPressed
            || node.IsPlaceholder) return;
        args.Handled = true;
        _viewModel.SelectedFolderNode = node;
        control.FindAncestorOfType<TreeViewItem>()?.Focus();
        if (node.IsDirectory && args.ClickCount > 1) return;
        await OpenFolderNodeFromViewAsync(node, args.ClickCount > 1);
    }

    private async void FolderTree_KeyDown(object? sender, KeyEventArgs args)
    {
        if (args.Key != Key.Enter || _viewModel.SelectedFolderNode is not { } node) return;
        args.Handled = true;
        await OpenFolderNodeFromViewAsync(node, permanent: true);
    }

    private async Task OpenFolderNodeFromViewAsync(FolderTreeNode node, bool permanent)
    {
        _openingFolderNode = true;
        try
        {
            await _viewModel.OpenFolderNodeAsync(node, permanent);
        }
        finally
        {
            _openingFolderNode = false;
        }
        if (permanent && !node.IsDirectory && _viewModel.IsDocumentSelected) _editor.TextArea.Focus();
    }
}
