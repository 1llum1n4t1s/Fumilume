using Avalonia.Collections;
using CommunityToolkit.Mvvm.ComponentModel;
using Fumilume.Services;

namespace Fumilume.ViewModels;

public sealed partial class FolderTreeNode : ObservableObject
{
    private readonly Action<FolderTreeNode>? _expansionChanged;

    internal FolderTreeNode(FolderTreeEntry entry, FolderTreeNode? parent, Action<FolderTreeNode> expansionChanged)
    {
        FullPath = entry.FullPath;
        Name = entry.Name;
        IsDirectory = entry.IsDirectory;
        IsReparsePoint = entry.IsReparsePoint;
        Parent = parent;
        Level = parent is null ? 0 : parent.Level + 1;
        _expansionChanged = expansionChanged;
        if (CanExpand) Children.Add(new FolderTreeNode(this));
        _hasChildren = CanExpand;
    }

    private FolderTreeNode(FolderTreeNode parent)
    {
        Name = "読み込み中…";
        FullPath = string.Empty;
        IsPlaceholder = true;
        Parent = parent;
        Level = parent.Level + 1;
    }

    public string Name { get; }
    public string FullPath { get; }
    public bool IsDirectory { get; }
    public bool IsReparsePoint { get; }
    public bool IsPlaceholder { get; }
    public FolderTreeNode? Parent { get; }
    public int Level { get; }
    public bool CanExpand => IsDirectory && !IsReparsePoint;
    public string Glyph => IsDirectory ? "\uF42E" : "\uF378";
    public string Tooltip => IsReparsePoint && IsDirectory
        ? $"{FullPath}\nリンク先の循環を避けるため展開しません。" : FullPath;
    public AvaloniaList<FolderTreeNode> Children { get; } = [];
    internal FolderTreeNode? Replacement { get; set; }
    internal bool IsLoaded { get; set; }
    internal int LoadVersion { get; set; }
    internal Task? LoadingTask { get; set; }

    [ObservableProperty] private bool _hasChildren;
    [ObservableProperty] private bool _isExpanded;
    [ObservableProperty] private bool _isLoading;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string? _errorMessage;
    public bool HasError => ErrorMessage is not null;

    partial void OnIsExpandedChanged(bool value)
    {
        if (CanExpand) _expansionChanged?.Invoke(this);
    }
}
