using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Fumilume.Services;
using Fumilume.ViewModels;

namespace Fumilume.Views;

public sealed partial class MainWindow
{
    private int _openingFolderNodeCount;

    private double _sidePanelOpenWidth = AppSettingsDefaults.SidePanelWidth;

    private void InitializeFolderExplorer()
    {
        _sidePanelOpenWidth = Math.Clamp(
            _sidePanelColumn.Width.Value,
            AppSettingsDefaults.MinimumSidePanelWidth,
            AppSettingsDefaults.MaximumSidePanelWidth);
        ApplySidePanelOpen();
        var focusWasInSidePanel = false;
        _viewModel.SidePanel.PropertyChanging += (_, args) =>
        {
            if (args.PropertyName != nameof(SidePanelViewModel.IsOpen) || !_viewModel.SidePanel.IsOpen) return;
            focusWasInSidePanel = this.FindControl<Grid>("SidebarRoot")?.IsKeyboardFocusWithin == true
                || this.FindControl<GridSplitter>("SidebarWidthSplitter")?.IsKeyboardFocusWithin == true;
        };
        _viewModel.SidePanel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName != nameof(SidePanelViewModel.IsOpen)) return;
            ApplySidePanelOpen();
            if (_viewModel.SidePanel.IsOpen || !focusWasInSidePanel) return;
            focusWasInSidePanel = false;
            if (!_viewModel.IsDocumentSelected || !_editor.TextArea.Focus())
            {
                this.FindControl<Button>("SidePanelToggleButton")?.Focus();
            }
        };
        PropertyChanged += (_, args) =>
        {
            if (args.Property == BoundsProperty) ApplySidebarLayout();
        };
        foreach (var name in new[] { "FolderTree", "ComputerTree" })
        {
            if (this.FindControl<FolderTreeList>(name) is not { } tree) continue;
            tree.AddHandler(KeyDownEvent, FolderTree_KeyDown, RoutingStrategies.Tunnel);
            tree.UserSelected += _viewModel.KeepTreeSelection;
        }
    }

    private void ApplySidebarLayout()
    {
        if (!_viewModel.SidePanel.IsOpen)
        {
            _sidePanelColumn.MaxWidth = 0;
            return;
        }

        var windowWidth = Bounds.Width > 0 ? Bounds.Width : Width;
        _sidePanelColumn.MaxWidth = Math.Clamp(
            windowWidth - 530, NarrowSidePanelWidth, AppSettingsDefaults.MaximumSidePanelWidth);
    }

    private const double NarrowSidePanelWidth = 180;
    private const double ContentIslandSideMargin = 6;

    internal static string SidePanelToggleLabel(bool isOpen)
        => isOpen ? "サイドパネルを閉じる" : "サイドパネルを開く";

    internal static string SidePanelToggleTip(bool isOpen, bool macOS)
        => $"{SidePanelToggleLabel(isOpen)} ({(macOS ? "⇧⌘B" : "Ctrl+Shift+B")})";

    private void ApplySidePanelToggleText()
    {
        if (this.FindControl<Button>("SidePanelToggleButton") is not { } button) return;
        var isOpen = _viewModel.SidePanel.IsOpen;
        AutomationProperties.SetName(button, SidePanelToggleLabel(isOpen));
        ToolTip.SetTip(button, SidePanelToggleTip(isOpen, UsesMacPlatformConventions));
    }

    private void ApplySidePanelOpen()
    {
        ApplySidePanelToggleText();
        var columns = this.FindControl<Grid>("WorkspaceGrid")?.ColumnDefinitions;
        if (columns is null) return;
        var splitterColumn = columns[1];
        if (_viewModel.SidePanel.IsOpen)
        {
            _sidePanelColumn.MinWidth = AppSettingsDefaults.MinimumSidePanelWidth;
            _sidePanelColumn.Width = new GridLength(_sidePanelOpenWidth);
            splitterColumn.Width = new GridLength(4);
            ApplySidebarLayout();
            return;
        }

        if (_sidePanelColumn.Width.Value > 0)
        {
            _sidePanelOpenWidth = Math.Clamp(
                _sidePanelColumn.Width.Value,
                AppSettingsDefaults.MinimumSidePanelWidth,
                AppSettingsDefaults.MaximumSidePanelWidth);
        }
        _sidePanelColumn.MinWidth = 0;
        _sidePanelColumn.MaxWidth = 0;
        _sidePanelColumn.Width = new GridLength(0);
        splitterColumn.Width = new GridLength(ContentIslandSideMargin);
    }

    private async void FolderNode_PointerPressed(object? sender, PointerPressedEventArgs args)
    {
        if (sender is not Control { DataContext: FolderTreeNode node } control
            || !args.GetCurrentPoint(this).Properties.IsLeftButtonPressed
            || node.IsPlaceholder) return;
        args.Handled = true;
        control.FindAncestorOfType<FolderTreeList>()?.Select(node, NavigationMethod.Pointer);
        if (node.IsDirectory && args.ClickCount > 1) return;
        await OpenFolderNodeFromViewAsync(node, args.ClickCount > 1);
    }

    private async void FolderTree_KeyDown(object? sender, KeyEventArgs args)
    {
        if (args.Key != Key.Enter || _viewModel.SelectedTreeNode is not { } node) return;
        args.Handled = true;
        (sender as FolderTreeList)?.ShowSelection();
        await OpenFolderNodeFromViewAsync(node, permanent: true);
    }

    private async Task OpenFolderNodeFromViewAsync(FolderTreeNode node, bool permanent)
    {
        _openingFolderNodeCount++;
        try
        {
            await _viewModel.OpenFolderNodeAsync(node, permanent);
        }
        finally
        {
            _openingFolderNodeCount--;
        }
        if (permanent && !node.IsDirectory && _viewModel.IsDocumentSelected) _editor.TextArea.Focus();
    }
}
