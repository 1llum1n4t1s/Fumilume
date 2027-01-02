using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using Fumilume.Services;
using Fumilume.ViewModels;

namespace Fumilume.Views;

public sealed partial class MainWindow
{
    internal MenuFlyout? ShownContextFlyout { get; private set; }

    private IShellFileService CreatePlatformShellFiles()
    {
#if WINDOWS
        return new WindowsShellFileService(() => TryGetPlatformHandle()?.Handle ?? 0);
#else
        return new MacShellFileService(() => Clipboard, () => StorageProvider);
#endif
    }

    private void InitializeContextMenus()
    {
        if (this.FindControl<Grid>("TabStrip") is { } tabStrip)
        {
            tabStrip.ContextRequested += TabStrip_ContextRequested;
        }

        foreach (var name in new[] { "FolderTree", "ComputerTree" })
        {
            if (this.FindControl<FolderTreeList>(name) is { } folderTree)
            {
                folderTree.ContextRequested += FolderTree_ContextRequested;
            }
        }
    }

    private async void TabStrip_ContextRequested(object? sender, ContextRequestedEventArgs args)
    {
        if (sender is not Control tabStrip || this.FindControl<ListBox>("TabList") is not { } tabList)
        {
            return;
        }

        args.Handled = true;
        var keyboard = !args.TryGetPosition(tabStrip, out _);
        var tab = keyboard
            ? _viewModel.SelectedTab
            : (args.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext as WorkspaceTabViewModel;
        var anchor = keyboard && tab is not null ? tabList.ContainerFromItem(tab) as Control ?? tabStrip : tabStrip;
        await ShowContextMenuAsync(
            anchor,
            keyboard,
            _ => tab is null ? _viewModel.BuildTabBarContextMenu() : _viewModel.BuildTabContextMenu(tab, canPaste: false),
            needsClipboard: false);
    }

    private async void FolderTree_ContextRequested(object? sender, ContextRequestedEventArgs args)
    {
        if (sender is not FolderTreeList folderTree)
        {
            return;
        }

        args.Handled = true;
        var keyboard = !args.TryGetPosition(folderTree, out _);
        var node = keyboard
            ? _viewModel.SelectedTreeNode
            : (args.Source as Visual)?.FindAncestorOfType<FolderTreeItem>(includeSelf: true)?.DataContext as FolderTreeNode;
        if (!keyboard && node is { IsPlaceholder: false })
        {
            folderTree.Select(node, NavigationMethod.Pointer);
        }

        if (keyboard) folderTree.ShowSelection();
        var anchor = keyboard && node is not null ? folderTree.ContainerFromItem(node) ?? folderTree : folderTree;
        await ShowContextMenuAsync(
            anchor, keyboard, canPaste => _viewModel.BuildFolderTreeContextMenu(node, canPaste), needsClipboard: true,
            folderTree);
    }

    private async void RecentFilesButton_Click(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (sender is Control button)
        {
            await ShowContextMenuAsync(button, keyboard: true, _ => _viewModel.BuildRecentFilesMenu(), needsClipboard: false);
        }
    }

    private async Task ShowContextMenuAsync(
        Control anchor, bool keyboard, Func<bool, IReadOnlyList<ContextMenuEntry>> build, bool needsClipboard,
        FolderTreeList? tree = null)
    {
        try
        {
            var canPaste = needsClipboard && await HasFileClipboardSafeAsync();
            var flyout = CreateContextFlyout(build(canPaste));
            ShownContextFlyout = flyout;
            tree?.ReturnFocusAfter(flyout);
            flyout.ShowAt(anchor, showAtPointer: !keyboard);
        }
        catch (Exception ex)
        {
            _viewModel.StatusMessage = $"メニューを表示できません: {ex.Message}";
        }
    }

    private async Task<bool> HasFileClipboardSafeAsync()
    {
        try
        {
            return await _viewModel.ShellFiles.HasFileClipboardAsync();
        }
        catch (Exception)
        {
            return false;
        }
    }

    private MenuFlyout CreateContextFlyout(IReadOnlyList<ContextMenuEntry> entries)
    {
        var flyout = new MenuFlyout();
        AddMenuItems(flyout.Items, entries);
        return flyout;
    }

    private void AddMenuItems(ItemCollection items, IReadOnlyList<ContextMenuEntry> entries)
    {
        foreach (var entry in entries)
        {
            if (entry.IsSeparator)
            {
                items.Add(new Separator());
                continue;
            }

            var item = new MenuItem
            {
                Header = entry.Header,
                IsEnabled = entry.IsEnabled,
                InputGesture = ParseGesture(PlatformGesture(entry.Gesture)),
            };
            ShowEnterKeyName(item);
            if (entry.ToolTip is not null)
            {
                ToolTip.SetTip(item, entry.ToolTip);
            }

            if (entry.HasChildren)
            {
                AddMenuItems(item.Items, entry.Children!);
            }
            else
            {
                var captured = entry;
                item.Click += async (_, _) => await _viewModel.RunMenuEntryAsync(captured);
            }

            items.Add(item);
        }
    }

    private static void ShowEnterKeyName(MenuItem item)
    {
        if (UsesMacPlatformConventions || item.InputGesture is not { Key: Key.Enter } gesture)
        {
            return;
        }

        var text = gesture.ToString("p", null).Replace(nameof(Key.Return), nameof(Key.Enter), StringComparison.Ordinal);
        item.TemplateApplied += (_, args) =>
        {
            if (args.NameScope.Find<TextBlock>("PART_InputGestureText") is { } label)
            {
                label.Text = text;
            }
        };
    }

    private static string? PlatformGesture(string? gesture)
        => UsesMacPlatformConventions ? gesture?.Replace("Ctrl+", "Cmd+", StringComparison.Ordinal) : gesture;
}
