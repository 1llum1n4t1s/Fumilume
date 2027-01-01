using System.Diagnostics;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Avalonia.Threading;
using AvaloniaEdit;
using Fumilume.Services;
using Fumilume.ViewModels;
using Fumilume.Views;

namespace Fumilume.Tests;

/// <summary>実ファイルと実ウィンドウを通し、フォルダ操作で本文を失わないことを確認する。</summary>
[Collection(HeadlessAppCollection.Name)]
public sealed class FolderExplorerIntegrationTests(HeadlessAppFixture fixture)
{
    [Fact]
    public void ExplorerButtonShowsOpenFolderEntryAndOtherPanelsHideWhileItIsSelected() => fixture.Run(() =>
    {
        using var storage = new TemporaryStorage();
        Assert.True(SessionStateService.Save(new SessionState { FolderTreeVisible = false }));
        using var scope = new WindowScope();
        scope.Window.Width = 720;
        scope.Window.UpdateLayout();
        var panel = scope.Window.FindControl<Grid>("FolderExplorerRoot")!;
        var outline = scope.Window.FindControl<ListBox>("OutlineList")!;
        var bookmarks = scope.Window.FindControl<ListBox>("BookmarkList")!;
        scope.ViewModel.SidePanel.Kind = SidePanelKind.Outline;
        Dispatcher.UIThread.RunJobs();
        scope.Window.UpdateLayout();
        Assert.False(panel.IsEffectivelyVisible);
        Assert.True(outline.IsEffectivelyVisible);
        var explorerButton = scope.Window.GetVisualDescendants().OfType<Button>()
            .Single(button => button.Classes.Contains("panelswitch")
                && Equals(button.CommandParameter, SidePanelKind.Explorer));
        explorerButton.Command!.Execute(explorerButton.CommandParameter);
        Dispatcher.UIThread.RunJobs();
        scope.Window.UpdateLayout();
        Assert.True(scope.ViewModel.IsFolderTreeVisible);
        Assert.Contains("active", explorerButton.Classes);
        Assert.False(outline.IsEffectivelyVisible);
        Assert.False(bookmarks.IsEffectivelyVisible);
        Assert.True(panel.IsEffectivelyVisible);
        Assert.True(panel.Bounds.Width >= 140);
        var open = scope.Window.FindControl<Button>("OpenFolderButton")!;
        Assert.NotNull(open);
        Assert.True(open.IsEffectivelyVisible);
        Assert.Same(scope.ViewModel.OpenFolderCommand, open.Command);
        Assert.Empty(scope.ViewModel.FolderRoots);
        var content = scope.Window.FindControl<Border>("ContentIsland")!;
        var rightEdge = content.TranslatePoint(new Point(content.Bounds.Width, 0), scope.Window)!.Value.X;
        Assert.True(rightEdge <= scope.Window.Bounds.Width);
        scope.Window.KeyPress(Key.B, RawInputModifiers.Control, default, null);
        Dispatcher.UIThread.RunJobs();
        Assert.False(panel.IsEffectivelyVisible);
        Assert.True(outline.IsEffectivelyVisible);
        scope.Window.KeyPress(Key.B, RawInputModifiers.Control, default, null);
        Dispatcher.UIThread.RunJobs();
        Assert.True(open.IsEffectivelyVisible);
        Complete(scope.ViewModel.OpenFolderPathAsync(storage.Path));
        Assert.False(open.IsEffectivelyVisible);
        Assert.True(scope.Window.FindControl<TreeView>("FolderTree")!.IsEffectivelyVisible);
        scope.ViewModel.CloseFolderCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        Assert.True(panel.IsEffectivelyVisible);
        Assert.True(open.IsEffectivelyVisible);
    });

