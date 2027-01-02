using System.Diagnostics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Fumilume.ViewModels;
using Fumilume.Views;

namespace Fumilume.Tests;

[Collection(HeadlessAppCollection.Name)]
public sealed class FolderTreeListTests(HeadlessAppFixture fixture)
{
    private const double RowHeight = 26;

    private sealed class Opened : IDisposable
    {
        private readonly MainWindowE2ETestHelper.Scope _scope = new();

        public Opened(Action<string> arrange)
        {
            Folder = Directory.CreateDirectory(Path.Combine(_scope.Path, "workspace")).FullName;
            arrange(Folder);
            MainWindowE2ETestHelper.Pump(Model.OpenFolderPathAsync(Folder));
            Tree = Window.FindControl<FolderTreeList>("FolderTree")!;
            Settle();
        }

        public string Folder { get; }
        public MainWindow Window => _scope.Window;
        public MainWindowViewModel Model => _scope.Model;
        public FolderTreeList Tree { get; }
        public FolderTreeNode Root => Model.FolderRoots.Single();
        public Vector Offset => Tree.Scroller!.Offset;

        public FolderTreeNode Child(string name) => Root.Children.Single(node => node.Name == name);

        public FolderTreeNode Expand(FolderTreeNode node)
        {
            node.IsExpanded = true;
            Until(() => node.LoadingTask?.IsCompleted == true);
            Settle();
            return node;
        }

        public FolderTreeNode Reveal(string path)
        {
            MainWindowE2ETestHelper.Pump(Model.OpenFolderFileAsync(path, false));
            Until(() => Model.SelectedFolderNode?.FullPath == path);
            Settle();
            return Model.SelectedFolderNode!;
        }

        public void Focus(FolderTreeNode node)
        {
            Tree.Select(node, NavigationMethod.Directional);
            Settle();
            Assert.Same(node, Focused);
        }

        public FolderTreeNode? Focused
            => (Window.FocusManager?.GetFocusedElement() as Visual)
                ?.FindAncestorOfType<FolderTreeItem>(includeSelf: true)?.Node;

        public void Press(Key key, RawInputModifiers modifiers = RawInputModifiers.None)
        {
            Window.KeyPress(key, modifiers, default, null);
            Settle();
        }

        public void Type(string text)
        {
            Window.KeyTextInput(text);
            Settle();
        }

        public void Settle()
        {
            for (var pass = 0; pass < 3; pass++)
            {
                Dispatcher.UIThread.RunJobs();
                Window.UpdateLayout();
            }
        }

        public bool InView(FolderTreeNode node)
        {
            if (Tree.ContainerFromItem(node) is not { IsVisible: true } row) return false;
            var top = row.TranslatePoint(default, Tree)!.Value.Y;
            return top >= -1 && top + row.Bounds.Height <= Tree.Bounds.Height + 1;
        }

        public void Dispose() => _scope.Dispose();
    }

    private static void Until(Func<bool> condition)
    {
        var elapsed = Stopwatch.StartNew();
        while (!condition() && elapsed.Elapsed < TimeSpan.FromSeconds(30))
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(1);
        }

