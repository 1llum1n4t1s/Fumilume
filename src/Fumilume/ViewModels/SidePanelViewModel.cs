using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Fumilume.Services;

namespace Fumilume.ViewModels;

public enum SidePanelKind
{
    Outline,

    Bookmarks,

    Explorer,

    FolderTree,
}

public sealed record BookmarkEntry(int LineNumber, string Preview)
{
    public string Location => $"{LineNumber:N0}";

    public string Display => Preview.Length == 0 ? "（空行）" : Preview;
}

public sealed partial class SidePanelViewModel : ObservableObject
{
    private DocumentViewModel? _document;

    public SidePanelViewModel(SidePanelKind initialKind, bool initialOpen = true)
    {
        _kind = initialKind;
        _isOpen = initialOpen;
        LastContentKind = initialKind is SidePanelKind.Explorer ? SidePanelKind.Outline : initialKind;
    }

    internal SidePanelKind LastContentKind { get; private set; }

    internal event Action<SidePanelKind>? KindChanged;

    internal event Action<bool>? OpenChanged;

    [ObservableProperty]
    private bool _isOpen;

    partial void OnIsOpenChanged(bool value) => OpenChanged?.Invoke(value);

    [RelayCommand]
    private void ToggleSidePanel() => IsOpen = !IsOpen;

    [RelayCommand]
    private void ShowOutline() => Show(SidePanelKind.Outline);

    [RelayCommand]
    private void ShowBookmarks() => Show(SidePanelKind.Bookmarks);

    [RelayCommand]
    private void ShowFolderTree() => Show(SidePanelKind.FolderTree);

    private void Show(SidePanelKind kind)
    {
        Kind = kind;
        IsOpen = true;
    }

    internal event Action<string>? StatusChanged;

    private DocumentBookmarks? _watchedBookmarks;

    private bool _outlineStale = true;

    private bool _bookmarksStale = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOutlinePanel))]
    [NotifyPropertyChangedFor(nameof(IsBookmarksPanel))]
    [NotifyPropertyChangedFor(nameof(IsExplorerPanel))]
    [NotifyPropertyChangedFor(nameof(IsFolderTreePanel))]
    private SidePanelKind _kind;

    public bool IsOutlinePanel => Kind is SidePanelKind.Outline;

    public bool IsBookmarksPanel => Kind is SidePanelKind.Bookmarks;

    public bool IsExplorerPanel => Kind is SidePanelKind.Explorer;

    public bool IsFolderTreePanel => Kind is SidePanelKind.FolderTree;

    public ObservableCollection<OutlineItem> Outline { get; } = [];

    public ObservableCollection<BookmarkEntry> Bookmarks { get; } = [];

    [ObservableProperty]
    private OutlineItem? _selectedOutlineItem;

    [ObservableProperty]
    private BookmarkEntry? _selectedBookmark;

    public bool HasOutline => Outline.Count > 0;

    public bool HasBookmarks => Bookmarks.Count > 0;

    public string OutlineEmptyMessage => _document is not { } document
        ? "文書のタブを選ぶと見出しが出ます"
        : OutlineService.IsSupported(document.FilePath)
            ? "見出しが見つかりません"
            : "この形式の\nアウトラインには\n対応していません";

    public string BookmarkEmptyMessage => _document is not null
        ? "Ctrl+F2 で今の行に印を付けます"
        : "文書のタブを選ぶと印の一覧が出ます";

    [RelayCommand]
    private void SelectSidePanel(SidePanelKind kind) => Kind = kind;

    partial void OnSelectedOutlineItemChanged(OutlineItem? value) => GoToLine(value?.LineNumber);

    partial void OnSelectedBookmarkChanged(BookmarkEntry? value) => GoToLine(value?.LineNumber);

    private void GoToLine(int? lineNumber)
    {
        if (lineNumber is { } line && _document is { } document)
        {
            document.GoToLine(line);
            StatusChanged?.Invoke($"行 {line:N0} へ移動しました");
        }
    }

    partial void OnKindChanged(SidePanelKind value)
    {
        if (value is not SidePanelKind.Explorer)
        {
            LastContentKind = value;
        }

        KindChanged?.Invoke(value);
        RefreshOutline();
        RefreshBookmarks();
    }

    internal void ConnectDocument(DocumentViewModel? document)
    {
        if (_document is not null)
        {
            _document.PropertyChanged -= OnDocumentPropertyChanged;
        }

        _document = document;
        if (_document is not null)
        {
            _document.PropertyChanged += OnDocumentPropertyChanged;
        }

        var bookmarks = document?.Bookmarks;
        if (!ReferenceEquals(_watchedBookmarks, bookmarks))
        {
            if (_watchedBookmarks is not null)
            {
                _watchedBookmarks.Changed -= OnBookmarksChanged;
            }

            _watchedBookmarks = bookmarks;
            if (_watchedBookmarks is not null)
            {
                _watchedBookmarks.Changed += OnBookmarksChanged;
            }
        }

        OnPropertyChanged(nameof(OutlineEmptyMessage));
        OnPropertyChanged(nameof(BookmarkEmptyMessage));
        MarkSidePanelStale();
    }

    private void OnBookmarksChanged(object? sender, EventArgs args)
    {
        _bookmarksStale = true;
        RefreshBookmarks();
    }

    private void OnDocumentPropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName is nameof(DocumentViewModel.Text) or nameof(DocumentViewModel.FilePath))
        {
            MarkSidePanelStale();
        }
    }

    private void MarkSidePanelStale()
    {
        _outlineStale = true;
        _bookmarksStale = true;
        RefreshOutline();
        RefreshBookmarks();
    }

    private void RefreshOutline()
    {
        if (!IsOutlinePanel || !_outlineStale)
        {
            return;
        }

        _outlineStale = false;
        var parsed = _document is { } document
            ? OutlineService.Parse(document.FilePath, document.Text)
            : [];

        if (!Outline.SequenceEqual(parsed))
        {
            Outline.Clear();
            foreach (var item in parsed)
            {
                Outline.Add(item);
            }
        }

        OnPropertyChanged(nameof(HasOutline));
        OnPropertyChanged(nameof(OutlineEmptyMessage));
    }

    private void RefreshBookmarks()
    {
        if (!IsBookmarksPanel || !_bookmarksStale)
        {
            return;
        }

        _bookmarksStale = false;
        var entries = _document is { } document && _watchedBookmarks is { } bookmarks
            ? bookmarks.Lines.Select(lineNumber => ReadBookmark(document, lineNumber)).ToList()
            : [];

        if (!Bookmarks.SequenceEqual(entries))
        {
            Bookmarks.Clear();
            foreach (var entry in entries)
            {
                Bookmarks.Add(entry);
            }
        }

        OnPropertyChanged(nameof(HasBookmarks));
        OnPropertyChanged(nameof(BookmarkEmptyMessage));
    }

    private static BookmarkEntry ReadBookmark(DocumentViewModel document, int lineNumber)
    {
        var line = document.EditorDocument.GetLineByNumber(lineNumber);
        return new BookmarkEntry(lineNumber, document.EditorDocument.GetText(line.Offset, line.Length).Trim());
    }
}