    [Fact]
    public void TreeLoadsChildrenOnExpansionAndReflectsExternalChanges() => fixture.Run(() =>
    {
        using var storage = new TemporaryStorage();
        var folder = Directory.CreateDirectory(Path.Combine(storage.Path, "workspace")).FullName;
        var nested = Directory.CreateDirectory(Path.Combine(folder, "nested")).FullName;
        File.WriteAllText(Path.Combine(nested, "inside.txt"), "日本語\r\n本文");
        File.WriteAllText(Path.Combine(folder, "root.txt"), "root");
        using var scope = new WindowScope();
        Complete(scope.ViewModel.OpenFolderPathAsync(folder));
        Dispatcher.UIThread.RunJobs();

        var tree = Assert.IsType<TreeView>(scope.Window.FindControl<TreeView>("FolderTree"));
        Assert.True(scope.ViewModel.HasFolder);
        Assert.True(scope.ViewModel.IsFolderTreeVisible);
        Assert.True(tree.IsEffectivelyVisible);
        Assert.Same(scope.ViewModel.FolderRoots, tree.ItemsSource);
        var root = Assert.Single(scope.ViewModel.FolderRoots);
        root.IsExpanded = true;
        Until(() => root.Children.Any(node => node.Name == "nested"));
        var child = root.Children.Single(node => node.Name == "nested");
        Assert.True(child.IsDirectory);
        Assert.DoesNotContain(child.Children, node => node.Name == "inside.txt");
        child.IsExpanded = true;
        Until(() => child.Children.Any(node => node.Name == "inside.txt"));
        Complete(scope.ViewModel.OpenFolderNodeAsync(child.Children.Single(node => node.Name == "inside.txt"), false));
        Assert.Equal("日本語\r\n本文", scope.ViewModel.SelectedDocument!.Text);
        Assert.Same(scope.ViewModel.SelectedDocument.EditorDocument, scope.Window.FindControl<TextEditor>("Editor")!.Document);

        var selectedPath = scope.ViewModel.SelectedDocument!.FilePath;
        var created = Path.Combine(folder, "created.txt");
        File.WriteAllText(created, "created");
        Until(() => scope.ViewModel.FolderRoots.Single().Children.Any(node => node.Name == "created.txt"));
        Assert.Equal(selectedPath, scope.ViewModel.SelectedFolderNode?.FullPath);
        Assert.Same(scope.ViewModel.SelectedFolderNode, tree.SelectedItem);
        File.Move(created, Path.Combine(folder, "renamed.txt"));
        Until(() => scope.ViewModel.FolderRoots.Single().Children.Any(node => node.Name == "renamed.txt")
            && scope.ViewModel.FolderRoots.Single().Children.All(node => node.Name != "created.txt"));
        Assert.Equal(selectedPath, scope.ViewModel.SelectedFolderNode?.FullPath);
        Assert.Same(scope.ViewModel.SelectedFolderNode, tree.SelectedItem);
        File.Delete(Path.Combine(folder, "renamed.txt"));
        Until(() => scope.ViewModel.FolderRoots.Single().Children.All(node => node.Name != "renamed.txt"));
        scope.ViewModel.CollapseFoldersCommand.Execute(null);
        Assert.False(scope.ViewModel.FolderRoots.Single().IsExpanded);
        File.WriteAllText(Path.Combine(folder, "collapsed.txt"), "collapsed");
        Until(() => scope.ViewModel.FolderRoots.Single().Children.Any(node => node.Name == "collapsed.txt"));
        Assert.False(scope.ViewModel.FolderRoots.Single().IsExpanded);
        scope.ViewModel.CloseFolderCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        Assert.False(scope.ViewModel.HasFolder);
        Assert.False(tree.IsEffectivelyVisible);
        Assert.Equal("日本語\r\n本文", scope.ViewModel.SelectedDocument.Text);
    });

