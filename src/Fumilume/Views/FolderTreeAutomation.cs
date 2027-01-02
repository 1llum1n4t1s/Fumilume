using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Threading;
using Fumilume.ViewModels;

namespace Fumilume.Views;

internal sealed class FolderTreeListPeer(FolderTreeList owner) : ItemsControlAutomationPeer(owner), ISelectionProvider
{
    private readonly ConditionalWeakTable<FolderTreeNode, FolderTreeAncestorPeer> _ancestors = [];
    private bool _queued;

    private FolderTreeList List => (FolderTreeList)Owner;

    public bool CanSelectMultiple => false;

    public bool IsSelectionRequired => false;

    public IReadOnlyList<AutomationPeer> GetSelection()
        => List.SelectedNode is { } node && List.ContainerFromItem(node) is { } row ? [GetOrCreate(row)] : [];

    protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Tree;

    protected override IScrollProvider? Scroller
        => List.Scroller is { } scroller ? GetOrCreate(scroller).GetProvider<IScrollProvider>() : null;

    protected override IReadOnlyList<AutomationPeer> GetChildrenCore() => ChildrenOf(null);

    protected override IReadOnlyList<AutomationPeer> GetOrCreateChildrenCore() => ChildrenOf(null);

    internal AutomationPeer PeerFor(FolderTreeNode node)
        => List.ContainerFromItem(node) is { } row
            ? GetOrCreate(row)
            : _ancestors.GetValue(node, item => new(this, item));

    internal AutomationPeer ParentOf(FolderTreeNode node) => node.Parent is { } parent ? PeerFor(parent) : this;

    internal IReadOnlyList<AutomationPeer> ChildrenOf(FolderTreeNode? parent)
    {
        List<AutomationPeer> peers = [];
        HashSet<FolderTreeNode> seen = [];
        foreach (var index in List.GetRealizedContainers().Select(List.IndexFromContainer).Where(i => i >= 0).Order())
        {
            var node = List.Rows![index];
            while (node is not null && !ReferenceEquals(node.Parent, parent)) node = node.Parent;
            if (node is not null && seen.Add(node)) peers.Add(PeerFor(node));
        }

        return peers;
    }

    internal void QueueChildrenChanged()
    {
        if (_queued) return;
        _queued = true;
        Dispatcher.UIThread.Post(
            () =>
            {
                _queued = false;
                RaiseChildrenChangedEvent();
            },
            DispatcherPriority.Background);
    }
}

internal sealed class FolderTreeItemPeer : ListItemAutomationPeer, IExpandCollapseProvider, ISelectionItemProvider
{
    private ExpandCollapseState _lastState;

    public FolderTreeItemPeer(FolderTreeItem owner) : base(owner)
    {
        _lastState = ExpandCollapseState;
        owner.PropertyChanged += (_, args) =>
        {
            if (args.Property == ListBoxItem.IsSelectedProperty)
            {
                RaisePropertyChangedEvent(
                    SelectionItemPatternIdentifiers.IsSelectedProperty, args.OldValue, args.NewValue);
            }
        };
    }

    private FolderTreeItem Row => (FolderTreeItem)Owner;

    private FolderTreeListPeer? Tree => Row.List is { } list ? GetOrCreate(list) as FolderTreeListPeer : null;

    public ExpandCollapseState ExpandCollapseState => Row.Node is not { HasChildren: true } node
        ? ExpandCollapseState.LeafNode
        : node.IsExpanded ? ExpandCollapseState.Expanded : ExpandCollapseState.Collapsed;

    public bool ShowsMenu => false;

    ISelectionProvider? ISelectionItemProvider.SelectionContainer => Tree;

    public void Expand() => SetExpanded(true);

    public void Collapse() => SetExpanded(false);

    void ISelectionItemProvider.Select() => SelectNode();

    void ISelectionItemProvider.AddToSelection() => SelectNode();

    void ISelectionItemProvider.RemoveFromSelection()
    {
        EnsureEnabled();
        if (Row.IsSelected) Row.List?.Choose(null);
    }

    internal void AdoptState() => _lastState = ExpandCollapseState;

    internal void RaiseExpansionChanged()
    {
        var state = ExpandCollapseState;
        if (state == _lastState) return;
        RaisePropertyChangedEvent(ExpandCollapsePatternIdentifiers.ExpandCollapseStateProperty, _lastState, state);
        _lastState = state;
    }

    protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.TreeItem;

    protected override AutomationPeer? GetParentCore()
        => Row.Node is { } node && Tree is { } tree ? tree.ParentOf(node) : null;

    protected override bool TrySetParent(AutomationPeer? parent) => true;

    protected override IReadOnlyList<AutomationPeer> GetOrCreateChildrenCore()
    {
        var content = base.GetOrCreateChildrenCore();
        return Row.Node is { } node && Tree is { } tree ? [.. content, .. tree.ChildrenOf(node)] : content;
    }

    private void SetExpanded(bool expanded)
    {
        EnsureEnabled();
        if (Row.Node is not { HasChildren: true } node) throw new InvalidOperationException();
        node.IsExpanded = expanded;
    }

    private void SelectNode()
    {
        EnsureEnabled();
        if (Row.Node is { } node) Row.List?.Choose(node);
    }
}

internal sealed class FolderTreeAncestorPeer(FolderTreeListPeer tree, FolderTreeNode node)
    : UnrealizedElementAutomationPeer, IExpandCollapseProvider
{
    public ExpandCollapseState ExpandCollapseState
        => node.IsExpanded ? ExpandCollapseState.Expanded : ExpandCollapseState.Collapsed;

    public bool ShowsMenu => false;

    public void Expand() => node.IsExpanded = true;

    public void Collapse() => node.IsExpanded = false;

    protected override void BringIntoViewCore() => ((FolderTreeList)tree.Owner).ScrollIntoView(node);

    protected override IReadOnlyList<AutomationPeer> GetOrCreateChildrenCore() => tree.ChildrenOf(node);

    protected override AutomationPeer? GetParentCore() => tree.ParentOf(node);

    protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.TreeItem;

    protected override string GetNameCore() => node.Name;

    protected override string GetClassNameCore() => nameof(FolderTreeItem);

    protected override Rect GetBoundingRectangleCore() => default;

    protected override bool IsContentElementCore() => true;

    protected override bool IsControlElementCore() => true;

    protected override bool IsOffscreenCore() => true;

    protected override string? GetAcceleratorKeyCore() => null;

    protected override string? GetAccessKeyCore() => null;

    protected override string? GetAutomationIdCore() => null;

    protected override AutomationPeer? GetLabeledByCore() => null;
}
