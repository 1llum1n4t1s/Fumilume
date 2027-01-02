using System.Diagnostics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using Fumilume.Services;
using Fumilume.ViewModels;
using Fumilume.Views;

namespace Fumilume.Tests;

[Collection(HeadlessAppCollection.Name)]
public sealed class FolderTreeFocusTests(HeadlessAppFixture fixture)
{
    private enum Place { Row, List, Body, OtherApp, Menu, Dialog }

    private sealed class Stage : IDisposable
    {
        private readonly MainWindowE2ETestHelper.Scope _scope = new();

        public Stage(int files = 60, bool defaultHeight = false, string? extraFolder = null)
        {
            if (!defaultHeight) Window.Height = Window.MinHeight;
            Folder = Directory.CreateDirectory(Path.Combine(_scope.Path, "workspace")).FullName;
            var deep = Directory.CreateDirectory(Path.Combine(Folder, "sub", "deep")).FullName;
            File.WriteAllText(Path.Combine(deep, "leaf.txt"), "x");
            File.WriteAllText(Path.Combine(Folder, "sub", "inner.txt"), "x");
            if (extraFolder is not null) Directory.CreateDirectory(Path.Combine(Folder, extraFolder));
            for (var index = 0; index < files; index++)
            {
                File.WriteAllText(Path.Combine(Folder, $"file-{index:D2}.txt"), "x");
            }

            Pump(Model.OpenFolderPathAsync(Folder));
            Tree = Window.FindControl<FolderTreeList>("FolderTree")!;
            Settle();
        }

        public string Folder { get; }
        public MainWindow Window => _scope.Window;
        public MainWindowViewModel Model => _scope.Model;
        public string Root => _scope.Path;
        public FolderTreeList Tree { get; set; }
        public TextEditor Editor => Window.FindControl<TextEditor>("Editor")!;
        public FolderTreeRows Rows => Tree.Rows!;
        public Visual? FocusedElement => Window.FocusManager?.GetFocusedElement() as Visual;
        public FolderTreeNode? FocusedRow
            => FocusedElement?.FindAncestorOfType<FolderTreeItem>(includeSelf: true)?.Node;

        public FolderTreeNode Node(string relative)
        {
            var node = Model.FolderRoots.Single();
            foreach (var segment in relative.Split('/', StringSplitOptions.RemoveEmptyEntries))
            {
                Expand(node);
                node = node.Children.Single(child => child.Name == segment);
            }

            return node;
        }

        public FolderTreeNode ShowInComputerTree()
        {
            Model.SidePanel.Kind = SidePanelKind.FolderTree;
            Settle();
            Until(() => Model.ComputerRoots.Count > 0);
            Tree = Window.FindControl<FolderTreeList>("ComputerTree")!;
            var node = Model.ComputerRoots.Single(root => FileNameRules.ArePathsEqual(
                root.FullPath, Path.GetPathRoot(Folder)!));
            foreach (var segment in Path.GetRelativePath(node.FullPath, Folder).Split(Path.DirectorySeparatorChar))
            {
                Expand(node);
                node = node.Children.Single(
                    child => string.Equals(child.Name, segment, StringComparison.OrdinalIgnoreCase));
            }

            return node;
        }

        public void Expand(FolderTreeNode node)
        {
            node.IsExpanded = true;
            Until(() => node.LoadingTask?.IsCompleted != false && !node.IsLoading);
            Settle();
        }

        public void Settle()
        {
            for (var pass = 0; pass < 2; pass++)
            {
                Dispatcher.UIThread.RunJobs();
                Window.UpdateLayout();
            }
        }

        public void Pump(Task task)
        {
            MainWindowE2ETestHelper.Pump(task);
            Window.UpdateLayout();
        }

        public void Refresh()
        {
            Pump(Model.RefreshFolderCommand.ExecuteAsync(null));
            Settle();
        }

        private Window? _dialog;

        public void Leave(Place place)
        {
            if (place == Place.OtherApp) Deactivate();
            else if (place == Place.Menu)
            {
                Press(Key.Apps);
                Window.KeyRelease(Key.Apps, default, default, null);
                Settle();
                Assert.NotNull(Window.ShownContextFlyout);
            }
            else if (place == Place.Dialog)
            {
                var input = new TextBox();
                _dialog = new Window { Content = input };
                Deactivate();
                _dialog.Show();
                input.Focus();
            }

            Settle();
        }

        public void Deactivate()
        {
            Raise("Deactivated");
            Raise("LostFocus");
            Settle();
        }

        public void Activate()
        {
            Raise("Activated");
            Settle();
        }

        private void Raise(string name)
        {
            object platform = Window.PlatformImpl!;
            var property = platform.GetType().GetInterfaces().Select(type => type.GetProperty(name))
                .First(found => found is not null)!;
            ((Action)property.GetValue(platform)!)();
        }

        public void Return(Place place)
        {
            if (place == Place.Menu) Window.ShownContextFlyout?.Hide();
            else if (place is Place.OtherApp or Place.Dialog)
            {
                _dialog?.Close();
                _dialog = null;
                Activate();
            }

            Settle();
        }

        public FolderTreeNode Fill(params string[] names)
        {
            Rows.Reset();
            var root = Create(new(Folder, "root", true, false), null);
            Rows.AddRoot(root);
            root.IsExpanded = true;
            Merge(root, names);
            return root;
        }

        public void Merge(FolderTreeNode parent, IEnumerable<string> names)
        {
            var entries = names.Select(name => new FolderTreeEntry(
                Path.Combine(parent.FullPath, name.TrimEnd('/')), name.TrimEnd('/'), name.EndsWith('/'), false)).ToArray();
            Rows.Merge(parent, entries, Create);
            Settle();
        }