    [Fact]
    public void PreviewReplacementPreservesEditedPinnedAndSavedDocuments() => fixture.Run(() =>
    {
        using var storage = new TemporaryStorage();
        var first = Path.Combine(storage.Path, "first.txt");
        var second = Path.Combine(storage.Path, "second.txt");
        File.WriteAllText(first, "first");
        File.WriteAllText(second, "second");
        using var scope = new WindowScope();
        Complete(scope.ViewModel.OpenFolderPathAsync(storage.Path));
        Complete(scope.ViewModel.OpenFolderFileAsync(first, false));
        var preview = scope.ViewModel.SelectedDocument!;
        Assert.True(preview.IsPreview);
        Complete(Task.WhenAll(scope.ViewModel.OpenFolderFileAsync(first, false), scope.ViewModel.OpenFolderFileAsync(first, false)));
        Assert.Same(preview, scope.ViewModel.SelectedDocument);
        Assert.Single(scope.ViewModel.Documents, document => document.FilePath == first);
        Complete(scope.ViewModel.OpenFolderFileAsync(second, false));
        Assert.DoesNotContain(preview, scope.ViewModel.Tabs);
        var edited = scope.ViewModel.SelectedDocument!;
        scope.Window.FindControl<TextEditor>("Editor")!.Document.Insert(0, "未保存:");
        Assert.True(edited.IsModified);
        Assert.False(edited.IsPreview);
        Complete(scope.ViewModel.OpenFolderFileAsync(first, false));
        Assert.Contains(edited, scope.ViewModel.Tabs);
        Assert.Equal("未保存:second", edited.Text);
        var pinned = scope.ViewModel.SelectedDocument!;
        pinned.TogglePinCommand.Execute(null);
        Assert.True(pinned.IsPinned);
        Assert.False(pinned.IsPreview);
        Complete(scope.ViewModel.OpenFolderFileAsync(second, true));
        Assert.Same(edited, scope.ViewModel.SelectedDocument);
        Assert.False(edited.IsPreview);
        Complete(scope.ViewModel.SaveCommand.ExecuteAsync(null));
        Assert.Equal("未保存:second", File.ReadAllText(second));
        Assert.False(edited.IsModified);
        Assert.False(edited.IsPreview);
        Assert.Contains(pinned, scope.ViewModel.Tabs);
    });

    [Fact]
    public void FolderAndUnsavedDocumentSurviveRestartAndMissingFolderIsRecoverable() => fixture.Run(() =>
    {
        using var storage = new TemporaryStorage();
        var folder = Directory.CreateDirectory(Path.Combine(storage.Path, "workspace")).FullName;
        var file = Path.Combine(folder, "restore.txt");
        File.WriteAllText(file, "disk");
        using (var first = new WindowScope())
        {
            Complete(first.ViewModel.OpenFolderPathAsync(folder));
            Complete(first.ViewModel.OpenFolderFileAsync(file, false));
            first.Window.FindControl<TextEditor>("Editor")!.Document.Insert(0, "未保存:");
            Complete(first.ViewModel.PersistSessionStateAsync());
        }
        using var restored = new WindowScope();
        Until(() => restored.ViewModel.HasFolder && restored.ViewModel.Documents.Any(document => document.FilePath == file));
        Assert.Equal(folder, restored.ViewModel.FolderPath);
        var document = restored.ViewModel.Documents.Single(document => document.FilePath == file);
        Assert.Equal("未保存:disk", document.Text);
        Assert.True(document.IsModified);
        Assert.False(document.IsPreview);
        restored.ViewModel.CloseFolderCommand.Execute(null);
        Complete(restored.ViewModel.OpenFolderPathAsync(Path.Combine(folder, "missing")));
        Assert.False(restored.ViewModel.HasFolder);
        Complete(restored.ViewModel.OpenFolderPathAsync(folder));
        Assert.True(restored.ViewModel.HasFolder);
        Assert.Contains(document, restored.ViewModel.Tabs);
    });

