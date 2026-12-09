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
    private bool _openingFolderNode;

    /// <summary>左ペインを閉じる直前の幅。開き直すときにここへ戻す（閉じている間も設定へ保存する値）。</summary>
    private double _sidePanelOpenWidth = AppSettingsDefaults.SidePanelWidth;

    private void InitializeFolderExplorer()
    {
        _sidePanelOpenWidth = Math.Clamp(
            _sidePanelColumn.Width.Value,
            AppSettingsDefaults.MinimumSidePanelWidth,
            AppSettingsDefaults.MaximumSidePanelWidth);
        ApplySidePanelOpen();
        // 非表示にした後ではフォーカスの有無が分からないので、閉じる直前に控える。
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
            // 本文を出していないタブ（PDF・設定・CSV プレビュー）では、開閉ボタンへ移す。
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
            this.FindControl<TreeView>(name)?.AddHandler(KeyDownEvent,
                FolderTree_KeyDown, RoutingStrategies.Tunnel);
        }
    }

    /// <summary>左ペインは 1 面だけを全高で使うので、残すのは幅の上限だけ。</summary>
    private void ApplySidebarLayout()
    {
        if (!_viewModel.SidePanel.IsOpen)
        {
            _sidePanelColumn.MaxWidth = 0;
            return;
        }

        var windowWidth = Bounds.Width > 0 ? Bounds.Width : Width;
        // 本文列520px、幅分割線4px、右端余白6pxを残す。狭い窓では上限だけを下げ、
        // 列の Width（利用者が決めた幅）は変えないので、窓を広げれば元の幅へ戻る。
        _sidePanelColumn.MaxWidth = Math.Clamp(
            windowWidth - 530, NarrowSidePanelWidth, AppSettingsDefaults.MaximumSidePanelWidth);
    }

    private const double NarrowSidePanelWidth = 180;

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

    /// <summary>
    /// 左ペインの開閉を列へ反映する。閉じるときは左ペインと分割線の列を 0 幅にして本文・タブ列を左いっぱいへ広げ、
    /// 開くときは閉じる前の幅へ戻す（MinWidth/MaxWidth も戻すので、幅制約は開いている間だけ効く）。
    /// </summary>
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

        // ActualWidth は狭い窓の上限で縮むので、利用者が決めた Width を控える。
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
        splitterColumn.Width = new GridLength(0);
    }

    private async void FolderNode_PointerPressed(object? sender, PointerPressedEventArgs args)
    {
        if (sender is not Control { DataContext: FolderTreeNode node } control
            || !args.GetCurrentPoint(this).Properties.IsLeftButtonPressed
            || node.IsPlaceholder) return;
        args.Handled = true;
        _viewModel.SelectedTreeNode = node;
        control.FindAncestorOfType<TreeViewItem>()?.Focus();
        if (node.IsDirectory && args.ClickCount > 1) return;
        await OpenFolderNodeFromViewAsync(node, args.ClickCount > 1);
    }

    private async void FolderTree_KeyDown(object? sender, KeyEventArgs args)
    {
        if (args.Key != Key.Enter || _viewModel.SelectedTreeNode is not { } node) return;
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