        private FolderTreeNode Create(FolderTreeEntry entry, FolderTreeNode? parent)
            => new(entry, parent, Rows.OnExpansionChanged);

        public double Top(FolderTreeNode node)
            => Tree.ContainerFromItem(node)!.TranslatePoint(default, Tree)!.Value.Y;

        public List<FolderTreeNode> Shown()
            => [.. Tree.GetRealizedContainers().OfType<FolderTreeItem>()
                .Where(row => row.IsVisible && row.Node is not null)
                .Select(row => (row.Node, Top: row.TranslatePoint(default, Tree)!.Value.Y, row.Bounds.Height))
                .Where(row => row.Top + row.Height > 0 && row.Top < Tree.Bounds.Height)
                .OrderBy(row => row.Top)
                .Select(row => row.Node!)];

        public void Put(Place place, FolderTreeNode node)
        {
            Model.SidePanel.IsOpen = true;
            Model.SidePanel.Kind = Tree.Name == "ComputerTree" ? SidePanelKind.FolderTree : SidePanelKind.Explorer;
            Settle();
            Tree.Focus();
            Tree.SelectedNode = node;
            Settle();
            if (place == Place.Row) Tree.Select(node, NavigationMethod.Directional);
            else if (place == Place.List) Tree.Focus(NavigationMethod.Pointer);
            else if (place == Place.Body) Assert.True(Editor.TextArea.Focus());
            else
            {
                Tree.Select(node, NavigationMethod.Directional);
                Settle();
                Leave(place);
            }

            Settle();
        }

        public void Press(Key key, RawInputModifiers modifiers = RawInputModifiers.None)
        {
            Window.KeyPress(key, modifiers, default, null);
            Settle();
        }

        public void Click(FolderTreeNode node, MouseButton button)
        {
            Tree.ScrollIntoView(Rows.IndexOf(node));
            Settle();
            var label = Tree.ContainerFromItem(node)!.GetVisualDescendants().OfType<TextBlock>()
                .Single(text => text.Text == node.Name);
            Click(label, button);
        }

        public void Click(Control control, MouseButton button)
        {
            var center = new Point(control.Bounds.Width / 2, control.Bounds.Height / 2);
            var point = control.TranslatePoint(center, Window)!.Value;
            Window.MouseDown(point, button);
            Window.MouseUp(point, button);
            Settle();
        }

        public bool InView(FolderTreeNode node)
        {
            if (Tree.ContainerFromItem(node) is not { IsVisible: true } row) return false;
            var top = row.TranslatePoint(default, Tree)!.Value.Y;
            return top >= -1 && top + row.Bounds.Height <= Tree.Bounds.Height + 1;
        }