    [Fact]
    public void PermanentOpenAndSavePromoteCleanPreviewBeforeAnotherSelection() => fixture.Run(() =>
    {
        using var storage = new TemporaryStorage();
        var first = Path.Combine(storage.Path, "permanent.txt");
        var second = Path.Combine(storage.Path, "saved.txt");
        var third = Path.Combine(storage.Path, "next.txt");
        File.WriteAllText(first, "permanent");
        File.WriteAllText(second, "saved\r\n");
        File.WriteAllText(third, "next");
        using var scope = new WindowScope();
        Complete(scope.ViewModel.OpenFolderPathAsync(storage.Path));
        Complete(scope.ViewModel.OpenFolderFileAsync(first, false));
        var permanent = scope.ViewModel.SelectedDocument!;
        Assert.True(permanent.IsPreview);
        Complete(scope.ViewModel.OpenFolderFileAsync(first, true));
        Assert.Same(permanent, scope.ViewModel.SelectedDocument);
        Assert.False(permanent.IsPreview);
        Complete(scope.ViewModel.OpenFolderFileAsync(second, false));
        var saved = scope.ViewModel.SelectedDocument!;
        Assert.True(saved.IsPreview);
        Complete(scope.ViewModel.SaveCommand.ExecuteAsync(null));
        Assert.False(saved.IsPreview);
        Assert.Equal("saved\r\n", File.ReadAllText(second));
        Complete(scope.ViewModel.OpenFolderFileAsync(third, false));
        Assert.Contains(permanent, scope.ViewModel.Tabs);
        Assert.Contains(saved, scope.ViewModel.Tabs);
        Assert.True(scope.ViewModel.SelectedDocument!.IsPreview);
        Assert.Single(scope.ViewModel.Tabs, tab => tab.IsPreview);
    });
    [Fact]
    public void TreePointerInputOpensPreviewAndDoubleClickMakesItPermanent() => fixture.Run(() =>
    {
        using var storage = new TemporaryStorage();
        var folder = Directory.CreateDirectory(Path.Combine(storage.Path, "workspace")).FullName;
        var file = Path.Combine(folder, "click.txt");
        File.WriteAllText(file, "pointer経路");
        using var scope = new WindowScope();
        scope.Window.Width = 720;
        scope.Window.UpdateLayout();
        Complete(scope.ViewModel.OpenFolderPathAsync(folder));
        var tree = scope.Window.FindControl<TreeView>("FolderTree")!;
        Until(() => tree.GetVisualDescendants().OfType<TextBlock>().Any(label => label.Text == "click.txt"));
        var folderPanel = scope.Window.FindControl<Grid>("FolderExplorerRoot")!;
        var tabsPanel = scope.Window.FindControl<Grid>("SidePanelRoot")!;
        var editor = scope.Window.FindControl<TextEditor>("Editor")!;
        Assert.True(folderPanel.Bounds.Width >= 140);
        Assert.True(tabsPanel.Bounds.Width > 0);
        Assert.True(editor.Bounds.Width > 100);
        Assert.Equal(tabsPanel.Bounds.Width, folderPanel.Bounds.Width, precision: 1);
        Assert.Equal(tabsPanel.TranslatePoint(default, scope.Window)!.Value.X,
            folderPanel.TranslatePoint(default, scope.Window)!.Value.X, precision: 1);
        Assert.True(tabsPanel.TranslatePoint(new Point(tabsPanel.Bounds.Width, 0), scope.Window)!.Value.X
            <= editor.TranslatePoint(default, scope.Window)!.Value.X);
        var label = tree.GetVisualDescendants().OfType<TextBlock>().Single(item => item.Text == "click.txt");
        var point = label.TranslatePoint(new Point(label.Bounds.Width / 2, label.Bounds.Height / 2), scope.Window)!.Value;
        scope.Window.MouseDown(point, MouseButton.Left);
        scope.Window.MouseUp(point, MouseButton.Left);
        Until(() => scope.ViewModel.SelectedDocument?.FilePath == file);
        var document = scope.ViewModel.SelectedDocument!;
        Assert.True(document.IsPreview);
        scope.Window.MouseDown(point, MouseButton.Left);
        scope.Window.MouseUp(point, MouseButton.Left);
        Until(() => !document.IsPreview, "入力操作で一時タブが固定されない");
        Assert.Same(document, scope.ViewModel.SelectedDocument);
        Assert.Single(scope.ViewModel.Documents, item => item.FilePath == file);
    });
    [Fact]
    public void SidePanelToggleButtonCollapsesAndRestoresTheLeftPane() => fixture.Run(() =>
    {
        using var scope = new WindowScope();
        scope.Window.Width = 1000;
        scope.Window.Height = 700;
        scope.Window.UpdateLayout();
        var root = scope.Window.FindControl<Grid>("SidePanelRoot")!;
        var button = scope.Window.FindControl<Button>("SidePanelToggleButton")!;
        var tabs = scope.Window.FindControl<Grid>("TabStrip")!;
        var openWidth = root.Bounds.Width;
        Assert.True(openWidth > 100);

        button.Command!.Execute(null);
        scope.Window.UpdateLayout();
        Assert.False(scope.ViewModel.SidePanel.IsOpen);
        Assert.False(root.IsEffectivelyVisible);
        Assert.True(button.IsEffectivelyVisible);
        var island = scope.Window.FindControl<Border>("ContentIsland")!;
        var islandLeft = island.TranslatePoint(default, scope.Window)!.Value.X;
        var islandRight = island.TranslatePoint(new Point(island.Bounds.Width, 0), scope.Window)!.Value.X;
        Assert.Equal(scope.Window.Bounds.Width - islandRight, islandLeft, 1);
        Assert.Equal(islandLeft, tabs.Bounds.X, 1);

        button.Command!.Execute(null);
        scope.Window.UpdateLayout();
        Assert.True(root.IsEffectivelyVisible);
        Assert.Equal(openWidth, root.Bounds.Width, 1);
    });