        Assert.True(condition(), "ツリーが期待の状態になりません。");
    }

    private static void Files(string folder, int count)
    {
        for (var index = 0; index < count; index++)
        {
            File.WriteAllText(Path.Combine(folder, $"file-{index:D4}.txt"), "x");
        }
    }

    private static void Nested(string folder)
    {
        var sub = Directory.CreateDirectory(Path.Combine(folder, "sub")).FullName;
        var deep = Directory.CreateDirectory(Path.Combine(sub, "deep")).FullName;
        File.WriteAllText(Path.Combine(deep, "leaf.txt"), "x");
        File.WriteAllText(Path.Combine(folder, "apple.txt"), "x");
        File.WriteAllText(Path.Combine(folder, "banana.txt"), "x");
        File.WriteAllText(Path.Combine(folder, "cherry.txt"), "x");
    }

    [Fact]
    public void ALargeFolderCreatesOnlyTheRowsInViewAndScrollsToTheOpenedFile() => fixture.Run(() =>
    {
        using var opened = new Opened(folder => Files(folder, 90));
        var node = opened.Reveal(Path.Combine(opened.Folder, "file-0080.txt"));

        Assert.InRange(opened.Tree.GetVisualDescendants().OfType<FolderTreeItem>().Count(), 1, 59);
        Assert.True(opened.InView(node));
        Assert.Contains(":selected", opened.Tree.ContainerFromItem(node)!.Classes);
        var expected = opened.Model.FolderRows.Count * RowHeight;
        Assert.InRange(opened.Tree.Scroller!.Extent.Height, expected * 0.98, expected * 1.02);
    });

    [Fact]
    public void KeysMoveAndExpandLikeATree() => fixture.Run(() =>
    {
        using var opened = new Opened(Nested);
        var root = opened.Root;
        var sub = opened.Child("sub");
        opened.Focus(root);

        opened.Press(Key.Down);
        Assert.Same(sub, opened.Focused);
        opened.Press(Key.Right);
        Until(() => sub.LoadingTask?.IsCompleted == true);
        opened.Settle();
        Assert.True(sub.IsExpanded);
        var deep = sub.Children.Single(node => node.Name == "deep");
        opened.Press(Key.Right);
        Assert.Same(deep, opened.Focused);
        opened.Press(Key.Left);
        Assert.Same(sub, opened.Focused);
        opened.Press(Key.Left);
        Assert.False(sub.IsExpanded);
        opened.Press(Key.Up);
        Assert.Same(root, opened.Focused);
        opened.Press(Key.End);
        Assert.Same(opened.Child("cherry.txt"), opened.Model.SelectedFolderNode);
        opened.Press(Key.Home);
        Assert.Same(root, opened.Focused);
        opened.Press(Key.Multiply);
        Assert.True(sub.IsExpanded);
        opened.Press(Key.Divide);
        Assert.False(root.IsExpanded);
        Assert.False(sub.IsExpanded);
        opened.Press(Key.Add);
        Assert.True(root.IsExpanded);
        opened.Press(Key.Subtract);
        Assert.False(root.IsExpanded);
        opened.Press(Key.Right);
        opened.Type("c");
        opened.Type("h");
        Assert.Same(opened.Child("cherry.txt"), opened.Focused);
    });

    [Fact]
    public void AnArrowKeyAfterScrollingAwayReturnsToTheNeighbouringRow() => fixture.Run(() =>
    {
        using var opened = new Opened(folder => Files(folder, 90));
        opened.Focus(opened.Child("file-0005.txt"));
        opened.Tree.Scroller!.Offset = new Vector(0, opened.Tree.Scroller.Extent.Height);
        opened.Settle();

        opened.Press(Key.Up);

        var previous = opened.Child("file-0004.txt");
        Assert.Same(previous, opened.Model.SelectedFolderNode);
        Assert.True(opened.InView(previous));
    });

    [Fact]
    public void AFileOpenedWhileThePanelIsClosedIsInViewWhenItReopens() => fixture.Run(() =>
    {
        using var opened = new Opened(folder => Files(folder, 90));
        opened.Reveal(Path.Combine(opened.Folder, "file-0001.txt"));

        opened.Model.SidePanel.IsOpen = false;
        opened.Settle();
        var node = opened.Reveal(Path.Combine(opened.Folder, "file-0080.txt"));
        opened.Model.SidePanel.IsOpen = true;
        opened.Settle();

        Assert.True(opened.InView(node));
    });

    [Fact]
    public void AutomationShowsATreeOfItemsAtTheTopAndAfterScrolling() => fixture.Run(() =>
    {
        using var opened = new Opened(folder =>
        {
            var sub = Directory.CreateDirectory(Path.Combine(folder, "sub")).FullName;
            Files(sub, 90);
        });
        var sub = opened.Expand(opened.Child("sub"));
        AssertTree();

        opened.Tree.Scroller!.Offset = new Vector(0, 40 * RowHeight);
        opened.Settle();
        Assert.False(opened.InView(sub));
        AssertTree();

        void AssertTree()
        {
            var tree = ControlAutomationPeer.CreatePeerForElement(opened.Tree);
            Assert.Equal(AutomationControlType.Tree, tree.GetAutomationControlType());
            var rootPeer = Assert.Single(tree.GetChildren());
            var subPeer = Assert.Single(Items(rootPeer));
            var files = Items(subPeer);

            Assert.Equal("workspace", rootPeer.GetName());
            Assert.Equal("sub", subPeer.GetName());
            Assert.NotEmpty(files);
            Assert.Same(rootPeer, subPeer.GetParent());
            Assert.All(files, file => Assert.Same(subPeer, file.GetParent()));
            Assert.Equal(
                ExpandCollapseState.Expanded,
                subPeer.GetProvider<IExpandCollapseProvider>()!.ExpandCollapseState);
            Assert.Equal(
                ExpandCollapseState.LeafNode,
                files[0].GetProvider<IExpandCollapseProvider>()!.ExpandCollapseState);
        }

        static AutomationPeer[] Items(AutomationPeer peer)
            => [.. peer.GetChildren().Where(child => child.GetAutomationControlType() == AutomationControlType.TreeItem)];
    });
}