        public void Check(string context)
        {
            var selected = Tree.SelectedNode;
            Assert.True(selected is null || Rows.Contains(selected), $"{context}: 隠れた項目が選択されています。");
            if (!Tree.IsEffectivelyVisible || !Tree.IsKeyboardFocusWithin) return;
            Assert.True(ReferenceEquals(selected, Model.SelectedTreeNode), $"{context}: ViewModel の選択が違います。");
            if (ReferenceEquals(FocusedElement, Tree)) return;
            Assert.True(
                ReferenceEquals(FocusedRow, selected),
                $"{context}: フォーカス={FocusedRow?.Name} 選択={selected?.Name}");
            Assert.True(selected is null || InView(selected), $"{context}: {selected?.Name} が表示域の外です。");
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

    [Fact]
    public void KeysKeepFocusSelectionAndViewTogether() => fixture.Run(() =>
    {
        using var stage = new Stage();
        (Key, RawInputModifiers)[] keys =
        [
            (Key.Up, default), (Key.Down, default), (Key.Left, default), (Key.Right, default),
            (Key.Home, default), (Key.End, default), (Key.Add, default), (Key.Subtract, default),
            (Key.Multiply, default), (Key.Divide, default),
            (Key.Left, RawInputModifiers.Control), (Key.Right, RawInputModifiers.Control),
            (Key.Up, RawInputModifiers.Alt), (Key.Down, RawInputModifiers.Alt),
            (Key.Left, RawInputModifiers.Alt), (Key.Right, RawInputModifiers.Alt),
            (Key.Down, RawInputModifiers.Shift), (Key.Tab, default), (Key.Tab, RawInputModifiers.Shift),
            (Key.Space, default), (Key.PageDown, default), (Key.Enter, default),
        ];
        foreach (var place in new[] { Place.Row, Place.List })
        {
            foreach (var path in place == Place.Row ? new[] { "", "sub", "sub/deep/leaf.txt", "file-30.txt" } : ["file-30.txt"])
            {
                foreach (var (key, modifiers) in keys)
                {
                    if ((modifiers is RawInputModifiers.Alt or RawInputModifiers.Shift || key is Key.Tab or Key.Space)
                        && (place != Place.Row || path != "file-30.txt")) continue;
                    stage.Put(place, stage.Node(path));
                    stage.Press(key, modifiers);
                    if (key == Key.PageDown)
                    {
                        stage.Press(Key.Apps);
                        stage.Window.KeyRelease(Key.Apps, default, default, null);
                        stage.Settle();
                        Assert.True(stage.InView(stage.Tree.SelectedNode!), $"{place} {path} menu after PageDown");
                        stage.Window.ShownContextFlyout?.Hide();
                        stage.Settle();
                        continue;
                    }

                    stage.Check($"{place} {path} {modifiers} {key}");
                }
            }
        }
    });

    [Fact]
    public void OperationsKeepFocusSelectionAndViewTogether() => fixture.Run(() =>
    {
        using var stage = new Stage();
        var added = Path.Combine(stage.Folder, "added");
        var target = Path.Combine(stage.Folder, "file-30.txt");
        var renamed = Path.Combine(stage.Folder, "file-99.txt");
        var other = Directory.CreateDirectory(Path.Combine(stage.Root, "other")).FullName;
        (string Name, Action Run)[] operations =
        [
            ("collapse all", () => stage.Model.CollapseFoldersCommand.Execute(null)),
            ("collapse ancestor", () => stage.Node("sub").IsExpanded = false),
            ("reveal", () => stage.Pump(stage.Model.RevealFileInFolderCommand.ExecuteAsync(null))),
            ("create", () =>
            {
                Directory.CreateDirectory(added);
                stage.Refresh();
                stage.Model.SelectedTreeNode = stage.Node("added");
            }),
            ("refresh", stage.Refresh),
            ("delete", () =>
            {
                File.Delete(target);
                stage.Refresh();
            }),
            ("rename", () =>
            {
                File.Move(target, renamed);
                stage.Refresh();
            }),
            ("close panel", () =>
            {
                stage.Model.SidePanel.IsOpen = false;
                stage.Settle();
                stage.Model.SidePanel.IsOpen = true;
            }),
            ("switch root", () => stage.Pump(stage.Model.OpenFolderPathAsync(other))),
        ];
        stage.Pump(stage.Model.OpenFolderFileAsync(Path.Combine(stage.Folder, "file-55.txt"), false));
        foreach (var (name, run) in operations)
        {
            foreach (var place in new[] { Place.Row, Place.List, Place.Body })
            {
                foreach (var path in place == Place.Row ? new[] { "sub/deep/leaf.txt", "file-30.txt" } : ["file-30.txt"])
                {
                    stage.Put(place, stage.Node(path));
                    run();
                    stage.Settle();
                    stage.Check($"{place} {path} {name}");
                    if (place == Place.Body)
                    {
                        Assert.True(
                            name == "close panel" || stage.Editor.IsKeyboardFocusWithin,
                            $"{path} {name}: 本文のフォーカスが移りました。");
                    }

                    if (name == "switch root") stage.Pump(stage.Model.OpenFolderPathAsync(stage.Folder));
                    if (name is not ("create" or "delete" or "rename")) continue;
                    if (Directory.Exists(added)) Directory.Delete(added);
                    if (File.Exists(renamed)) File.Delete(renamed);
                    File.WriteAllText(target, "x");
                    stage.Refresh();
                }
            }
        }
    });

    [Fact]
    public void PointerButtonsAndChevronsSelectOnlyWhenTheyShould() => fixture.Run(() =>
    {
        using var stage = new Stage();
        foreach (var place in new[] { Place.Row, Place.List, Place.Body })
        {
            var start = stage.Node("file-01.txt");
            var other = stage.Node("file-03.txt");
            foreach (var button in new[] { MouseButton.Middle, MouseButton.XButton1, MouseButton.XButton2 })
            {
                stage.Put(place, start);
                stage.Click(other, button);
                Assert.Same(start, stage.Model.SelectedFolderNode);
                stage.Check($"{place} {button}");
            }

            stage.Put(place, start);
            stage.Click(other, MouseButton.Right);
            Assert.Same(other, stage.Model.SelectedFolderNode);
            stage.Check($"{place} right");
            stage.Window.ShownContextFlyout?.Hide();

            var leaf = stage.Node("sub/deep/leaf.txt");
            stage.Put(place, leaf);
            var sub = stage.Node("sub");
            stage.Tree.ScrollIntoView(stage.Rows.IndexOf(sub));
            stage.Settle();
            var chevron = stage.Tree.ContainerFromItem(sub)!.GetVisualDescendants().OfType<ToggleButton>().First();
            stage.Click(chevron, MouseButton.Left);
            Assert.False(sub.IsExpanded);
            Assert.Same(sub, stage.Model.SelectedFolderNode);
            stage.Check($"{place} chevron");
        }
    });

    private static string[] Files(int count, string prefix = "f")
        => [.. Enumerable.Range(0, count).Select(index => $"{prefix}{index:D5}")];

    [Fact]
    public void TheNextKeyStartsBesideTheLastRowLeftAboveTheLostSelection() => fixture.Run(() =>
    {
        using var stage = new Stage(3);
        var names = Files(200);
        var root = stage.Fill(names);
        stage.Put(Place.Row, root.Children[100]);

        string[] remaining = [.. names.Where((_, index) => index is not (100 or (>= 10 and < 50)))];
        stage.Merge(root, remaining);
        stage.Merge(root, remaining.Where(name => string.CompareOrdinal(name, "f00060") >= 0 || name == "f00000"));
        stage.Press(Key.Down);

        Assert.Equal("f00101", stage.Model.SelectedFolderNode?.Name);
    });

    [Fact]
    public void PageKeysScrollWhileNothingIsSelected() => fixture.Run(() =>
    {
        using var stage = new Stage(3);
        var names = Files(200);
        var root = stage.Fill(names);
        stage.Put(Place.Row, root.Children[5]);
        stage.Merge(root, names.Where((_, index) => index != 5));
        var start = stage.Tree.Scroller!.Offset.Y;

        stage.Press(Key.PageDown);
        var down = stage.Tree.Scroller.Offset.Y;
        stage.Press(Key.PageUp);

        Assert.True(down > start);
        Assert.Equal(start, stage.Tree.Scroller.Offset.Y);
        Assert.Null(stage.Model.SelectedFolderNode);
    });

    [Fact]
    public void FocusComesBackAfterAnotherApplicationOrAMenuUnlessItMovedOn() => fixture.Run(() =>
    {
        using var stage = new Stage(3);
        var names = Files(100);
        var root = stage.Fill(names);

        stage.Put(Place.Row, root.Children[50]);
        stage.Deactivate();
        stage.Activate();
        Assert.Same(root.Children[50], stage.FocusedRow);

        stage.Deactivate();
        stage.Merge(root, names.Where((_, index) => index != 50));
        stage.Activate();
        Assert.Same(stage.Tree, stage.FocusedElement);

        stage.Put(Place.Body, root.Children[20]);
        stage.Deactivate();
        stage.Activate();
        Assert.NotSame(stage.Tree, stage.FocusedElement);
        Assert.Null(stage.FocusedRow);

        stage.Put(Place.Menu, root.Children[20]);
        stage.Merge(root, names.Where((_, index) => index is not (20 or 50)));
        stage.Return(Place.Menu);
        Assert.Same(stage.Tree, stage.FocusedElement);
    });

    [Fact]
    public void ShiftTabLeavesTheTreeAndTabReturnsToTheSelectedRow() => fixture.Run(() =>
    {
        using var stage = new Stage(3);
        var node = stage.Node("sub");
        stage.Put(Place.Row, node);

        stage.Press(Key.Tab, RawInputModifiers.Shift);
        Assert.False(stage.Tree.IsKeyboardFocusWithin);
        stage.Press(Key.Tab);
        Assert.Same(node, stage.FocusedRow);
    });

    [Fact]
    public void ASlowRevealDoesNotReplaceWhatTheUserSelectedSince() => fixture.Run(() =>
    {
        using var stage = new Stage(3);
        var chosen = stage.Node("file-01.txt");
        stage.Model.IsFolderTreeVisible = false;
        stage.Settle();
        stage.Pump(stage.Model.OpenFolderFileAsync(Path.Combine(stage.Folder, "sub", "deep", "leaf.txt"), false));
        stage.Settle();

        var reveal = stage.Model.RevealFileInFolderCommand.ExecuteAsync(null);
        Assert.False(reveal.IsCompleted);
        stage.Tree.Select(chosen, NavigationMethod.Pointer);
        stage.Pump(reveal);
        stage.Settle();

        Assert.Same(chosen, stage.Model.SelectedFolderNode);
    });

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void OpeningAFileSlowlySelectsItOnlyWhenTheUserStayedOnIt(bool computer, bool movedOn) => fixture.Run(() =>
    {
        using var stage = new Stage(3);
        var workspace = computer ? stage.ShowInComputerTree() : stage.Model.FolderRoots.Single();
        stage.Expand(workspace);
        var opened = workspace.Children.Single(child => child.Name == "file-01.txt");
        var chosen = workspace.Children.Single(child => child.Name == "file-02.txt");

        stage.Tree.Select(opened, NavigationMethod.Pointer);
        var opening = stage.Model.OpenFolderNodeAsync(opened, permanent: false);
        Assert.False(opening.IsCompleted);
        if (movedOn) stage.Tree.Select(chosen, NavigationMethod.Pointer);
        else stage.Model.SelectedTreeNode = chosen;
        stage.Pump(opening);
        Until(() => stage.Model.SelectedDocument?.FilePath == opened.FullPath);
        for (var pass = 0; pass < 10; pass++)
        {
            Thread.Sleep(10);
            stage.Settle();
        }

        Assert.Same(movedOn ? chosen : opened, stage.Model.SelectedTreeNode);
    });

    public enum Entry { None, LeftClick, LeftClickFolder, RightClick, ArrowKey, TextInput, PeerSelect, PeerAddToSelection, PeerRemoveFromSelection }

    public static TheoryData<bool, Entry> Entries()
    {
        var data = new TheoryData<bool, Entry>();
        foreach (var computer in new[] { false, true })
        {
            foreach (var entry in Enum.GetValues<Entry>()) data.Add(computer, entry);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Entries))]
    public void EveryWayTheUserSelectsOutlivesAPendingReveal(bool computer, Entry entry) => fixture.Run(() =>
    {
        using var stage = new Stage(3, extraFolder: "other");
        var workspace = computer ? stage.ShowInComputerTree() : stage.Model.FolderRoots.Single();

        stage.Expand(workspace);
        FolderTreeNode Child(FolderTreeNode parent, string name) => parent.Children.Single(child => child.Name == name);
        var first = Child(workspace, "file-01.txt");
        var second = Child(workspace, "file-02.txt");
        var other = Child(workspace, "other");
        var sub = Child(workspace, "sub");
        stage.Expand(sub);
        var deep = Child(sub, "deep");
        stage.Expand(deep);
        var leaf = Child(deep, "leaf.txt");
        deep.IsExpanded = false;
        sub.IsExpanded = false;
        stage.Settle();

        var gate = new TaskCompletionSource();
        deep.LoadingTask = gate.Task;
        stage.Pump(stage.Model.OpenFolderFileAsync(leaf.FullPath, false));
        Until(() => sub.IsExpanded);
        stage.Settle();
        stage.Model.SelectedTreeNode = first;
        stage.Tree.Focus();
        stage.Tree.ScrollIntoView(stage.Rows.IndexOf(entry == Entry.LeftClickFolder ? other : second));
        stage.Settle();
        ISelectionItemProvider Peer(FolderTreeNode node)
            => ControlAutomationPeer.CreatePeerForElement(stage.Tree.ContainerFromItem(node)!)
                .GetProvider<ISelectionItemProvider>()!;

        var expected = entry switch
        {
            Entry.None => leaf,
            Entry.PeerRemoveFromSelection => null,
            Entry.LeftClickFolder => other,
            _ => second,
        };
        if (entry == Entry.LeftClick) stage.Click(second, MouseButton.Left);
        else if (entry == Entry.LeftClickFolder) stage.Click(other, MouseButton.Left);
        else if (entry == Entry.RightClick) stage.Click(second, MouseButton.Right);
        else if (entry == Entry.ArrowKey) stage.Press(Key.Down);
        else if (entry == Entry.TextInput) stage.Window.KeyTextInput("file-02");
        else if (entry == Entry.PeerSelect) Peer(second).Select();
        else if (entry == Entry.PeerAddToSelection) Peer(second).AddToSelection();
        else if (entry == Entry.PeerRemoveFromSelection) Peer(first).RemoveFromSelection();
        stage.Settle();
        stage.Window.ShownContextFlyout?.Hide();

        gate.SetResult();
        stage.Settle();

        Assert.Same(expected, stage.Model.SelectedTreeNode);
        if (entry == Entry.LeftClick) Until(() => stage.Model.SelectedDocument?.FilePath == second.FullPath);
    });