    [Fact]
    public void SidePanelButtonsShowOneFaceAtFullHeightAndRestartKeepsTheChoice() => fixture.Run(() =>
    {
        using var storage = new TemporaryStorage();
        var folder = Directory.CreateDirectory(Path.Combine(storage.Path, "workspace")).FullName;
        var file = Path.Combine(folder, "sidebar.txt");
        const string text = "1面だけを全高で使う\r\n本文は維持する";
        File.WriteAllText(file, text);
        double sharedWidth;
        using (var scope = new WindowScope())
        {
            scope.Window.Width = 1000;
            scope.Window.Height = 700;
            Complete(scope.ViewModel.OpenFolderPathAsync(folder));
            Complete(scope.ViewModel.OpenFolderFileAsync(file, true));
            scope.Window.UpdateLayout();
            var root = scope.Window.FindControl<Grid>("SidePanelRoot")!;
            var explorer = scope.Window.FindControl<Grid>("FolderExplorerRoot")!;
            var outline = scope.Window.FindControl<ListBox>("OutlineList")!;
            var bookmarks = scope.Window.FindControl<ListBox>("BookmarkList")!;
            Assert.Null(scope.Window.FindControl<GridSplitter>("FolderTreeSplitter"));
            Assert.True(scope.ViewModel.IsFolderTreeVisible);
            Assert.True(explorer.IsEffectivelyVisible);
            Assert.False(outline.IsEffectivelyVisible);
            Assert.False(bookmarks.IsEffectivelyVisible);
            // ボタン行を除いた全高をエクスプローラーが使う。
            Assert.True(explorer.Bounds.Height > root.Bounds.Height - 60);
            AssertLayout(scope.Window);

            var workspace = scope.Window.FindControl<Grid>("WorkspaceGrid")!;
            var widthSplitter = Assert.Single(workspace.Children.OfType<GridSplitter>(),
                item => item.ResizeDirection == GridResizeDirection.Columns);
            var initialWidth = root.Bounds.Width;
            Drag(scope.Window, widthSplitter, new Vector(-40, 0));
            sharedWidth = root.Bounds.Width;
            Assert.True(sharedWidth < initialWidth - 20, "横幅の分割線のドラッグが反映されません。");
            AssertLayout(scope.Window);

            scope.Window.Width = 720;
            scope.Window.Height = 460;
            Dispatcher.UIThread.RunJobs();
            scope.Window.UpdateLayout();
            AssertLayout(scope.Window);
            Assert.True(explorer.Bounds.Height > root.Bounds.Height - 60);

            foreach (var kind in new[] { SidePanelKind.Outline, SidePanelKind.Bookmarks })
            {
                scope.ViewModel.SidePanel.Kind = kind;
                scope.Window.UpdateLayout();
                Assert.False(explorer.IsEffectivelyVisible);
                Assert.Equal(kind is SidePanelKind.Outline, outline.IsEffectivelyVisible);
                Assert.Equal(kind is SidePanelKind.Bookmarks, bookmarks.IsEffectivelyVisible);
                // Ctrl+B は直前の面との往復。
                scope.Window.KeyPress(Key.B, RawInputModifiers.Control, default, null);
                Dispatcher.UIThread.RunJobs();
                scope.Window.UpdateLayout();
                Assert.Equal(SidePanelKind.Explorer, scope.ViewModel.SidePanel.Kind);
                Assert.True(explorer.IsEffectivelyVisible);
                Assert.False(outline.IsEffectivelyVisible);
                Assert.False(bookmarks.IsEffectivelyVisible);
                AssertLayout(scope.Window);
                scope.Window.KeyPress(Key.B, RawInputModifiers.Control, default, null);
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(kind, scope.ViewModel.SidePanel.Kind);
                Assert.False(explorer.IsEffectivelyVisible);
            }

            scope.ViewModel.SidePanel.Kind = SidePanelKind.Bookmarks;
            Assert.Equal(text, scope.ViewModel.SelectedDocument!.Text);
            Complete(scope.ViewModel.PersistSessionStateAsync());
        }

        Assert.Equal(sharedWidth, SettingsService.Load().SidePanelWidth, precision: 1);
        Assert.Equal(nameof(SidePanelKind.Bookmarks), SettingsService.Load().SidePanel);
        using (var restored = new WindowScope(SettingsService.Load()))
        {
            Until(() => restored.ViewModel.HasFolder && restored.ViewModel.SelectedDocument?.FilePath == file
                && restored.ViewModel.SidePanel.Kind == SidePanelKind.Bookmarks);
            restored.Window.UpdateLayout();
            Assert.False(restored.ViewModel.IsFolderTreeVisible);
            Assert.False(restored.Window.FindControl<Grid>("FolderExplorerRoot")!.IsEffectivelyVisible);
            Assert.True(restored.Window.FindControl<ListBox>("BookmarkList")!.IsEffectivelyVisible);
            // 前回の窓は狭く表示幅が抑えられているので、広げると利用者が決めた幅で出る。
            restored.Window.Width = 1000;
            Dispatcher.UIThread.RunJobs();
            restored.Window.UpdateLayout();
            Assert.Equal(sharedWidth, restored.Window.FindControl<Grid>("SidePanelRoot")!.Bounds.Width, precision: 1);
            restored.ViewModel.SidePanel.Kind = SidePanelKind.Explorer;
            Complete(restored.ViewModel.PersistSessionStateAsync());
        }

        using (var explorerRestored = new WindowScope(SettingsService.Load()))
        {
            Until(() => explorerRestored.ViewModel.HasFolder && explorerRestored.ViewModel.SelectedDocument?.FilePath == file);
            explorerRestored.Window.UpdateLayout();
            Assert.Equal(SidePanelKind.Explorer, explorerRestored.ViewModel.SidePanel.Kind);
            Assert.True(explorerRestored.Window.FindControl<Grid>("FolderExplorerRoot")!.IsEffectivelyVisible);
            Assert.False(explorerRestored.Window.FindControl<ListBox>("BookmarkList")!.IsEffectivelyVisible);
            Assert.Equal(text, File.ReadAllText(file));
        }
    });