    [Fact]
    public void ShiftingBackIntoTheTreeReachesASelectionOutOfSight() => fixture.Run(() =>
    {
        using var stage = new Stage(3);
        var root = stage.Fill(Files(200));
        var node = root.Children[100];
        foreach (var bottom in new[] { false, true })
        {
            stage.Put(Place.Row, node);
            stage.Press(Key.Tab);
            Assert.False(stage.Tree.IsKeyboardFocusWithin);
            stage.Tree.Scroller!.Offset = new Vector(0, bottom ? stage.Tree.Scroller.Extent.Height : 0);
            stage.Settle();
            Assert.False(stage.InView(node));

            stage.Press(Key.Tab, RawInputModifiers.Shift);

            Assert.Same(node, stage.FocusedRow);
            Assert.True(stage.InView(node));
        }
    });

    [Fact]
    public void AReorderKeepsTheFocusOnTheSelectedRow() => fixture.Run(() =>
    {
        using var stage = new Stage(3);
        var root = stage.Fill("a", "b", "c");
        var node = root.Children[1];
        stage.Put(Place.Row, node);

        stage.Merge(root, ["c", "b", "a"]);

        Assert.Same(node, stage.FocusedRow);
    });

    [Fact]
    public void AWindowThatShrinksAfterEveryRowChangedKeepsItsPosition() => fixture.Run(() =>
    {
        using var stage = new Stage(3, defaultHeight: true);
        var root = stage.Fill(Files(200));
        stage.Tree.ScrollIntoView(200);
        stage.Settle();
        stage.Merge(root, Files(100, "g"));
        var first = stage.Shown()[0];

        stage.Window.Height -= 100;
        stage.Settle();

        Assert.Same(first, stage.Shown()[0]);
    });

    [Fact]
    public void SelectingAnItemUnderACollapsedFolderExpandsTheWayToIt() => fixture.Run(() =>
    {
        using var stage = new Stage(3);
        var leaf = stage.Node("sub/deep/leaf.txt");
        stage.Model.CollapseFoldersCommand.Execute(null);
        stage.Settle();

        stage.Model.SelectedTreeNode = leaf;
        stage.Settle();

        Assert.Same(leaf, stage.Model.SelectedFolderNode);
        Assert.True(stage.InView(leaf));
    });

    [Fact]
    public void ACaseRenameOutOfSightDoesNotScrollToIt() => fixture.Run(() =>
    {
        using var stage = new Stage(3);
        var names = Files(200);
        var root = stage.Fill(names);
        stage.Put(Place.Row, root.Children[150]);
        stage.Tree.Scroller!.Offset = default;
        stage.Settle();

        stage.Merge(root, names.Select((name, index) => index == 150 ? name.ToUpperInvariant() : name));

        Assert.Equal("F00150", stage.Model.SelectedFolderNode?.Name);
        Assert.Equal(0, stage.Tree.Scroller.Offset.Y);
        Assert.Same(stage.Model.SelectedFolderNode, stage.FocusedRow);
    });

    [Fact]
    public void ACaseVariantThatReplacesAnotherKindIsNotTakenAsARename() => fixture.Run(() =>
    {
        using var stage = new Stage(3);
        var root = stage.Fill("kind", "KIND/");
        stage.Put(Place.Row, root.Children.Single(child => child.Name == "KIND"));

        stage.Merge(root, ["kind/"]);

        Assert.Null(stage.Model.SelectedFolderNode);
    });

    [Fact]
    public void AListWithNothingLeftToHoldKeepsTheOffsetInsideTheContent() => fixture.Run(() =>
    {
        using var stage = new Stage(3);
        var root = stage.Fill(Files(200));
        stage.Tree.ScrollIntoView(200);
        stage.Settle();

        stage.Merge(root, Files(5, "g"));
        Assert.Equal(0, stage.Tree.Scroller!.Offset.Y);
        stage.Merge(root, Files(200, "g"));
        Assert.Equal(0, stage.Tree.Scroller.Offset.Y);

        stage.Tree.ScrollIntoView(200);
        stage.Settle();
        stage.Rows.Reset();
        stage.Settle();
        Assert.Equal(0, stage.Tree.Scroller.Offset.Y);
        stage.Fill(Files(200));
        Assert.Equal(0, stage.Tree.Scroller.Offset.Y);
    });

    [Fact]
    public void ClosingTheFolderDropsTheLoadsStillWaiting() => fixture.Run(() =>
    {
        using var stage = new Stage(3);
        var deep = stage.Node("sub/deep");
        stage.Rows.RunBatch(() => deep.IsExpanded = true);

        stage.Model.CloseFolderCommand.Execute(null);
        stage.Settle();

        Assert.Null(deep.LoadingTask);
    });