    private static void AssertLayout(MainWindow window)
    {
        window.UpdateLayout();
        var panel = window.FindControl<Grid>("SidePanelRoot")!;
        var content = window.FindControl<Border>("ContentIsland")!;
        var editor = window.FindControl<TextEditor>("Editor")!;
        Assert.True(panel.IsEffectivelyVisible);
        Assert.True(panel.TranslatePoint(new Point(panel.Bounds.Width, 0), window)!.Value.X
            <= content.TranslatePoint(default, window)!.Value.X);
        Assert.True(content.TranslatePoint(new Point(content.Bounds.Width, content.Bounds.Height), window)!.Value.X <= window.Bounds.Width + 1);
        Assert.True(content.TranslatePoint(new Point(content.Bounds.Width, content.Bounds.Height), window)!.Value.Y <= window.Bounds.Height + 1);
        Assert.True(editor.Bounds.Width > 100);
        Assert.True(editor.Bounds.Height > 100);
    }


    private static void Drag(MainWindow window, GridSplitter splitter, Vector distance)
    {
        window.UpdateLayout();
        if (HeadlessAppFixture.UsesSkia) AvaloniaHeadlessPlatform.ForceRenderTimerTick(3);
        var start = splitter.TranslatePoint(new Point(splitter.Bounds.Width / 2, splitter.Bounds.Height / 2), window)!.Value;
        window.MouseDown(start, MouseButton.Left);
        window.MouseMove(start + distance / 2, RawInputModifiers.LeftMouseButton);
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        window.MouseMove(start + distance, RawInputModifiers.LeftMouseButton);
        window.MouseUp(start + distance, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }
    [Fact]
    public void EnterPromotesPreviewAndTreeShortcutPreservesTheDocument() => fixture.Run(() =>
    {
        using var storage = new TemporaryStorage();
        var folder = Directory.CreateDirectory(Path.Combine(storage.Path, "workspace")).FullName;
        var file = Path.Combine(folder, "keyboard.txt");
        File.WriteAllText(file, "keyboard経路");
        using var scope = new WindowScope();
        Complete(scope.ViewModel.OpenFolderPathAsync(folder));
        Complete(scope.ViewModel.OpenFolderFileAsync(file, false));
        var tree = scope.Window.FindControl<TreeView>("FolderTree")!;
        var document = scope.ViewModel.SelectedDocument!;
        Until(() => scope.ViewModel.SelectedFolderNode?.FullPath == file, "開いた文書がツリーへ選択反映されない");
        Assert.True(tree.Focus(), "TreeView.Focus失敗");
        Assert.True(tree.IsKeyboardFocusWithin, "TreeView内にフォーカスなし");
        scope.Window.KeyPress(Key.Enter, RawInputModifiers.None, default, null);
        Until(() => !document.IsPreview, "入力操作で一時タブが固定されない");
        Assert.True(scope.Window.FindControl<TextEditor>("Editor")!.IsKeyboardFocusWithin, "Enter後エディタにフォーカスなし");
        scope.Window.KeyPress(Key.B, RawInputModifiers.Control, default, null);
        Dispatcher.UIThread.RunJobs();
        Assert.False(scope.ViewModel.IsFolderTreeVisible);
        Assert.False(tree.IsEffectivelyVisible);
        scope.Window.KeyPress(Key.B, RawInputModifiers.Control, default, null);
        Dispatcher.UIThread.RunJobs();
        Assert.True(scope.ViewModel.IsFolderTreeVisible);
        Assert.True(tree.IsEffectivelyVisible);
        Assert.Same(document, scope.ViewModel.SelectedDocument);
        Assert.Equal("keyboard経路", document.Text);
    });
    [Fact]
    public void PointerFocusAllowsArrowSelectionAndFolderExpansion() => fixture.Run(() =>
    {
        using var storage = new TemporaryStorage();
        var folder = Directory.CreateDirectory(Path.Combine(storage.Path, "workspace")).FullName;
        Directory.CreateDirectory(Path.Combine(folder, "nested"));
        File.WriteAllText(Path.Combine(folder, "nested", "child.txt"), "child");
        File.WriteAllText(Path.Combine(folder, "a.txt"), "a");
        File.WriteAllText(Path.Combine(folder, "b.txt"), "b");
        using var scope = new WindowScope();
        Complete(scope.ViewModel.OpenFolderPathAsync(folder));
        var tree = scope.Window.FindControl<TreeView>("FolderTree")!;
        ClickName("a.txt");
        Until(() => scope.ViewModel.SelectedDocument?.DisplayName == "a.txt");
        Assert.True(tree.IsKeyboardFocusWithin);
        scope.Window.KeyPress(Key.Down, RawInputModifiers.None, default, null);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("b.txt", scope.ViewModel.SelectedFolderNode?.Name);
        scope.Window.KeyPress(Key.Up, RawInputModifiers.None, default, null);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("a.txt", scope.ViewModel.SelectedFolderNode?.Name);
        ClickName("nested");
        var nested = scope.ViewModel.FolderRoots.Single().Children.Single(node => node.Name == "nested");
        Until(() => nested.IsExpanded && !nested.IsLoading);
        Assert.True(tree.IsKeyboardFocusWithin);
        scope.Window.KeyPress(Key.Left, RawInputModifiers.None, default, null);
        Dispatcher.UIThread.RunJobs();
        Assert.False(nested.IsExpanded);
        scope.Window.KeyPress(Key.Right, RawInputModifiers.None, default, null);
        Dispatcher.UIThread.RunJobs();
        Assert.True(nested.IsExpanded);

        scope.Window.UpdateLayout();
        var rows = tree.GetVisualDescendants().OfType<Border>()
            .Where(item => item.Name == "PART_LayoutRoot" && item.IsEffectivelyVisible).ToArray();
        Assert.True(rows.Length >= 5, "展開した子階層を含む行が表示されません。");
        foreach (var row in rows)
        {
            Assert.InRange(row.Bounds.Height, 23.5, 24.5);
            foreach (var label in row.GetVisualDescendants().OfType<TextBlock>().Where(item => item.IsEffectivelyVisible))
            {
                var origin = label.TranslatePoint(default, row)!.Value;
                Assert.True(origin.Y >= 0 && origin.Y + label.Bounds.Height <= row.Bounds.Height,
                    "コンパクトな行から文字またはアイコンがはみ出しています。");
            }
        }
        ClickName("child.txt");
        Until(() => scope.ViewModel.SelectedDocument?.DisplayName == "child.txt");
        Assert.Equal("child", scope.ViewModel.SelectedDocument!.Text);

        if (Environment.GetEnvironmentVariable("FUMILUME_E2E_ARTIFACTS") is { Length: > 0 } directory)
        {
            Directory.CreateDirectory(directory);
            File.WriteAllText(Path.Combine(directory, "folder-tree-density.json"),
                JsonSerializer.Serialize(new { HeadlessAppFixture.UsesSkia,
                    RowHeights = rows.Select(row => row.Bounds.Height).ToArray(),
                    OpenedFile = scope.ViewModel.SelectedDocument!.DisplayName,
                    Text = scope.ViewModel.SelectedDocument.Text }, new JsonSerializerOptions { WriteIndented = true }));
            if (HeadlessAppFixture.UsesSkia)
            {
                AvaloniaHeadlessPlatform.ForceRenderTimerTick(3);
                using var frame = scope.Window.CaptureRenderedFrame();
                Assert.NotNull(frame);
                frame.Save(Path.Combine(directory, "folder-tree-density.png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
            }
        }

        void ClickName(string name)
        {
            Until(() => tree.GetVisualDescendants().OfType<TextBlock>().Any(item => item.Text == name));
            var label = tree.GetVisualDescendants().OfType<TextBlock>().Single(item => item.Text == name);
            var point = label.TranslatePoint(new Point(label.Bounds.Width / 2, label.Bounds.Height / 2), scope.Window)!.Value;
            scope.Window.MouseDown(point, MouseButton.Left);
            scope.Window.MouseUp(point, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
        }
    });
    private static void Complete(Task task)
    {
        Until(() => task.IsCompleted);
        task.GetAwaiter().GetResult();
        Dispatcher.UIThread.RunJobs();
    }

    private static void Until(Func<bool> condition, string? reason = null)
    {
        var elapsed = Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(elapsed.Elapsed < TimeSpan.FromSeconds(15), reason ?? "フォルダ操作の完了を15秒待っても期待した状態になりませんでした。");
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(10);
        }
        Dispatcher.UIThread.RunJobs();
    }

    [Fact]
    public void RestoringTheSessionFolderKeepsAClosedSidePanelClosed() => fixture.Run(() =>
    {
        using var storage = new TemporaryStorage();
        var folder = Directory.CreateDirectory(Path.Combine(storage.Path, "workspace")).FullName;
        Assert.True(SessionStateService.Save(new SessionState { FolderPath = folder, FolderTreeVisible = true }));
        var settings = new AppSettings { SidePanelOpen = false };
        SettingsService.Save(settings);
        using var scope = new WindowScope(settings);

        Assert.True(scope.ViewModel.HasFolder);
        Assert.Equal(SidePanelKind.Explorer, scope.ViewModel.SidePanel.Kind);
        Assert.False(scope.ViewModel.SidePanel.IsOpen);
        Assert.False(SettingsService.Load().SidePanelOpen);

        // 利用者がフォルダを開く操作は、閉じたパネルを開く。
        Complete(scope.ViewModel.OpenFolderPathAsync(folder));
        Assert.True(scope.ViewModel.SidePanel.IsOpen);
    });

    private sealed class WindowScope : IDisposable
    {
        public WindowScope(AppSettings? settings = null)
        {
            settings ??= new AppSettings();
            settings.CheckUpdatesOnStartup = false;
            settings.RestoreSession = true;
            Window = new MainWindow(settings);
            ViewModel = (MainWindowViewModel)Window.DataContext!;
            Window.Show();
            Complete(ViewModel.PersistSessionStateAsync());
        }

        public MainWindow Window { get; }
        public MainWindowViewModel ViewModel { get; }

        public void Dispose()
        {
            Window.Close();
            Until(() => !Window.IsVisible);
        }
    }
}