    [Fact]
    public void RandomChangesKeepSelectionAndViewValid() => fixture.Run(() =>
    {
        using var stage = new Stage(3);
        var random = new Random(20270102);
        var serial = 0;
        var names = Files(150).ToList();
        var root = stage.Fill([.. names]);
        for (var round = 0; round < 30; round++)
        {
            if (names.Count < 40) names.AddRange(Files(120, $"n{serial++:D3}-"));
            names.Sort(StringComparer.Ordinal);
            stage.Merge(root, names);
            var scroller = stage.Tree.Scroller!;
            var extra = Math.Max(0, scroller.Extent.Height - scroller.Viewport.Height);
            var mode = round % 3;
            stage.Tree.SelectedNode = null;
            scroller.Offset = new Vector(0, extra * random.NextDouble());
            stage.Settle();
            if (mode > 0)
            {
                var shown = stage.Shown();
                stage.Put(Place.Row, mode == 1 ? shown[random.Next(shown.Count)] : stage.Rows[random.Next(stage.Rows.Count)]);
                if (mode == 2) scroller.Offset = new Vector(0, extra * random.NextDouble());
                stage.Settle();
            }

            var selected = stage.Tree.SelectedNode;
            var before = stage.Shown().Where(node => node != root).ToList();
            var tops = before.ToDictionary(node => node, stage.Top);
            var above = selected is null ? [] : stage.Rows.Take(stage.Rows.IndexOf(selected)).ToHashSet();
            var shape = round / 3 % 5;
            if (shape == 0) names.RemoveRange(random.Next(names.Count / 2), random.Next(1, names.Count / 2));
            else if (shape == 1) names.RemoveAll(_ => random.Next(3) == 0);
            else if (shape == 2) names.InsertRange(random.Next(names.Count), Files(random.Next(1, 60), $"a{serial++:D3}-"));
            else if (shape == 3) names = [.. Files(random.Next(0, 80), $"r{serial++:D3}-")];
            else names = [.. names.Where(_ => random.Next(2) == 0), .. Files(40, $"m{serial++:D3}-")];
            names.Sort(StringComparer.Ordinal);

            stage.Merge(root, names);

            var context = $"round {round} mode {mode} shape {shape}";
            var maximum = Math.Max(0, scroller.Extent.Height - scroller.Viewport.Height);
            Assert.InRange(scroller.Offset.Y, 0, maximum + 0.5);
            var current = stage.Tree.SelectedNode;
            Assert.Same(current, stage.Model.SelectedFolderNode);
            Assert.True(current is null || stage.Rows.Contains(current), context);
            if (stage.Tree.IsKeyboardFocusWithin && !ReferenceEquals(stage.FocusedElement, stage.Tree))
                Assert.Same(current, stage.FocusedRow);
            var anchor = before.FirstOrDefault(node => node == selected && stage.Rows.Contains(node))
                ?? before.Where(stage.Rows.Contains).OrderBy(node => tops[node]).FirstOrDefault();
            if (anchor == selected && selected is not null
                && (tops[selected] < 0 || tops[selected] + 24 > stage.Tree.Bounds.Height))
                anchor = before.Where(stage.Rows.Contains).OrderBy(node => tops[node]).FirstOrDefault();
            if (anchor is not null && scroller.Offset.Y > 0.5 && scroller.Offset.Y < maximum - 0.5)
                Assert.True(Math.Abs(stage.Top(anchor) - tops[anchor]) < 1, $"{context}: {anchor.Name} moved");
            if (selected is null || stage.Rows.Contains(selected)) continue;
            Assert.Null(stage.Model.SelectedFolderNode);
            var lost = Enumerable.Range(0, stage.Rows.Count).Where(index => above.Contains(stage.Rows[index]))
                .DefaultIfEmpty(-1).Max() + 1;
            stage.Tree.Focus();
            stage.Press(Key.Down);
            Assert.Same(stage.Rows[Math.Min(lost, stage.Rows.Count - 1)], stage.Model.SelectedFolderNode);
        }
    });

    [Fact]
    public void RemovingTheSelectedItemSelectsNothingUntilAKeyChoosesOne() => fixture.Run(() =>
    {
        using var stage = new Stage(3);
        var names = Files(200);
        foreach (var place in Enum.GetValues<Place>())
        {
            var root = stage.Fill(names);
            var gone = root.Children[100];
            stage.Put(place, gone);

            stage.Merge(root, names.Where((_, index) => index != 100));
            if (place is Place.OtherApp or Place.Menu or Place.Dialog) stage.Return(place);

            Assert.Null(stage.Model.SelectedFolderNode);
            Assert.Null(stage.Tree.SelectedNode);
            if (place == Place.Body)
            {
                Assert.True(stage.Editor.IsKeyboardFocusWithin);
                continue;
            }

            Assert.Same(stage.Tree, stage.FocusedElement);
            var tabs = stage.Model.Tabs.Count;
            stage.Press(Key.Enter);
            stage.Press(Key.Apps);
            stage.Window.KeyRelease(Key.Apps, default, default, null);
            stage.Settle();
            stage.Window.ShownContextFlyout?.Hide();
            stage.Settle();
            Assert.Null(stage.Model.SelectedFolderNode);
            Assert.Equal(tabs, stage.Model.Tabs.Count);

            stage.Tree.Focus();
            stage.Press(Key.Down);
            Assert.Equal("f00101", stage.Model.SelectedFolderNode?.Name);
            stage.Check($"{place} after Down");
        }
    });

    [Fact]
    public void OnlyTheSameItemStaysSelected() => fixture.Run(() =>
    {
        using var stage = new Stage(3);
        var root = stage.Fill("sub/", "file-30.txt", "file-31.txt", "a", "A", "kind");
        void Select(FolderTreeNode node) => stage.Put(Place.Row, node);
        FolderTreeNode Named(string name) => root.Children.Single(child => child.Name == name);

        Select(Named("file-30.txt"));
        stage.Merge(root, ["sub/", "FILE-30.txt", "file-31.txt", "a", "A", "kind"]);
        Assert.Equal("FILE-30.txt", stage.FocusedRow?.Name);
        stage.Check("case rename");

        Select(Named("a"));
        stage.Merge(root, ["sub/", "FILE-30.txt", "file-31.txt", "A", "kind"]);
        Assert.Null(stage.Model.SelectedFolderNode);

        Select(Named("kind"));
        stage.Merge(root, ["sub/", "kind/", "FILE-30.txt", "file-31.txt", "A"]);
        Assert.Same(Named("kind"), stage.FocusedRow);

        var sub = Named("sub");
        sub.IsExpanded = true;
        stage.Merge(sub, ["inner"]);
        Select(sub.Children[0]);
        stage.Merge(root, ["FILE-30.txt"]);
        Assert.Null(stage.Model.SelectedFolderNode);

        root = stage.Fill("sub/");
        sub = root.Children[0];
        sub.IsExpanded = true;
        stage.Settle();
        var loading = sub.Children[0];
        Assert.True(loading.IsPlaceholder);
        stage.Put(Place.Body, loading);
        stage.Merge(sub, ["inner"]);
        Assert.Same(sub, stage.Model.SelectedFolderNode);
        Assert.True(stage.Editor.IsKeyboardFocusWithin);

        Select(sub.Children[0]);
        sub.IsExpanded = false;
        stage.Settle();
        Assert.Same(sub, stage.FocusedRow);

        var hidden = sub.Children[0];
        stage.Model.SelectedFolderNode = hidden;
        stage.Settle();
        Assert.Same(sub, stage.Model.SelectedFolderNode);

        sub.IsExpanded = true;
        stage.Merge(sub, Files(100));
        Select(sub.Children[60]);
        stage.Model.CollapseFoldersCommand.Execute(null);
        stage.Settle();
        root.IsExpanded = true;
        stage.Settle();
        Assert.True(stage.InView(root));
    });

    [Fact]
    public void ChangesKeepTheRowsOnScreenWhereTheyWere() => fixture.Run(() =>
    {
        using var stage = new Stage(3);
        void Run(int count, Place place)
        {
            var size = count * 2 + 200;
            var start = count + 80;
            var names = Files(size);
            var root = stage.Fill(names);
            stage.Tree.ScrollIntoView(size);
            stage.Settle();
            var rowHeight = stage.Tree.ContainerFromIndex(size)!.Bounds.Height;
            stage.Tree.Scroller!.Offset = new Vector(0, (start + 1) * rowHeight);
            stage.Settle();
            var visible = stage.Shown().Count;
            var places = count < 1_000 ? new[] { start - count, start + visible / 2, start + visible + 5, start } : [start - count, start];
            foreach (var at in places)
            {
                foreach (var removing in new[] { true, false })
                {
                    stage.Tree.Scroller.Offset = new Vector(0, (root.Children.ToList().FindIndex(n => n.Name == names[start]) + 1) * rowHeight);
                    stage.Settle();
                    var before = stage.Shown();
                    var selected = before[before.Count / 2 + 2];
                    stage.Put(place, selected);
                    before = stage.Shown();
                    var tops = before.ToDictionary(node => node, stage.Top);
                    var from = root.Children.ToList().FindIndex(n => n.Name == names[at]);
                    var next = root.Children.Select(node => node.Name).ToList();
                    if (removing) next.RemoveRange(from, count);
                    else next.InsertRange(from, Files(count, names[at] + "-"));

                    stage.Merge(root, next);

                    var remaining = before.Where(stage.Rows.Contains).ToList();
                    var context = $"{stage.Tree.Name} {place} {count} at {at - start} {(removing ? "remove" : "add")}";
                    if (remaining.Count > 0)
                    {
                        var anchor = remaining.Contains(selected) && tops[selected] >= 0
                            && tops[selected] + rowHeight <= stage.Tree.Bounds.Height ? selected : remaining[0];
                        Assert.True(Math.Abs(stage.Top(anchor) - tops[anchor]) < 1,
                            $"{context}: {anchor.Name} {tops[anchor]} -> {stage.Top(anchor)}");
                    }

                    stage.Check(context);
                    stage.Merge(root, names);
                }
            }
        }

        foreach (var count in new[] { 1, 30 }) Run(count, Place.Row);
        Run(30, Place.Body);
        Run(1_000, Place.Row);

        stage.Fill(Files(100));
        stage.Put(Place.Row, stage.Rows[2]);
        stage.Press(Key.Apps);
        stage.Window.KeyRelease(Key.Apps, default, default, null);
        stage.Settle();
        var menu = stage.Window.ShownContextFlyout!;
        stage.Merge(stage.Rows[0], Files(100).Where((_, index) => index % 2 == 1));
        Assert.Same(menu, stage.Window.ShownContextFlyout);
        Assert.True(menu.IsOpen);
        menu.Hide();

        stage.Model.SidePanel.Kind = SidePanelKind.FolderTree;
        stage.Settle();
        Until(() => stage.Model.ComputerRoots.Count > 0);
        stage.Tree = stage.Window.FindControl<FolderTreeList>("ComputerTree")!;
        Run(1, Place.Row);
    });

    [Fact]
    public void KeysOnAFileActOnItsParentAsTheyUsedTo() => fixture.Run(() =>
    {
        using var stage = new Stage(3);
        var sub = stage.Node("sub");
        var inner = stage.Node("sub/inner.txt");
        var deep = stage.Node("sub/deep");
        foreach (var (key, modifiers) in new[]
        {
            (Key.Subtract, RawInputModifiers.None), (Key.Left, RawInputModifiers.Control),
        })
        {
            stage.Put(Place.Row, inner);
            stage.Press(key, modifiers);
            Assert.Same(sub, stage.FocusedRow);
            Assert.True(sub.IsExpanded);
        }

        foreach (var (key, modifiers) in new[]
        {
            (Key.Multiply, RawInputModifiers.None), (Key.Right, RawInputModifiers.Control),
        })
        {
            deep.IsExpanded = false;
            stage.Put(Place.Row, inner);
            stage.Press(key, modifiers);
            Assert.True(deep.IsExpanded);
            Assert.Same(inner, stage.FocusedRow);
        }

        stage.Put(Place.Row, inner);
        stage.Press(Key.Divide);
        Assert.False(sub.IsExpanded);
        Assert.Same(sub, stage.FocusedRow);
        stage.Check("divide");
    });

    [Fact]
    public void ReusedRowsReportTheirOwnStateWithoutSpuriousNotifications() => fixture.Run(() =>
    {
        using var stage = new Stage();
        var sub = stage.Node("sub");
        var item = (FolderTreeItem)stage.Tree.ContainerFromItem(sub)!;
        var peer = ControlAutomationPeer.CreatePeerForElement(item);
        var changes = new List<object?>();
        peer.PropertyChanged += (_, args) =>
        {
            if (args.Property == ExpandCollapsePatternIdentifiers.ExpandCollapseStateProperty) changes.Add(args.NewValue);
        };
        stage.Expand(sub);
        Assert.Equal([ExpandCollapseState.Expanded], changes);

        stage.Tree.Scroller!.Offset = new Vector(0, stage.Tree.Scroller.Extent.Height);
        stage.Settle();
        changes.Clear();
        foreach (var row in stage.Tree.GetRealizedContainers().OfType<FolderTreeItem>())
        {
            var node = row.Node!;
            var reused = ControlAutomationPeer.CreatePeerForElement(row);
            Assert.Equal(node.Name, reused.GetName());
            Assert.Same(ControlAutomationPeer.CreatePeerForElement(stage.Tree.ContainerFromItem(node)!), reused);
            Assert.Equal(
                ExpandCollapseState.LeafNode,
                reused.GetProvider<IExpandCollapseProvider>()!.ExpandCollapseState);
            Assert.Equal(AutomationControlType.TreeItem, reused.GetParent()!.GetAutomationControlType());
        }

        Assert.Empty(changes);
    });

    [Fact]
    public void ScatteredChangesInALargeFolderStayQuickAndKeepThePlace() => fixture.Run(() =>
    {
        using var stage = new Stage(3);
        var root = stage.Model.FolderRoots[0];
        var entries = Enumerable.Range(0, 50_000)
            .Select(index => new FolderTreeEntry(Path.Combine(stage.Folder, $"n{index:D5}"), $"n{index:D5}", false, false))
            .ToArray();
        FolderTreeNode Create(FolderTreeEntry entry, FolderTreeNode? parent) => new(entry, parent, _ => { });
        stage.Rows.Merge(root, entries, Create);
        stage.Settle();
        var selected = root.Children[30_001];
        stage.Put(Place.Row, selected);
        var top = stage.Tree.ContainerFromItem(selected)!.TranslatePoint(default, stage.Tree)!.Value.Y;
        var notifications = 0;
        stage.Rows.CollectionChanged += (_, _) => notifications++;

        var half = entries.Where((_, index) => index % 2 == 1).ToArray();
        var watch = Stopwatch.StartNew();
        stage.Rows.Merge(root, half, Create);
        stage.Settle();

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(3), $"{watch.Elapsed}");
        Assert.InRange(notifications, 1, 4);
        Assert.Same(selected, stage.FocusedRow);
        Assert.InRange(
            stage.Tree.ContainerFromItem(selected)!.TranslatePoint(default, stage.Tree)!.Value.Y, top - 27, top + 27);
        stage.Check("scattered removal");

        watch.Restart();
        stage.Rows.Merge(root, entries, Create);
        stage.Settle();
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(3), $"{watch.Elapsed}");
        Assert.Same(selected, stage.FocusedRow);
        stage.Check("scattered insertion");
    });

    [Fact]
    public void TheComputerTreeFollowsTheSameRule() => fixture.Run(() =>
    {
        using var stage = new Stage(3);
        var file = Path.Combine(stage.Folder, "file-01.txt");
        stage.Model.SidePanel.IsOpen = true;
        stage.Model.SidePanel.Kind = SidePanelKind.FolderTree;
        stage.Tree = stage.Window.FindControl<FolderTreeList>("ComputerTree")!;
        stage.Settle();
        stage.Pump(stage.Model.OpenFolderFileAsync(file, false));
        Until(() => stage.Model.SelectedComputerNode?.Name == "file-01.txt");
        stage.Settle();
        var node = stage.Model.SelectedComputerNode!;

        stage.Put(Place.Row, node);
        stage.Check("computer row");
        stage.Press(Key.Down);
        Assert.Equal("file-02.txt", stage.FocusedRow?.Name);
        stage.Check("computer down");
        stage.Press(Key.Subtract);
        Assert.Same(node.Parent, stage.FocusedRow);

        stage.Put(Place.Row, node);
        File.Delete(file);
        stage.Refresh();
        Assert.Null(stage.Model.SelectedComputerNode);
        Assert.Same(stage.Tree, stage.FocusedElement);
        stage.Press(Key.Down);
        Assert.Equal("file-02.txt", stage.FocusedRow?.Name);
        stage.Check("computer delete");

        stage.Model.CollapseFoldersCommand.Execute(null);
        stage.Settle();
        Assert.Equal(0, stage.Model.SelectedComputerNode?.Level);
        stage.Check("computer collapse all");
    });
}
