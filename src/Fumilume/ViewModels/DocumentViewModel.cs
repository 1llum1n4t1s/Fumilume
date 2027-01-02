using System.ComponentModel;
using AvaloniaEdit.Document;
using CommunityToolkit.Mvvm.ComponentModel;
using Fumilume.Models;
using Fumilume.Services;

namespace Fumilume.ViewModels;

public sealed partial class DocumentViewModel : WorkspaceTabViewModel
{
    private bool _isLoading;
    private bool _isMissingOnDisk;
    private DocumentEncoding _savedEncoding = DocumentEncoding.Utf8;
    private string _savedNewLine = Environment.NewLine;
    private string? _diskHash;
    private DiskStamp? _baselineStamp;
    private TextDocumentContent? _originalContent;
    private bool _conflictsWithDisk;
    private string? _csvPreviewSource;
    private CsvDocument? _csvPreview;

    private bool _restoredUnsaved;

    public DocumentViewModel(string untitledName, Func<WorkspaceTabViewModel, Task> closeAsync)
        : base(closeAsync)
    {
        UntitledName = untitledName;
        EditorDocument.TextChanged += OnEditorDocumentTextChanged;
        EditorDocument.UpdateFinished += OnEditorDocumentUpdateFinished;
        EditorDocument.UndoStack.PropertyChanged += OnUndoStackPropertyChanged;
        EditorDocument.Changed += OnEditorDocumentChangedForBaseline;
        SetBaselineMatching(string.Empty);
        _bookmarks = new DocumentBookmarks(EditorDocument);
        EditorDocument.Changing += RememberTop;
        EditorDocument.Changed += CarryPlaces;
        UpdateTextStatistics();
    }

    public string UntitledName { get; }

    internal bool IsMissingOnDisk => _isMissingOnDisk;

    internal bool ConflictsWithDisk => _conflictsWithDisk;

    public override string TabTitle => DisplayTitle;

    public override string TabLabel => DisplayName;

    public override bool IsUnsaved => IsModified;

    public override string TabTooltip => PathDisplay;

    public override bool IsDocumentTab => true;

    public TextDocument EditorDocument { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DisplayName))]
    [NotifyPropertyChangedFor(nameof(DisplayTitle))]
    [NotifyPropertyChangedFor(nameof(PathDisplay))]
    [NotifyPropertyChangedFor(nameof(TabTitle))]
    [NotifyPropertyChangedFor(nameof(TabLabel))]
    [NotifyPropertyChangedFor(nameof(TabTooltip))]
    [NotifyPropertyChangedFor(nameof(IsMarkdown))]
    [NotifyPropertyChangedFor(nameof(IsCsv))]
    [NotifyPropertyChangedFor(nameof(CanShowPreview))]
    [NotifyPropertyChangedFor(nameof(PreviewFormatLabel))]
    private string? _filePath;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DisplayTitle))]
    [NotifyPropertyChangedFor(nameof(TabTitle))]
    [NotifyPropertyChangedFor(nameof(IsUnsaved))]
    private bool _isModified;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEditorVisible))]
    [NotifyPropertyChangedFor(nameof(PreviewToggleLabel))]
    [NotifyPropertyChangedFor(nameof(MarkdownPreviewText))]
    private bool _isMarkdownPreview;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LineColumnText))]
    private int _caretIndex;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatisticsText))]
    private int _lineCount = 1;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatisticsText))]
    private int _characterCount;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EncodingLabel))]
    private DocumentEncoding _encoding = DocumentEncoding.Utf8;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NewLineLabel))]
    private string _newLine = Environment.NewLine;

    public string DisplayName => FilePath is null ? UntitledName : Path.GetFileName(FilePath);

    public string DisplayTitle => IsModified ? $"{DisplayName} ●" : DisplayName;

    public string PathDisplay => FilePath ?? "新しいテキスト文書";

    public bool IsMarkdown => string.Equals(Path.GetExtension(FilePath), ".md", StringComparison.OrdinalIgnoreCase);

    public bool IsCsv => string.Equals(Path.GetExtension(FilePath), ".csv", StringComparison.OrdinalIgnoreCase);

    public bool CanShowPreview => IsMarkdown || IsCsv;

    public string PreviewFormatLabel => IsCsv ? "CSV" : "MD";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEditorVisible))]
    [NotifyPropertyChangedFor(nameof(PreviewToggleLabel))]
    [NotifyPropertyChangedFor(nameof(CsvPreviewText))]
    private bool _isCsvPreview;

    private string _markdownPreviewSnapshot = string.Empty;
    private string _csvPreviewSnapshot = string.Empty;

    public string MarkdownPreviewText
    {
        get
        {
            if (IsMarkdownPreview)
            {
                _markdownPreviewSnapshot = EditorDocument.Text;
            }

            return _markdownPreviewSnapshot;
        }
    }

    public string CsvPreviewText
    {
        get
        {
            if (IsCsvPreview)
            {
                _csvPreviewSnapshot = EditorDocument.Text;
            }

            return _csvPreviewSnapshot;
        }
    }

    public bool IsEditorVisible => !IsMarkdownPreview && !IsCsvPreview;

    public string PreviewToggleLabel => !IsEditorVisible ? "編集へ戻る" : "プレビュー";

    public string EncodingLabel => Encoding switch
    {
        DocumentEncoding.Utf8 => "UTF-8",
        DocumentEncoding.Utf8Bom => "UTF-8 BOM",
        DocumentEncoding.Utf16LittleEndian => "UTF-16 LE",
        DocumentEncoding.Utf16BigEndian => "UTF-16 BE",
        DocumentEncoding.Utf16LittleEndianNoBom => "UTF-16 LE (BOMなし)",
        DocumentEncoding.Utf16BigEndianNoBom => "UTF-16 BE (BOMなし)",
        DocumentEncoding.Utf32LittleEndian => "UTF-32 LE",
        DocumentEncoding.Utf32BigEndian => "UTF-32 BE",
        DocumentEncoding.Utf32LittleEndianNoBom => "UTF-32 LE (BOMなし)",
        DocumentEncoding.Utf32BigEndianNoBom => "UTF-32 BE (BOMなし)",
        DocumentEncoding.ShiftJis => "Shift_JIS",
        DocumentEncoding.EucJp => "EUC-JP",
        DocumentEncoding.Iso2022Jp => "ISO-2022-JP",
        _ => "UTF-8",
    };

    public string NewLineLabel => NewLine switch
    {
        "\r\n" => "CRLF",
        "\n" => "LF",
        "\r" => "CR",
        _ => "改行",
    };

    public string StatisticsText => $"{LineCount:N0} 行、{CharacterCount:N0} 文字";

    public string Text
    {
        get => EditorDocument.Text;
        set
        {
            value ??= string.Empty;
            if (!string.Equals(EditorDocument.Text, value, StringComparison.Ordinal))
            {
                EditorDocument.Text = value;
            }
        }
    }

    public bool CanUndo => EditorDocument.UndoStack.CanUndo;

    public bool CanRedo => EditorDocument.UndoStack.CanRedo;

    public int CurrentLine
    {
        get
        {
            var safeIndex = Math.Clamp(CaretIndex, 0, EditorDocument.TextLength);
            return EditorDocument.GetLineByOffset(safeIndex).LineNumber;
        }
    }

    public string LineColumnText
    {
        get
        {
            var safeIndex = Math.Clamp(CaretIndex, 0, EditorDocument.TextLength);
            var line = EditorDocument.GetLineByOffset(safeIndex);
            var column = safeIndex - line.Offset + 1;
            return $"行 {line.LineNumber:N0}、列 {column:N0}";
        }
    }

    public TextDocumentContent CreateSaveContent()
    {
        var content = new TextDocumentContent(Text, Encoding, NewLine);
        return _originalContent is { } original
            && original.Encoding == content.Encoding
            && original.NewLine == content.NewLine
            && string.Equals(original.Text, content.Text, StringComparison.Ordinal)
                ? content with { OriginalBytes = original.OriginalBytes }
                : content;
    }

    public void Load(string path, TextDocumentContent content)
    {
        LoadStarting?.Invoke(this, EventArgs.Empty);
        var reloading = FilePath is { } current && FileNameRules.ArePathsEqual(current, path);
        _isLoading = true;
        try
        {
            var before = RewindShrunk(path);
            var reloadedMarks = CaptureMarksForReload(path);
            FilePath = path;
            Encoding = content.Encoding;
            NewLine = content.NewLine;
            _savedEncoding = Encoding;
            _savedNewLine = NewLine;
            _baselineNeedsNormalizing = false;
            _diskHash = content.DiskHash;
            _baselineStamp = content.DiskStamp;
            _originalContent = content.OriginalBytes is null ? null : content;
            _conflictsWithDisk = false;
            RestoredDiskStamp = null;
            if (!reloading)
            {
                Text = content.Text;
                (SelectionStart, SelectionLength) = (0, 0);
                CaretIndex = 0;
            }
            else
            {
                before = ReloadText(content.Text, before);
            }

            reloadedMarks?.Invoke();
            KeepShrunk(before);
            _restoredUnsaved = false;
            _isMissingOnDisk = false;
            IsModified = false;
        }
        finally
        {
            _isLoading = false;
            EditorDocument.UndoStack.ClearAll();
            SetBaselineMatching(content.Text);
            UpdateTextStatistics();
        }
    }

    public void RestoreUnsaved(string? path, TextDocumentContent content)
    {
        LoadStarting?.Invoke(this, EventArgs.Empty);
        _isLoading = true;
        try
        {
            FilePath = path;
            Encoding = content.Encoding;
            NewLine = content.NewLine;
            Text = content.Text;
            CaretIndex = 0;
        }
        finally
        {
            _isLoading = false;
            EditorDocument.UndoStack.ClearAll();
            UpdateTextStatistics();
            _diskHash = null;
            _baselineStamp = null;
            _originalContent = null;
            _conflictsWithDisk = false;
            RestoredDiskStamp = null;
            ForgetBaseline();
            _restoredUnsaved = true;
            IsModified = true;
        }
    }

    public void MarkSaved(string path)
        => MarkSaved(path, CreateSaveContent(), EditorDocument.Version);

    internal void MarkSaved(string path, TextDocumentContent savedContent, object savedVersion)
    {
        var textUnchangedDuringSave = ReferenceEquals(EditorDocument.Version, savedVersion);
        FilePath = path;
        _savedEncoding = savedContent.Encoding;
        _savedNewLine = savedContent.NewLine;
        _baselineNeedsNormalizing = true;
        _diskHash = savedContent.DiskHash;
        _baselineStamp = savedContent.DiskStamp;
        _originalContent = savedContent.OriginalBytes is null ? null : savedContent;
        _conflictsWithDisk = false;
        RestoredDiskStamp = null;
        _isMissingOnDisk = false;
        _restoredUnsaved = false;
        if (textUnchangedDuringSave)
        {
            SetBaselineMatching(savedContent.Text);
        }
        else
        {
            SetBaseline(savedContent.Text);
        }

        UpdateModifiedState();
    }

    internal bool HasSavedContentBaseline => _baseline is not null;

    internal DiskStamp? RestoredDiskStamp { get; private set; }

    internal void SetRestoredDiskStamp(DiskStamp? stamp, string? diskHash = null)
    {
        if (_baseline is null)
        {
            RestoredDiskStamp = _baselineStamp = stamp;
            _diskHash = diskHash;
        }
    }

    internal DiskStamp? CaptureDiskStamp()
        => FilePath is null ? null : _baselineStamp;

    internal string? CaptureDiskHash()
        => FilePath is null ? null : _diskHash;

    internal DocumentEncoding DiskEncoding => _baseline is null ? Encoding : _savedEncoding;

    internal bool ChangedSinceRestore(TextDocumentContent content)
        => _diskHash is not null && content.DiskHash is not null
            ? !MatchesDiskBytes(content)
            : RestoredDiskStamp is { } recorded
                && content.DiskStamp is { } current
                && recorded != current
                && recorded != content.LinkStamp;

    internal Task<bool> DiffersFromDiskAsync(IDocumentFileService files)
        => FilePath is { } path
            ? files.DiskDiffersAsync(path, _diskHash, _baselineStamp)
            : Task.FromResult(false);

    internal DiskStamp? RefusedDiskStamp { get; private set; }

    internal void MarkConflictingWithDisk(DiskStamp? refused = null)
    {
        RefusedDiskStamp = refused;
        _conflictsWithDisk = true;
        UpdateModifiedState();
    }

    internal bool MatchesSavedContent(TextDocumentContent content)
        => _baseline is not null
            && content.Encoding == _savedEncoding
            && string.Equals(content.Text,
                _baselineNeedsNormalizing ? DocumentFileService.NormalizeNewLines(_baseline, _savedNewLine) : _baseline,
                StringComparison.Ordinal);

    internal bool MatchesDiskBytes(TextDocumentContent content)
        => _diskHash is not null && string.Equals(content.DiskHash, _diskHash, StringComparison.Ordinal);

    internal void Relocate(string newPath) => FilePath = newPath;

    internal void MarkMissingOnDisk()
    {
        _isMissingOnDisk = true;
        IsModified = true;
    }

    internal void MarkSavedContentPresent(TextDocumentContent content)
    {
        _diskHash = content.DiskHash ?? _diskHash;
        _baselineStamp = content.DiskStamp ?? _baselineStamp;
        _originalContent = content.OriginalBytes is null ? null : content;
        _conflictsWithDisk &= !MatchesSavedContent(content);
        _isMissingOnDisk = false;
        UpdateModifiedState();
    }

    internal void RememberSavedContentBaseline(TextDocumentContent content)
    {
        _baselineNeedsNormalizing = false;
        SetBaseline(content.Text);
        _savedEncoding = content.Encoding;
        _savedNewLine = content.NewLine;
        _diskHash = content.DiskHash;
        _baselineStamp = content.DiskStamp;
        _originalContent = content.OriginalBytes is null ? null : content;
        RestoredDiskStamp = null;
        _isMissingOnDisk = false;
        UpdateModifiedState();
    }

    internal void KeepOverDiskContent(TextDocumentContent content)
    {
        if (!HasSavedContentBaseline)
        {
            RememberSavedContentBaseline(content);
        }

        _diskHash = content.DiskHash ?? _diskHash;
        _baselineStamp = content.DiskStamp ?? _baselineStamp;
        _isMissingOnDisk = false;
        MarkConflictingWithDisk();
    }

    public void TogglePreview()
    {
        if (IsMarkdown)
        {
            IsMarkdownPreview = !IsMarkdownPreview;
        }
        else if (IsCsv)
        {
            IsCsvPreview = !IsCsvPreview;
        }
    }

    public bool TryUpdateCsvCell(
        string expectedSource,
        int rowIndex,
        int columnIndex,
        string value)
    {
        if (!IsCsv
            || rowIndex < 0
            || rowIndex >= CsvDocumentParser.MaxPreviewRows
            || columnIndex < 0
            || columnIndex >= CsvDocumentParser.MaxPreviewColumns
            || !string.Equals(Text, expectedSource, StringComparison.Ordinal))
        {
            return false;
        }

        var csv = GetCsvPreview(expectedSource);
        if (csv.HasUnterminatedQuotedField || rowIndex >= csv.Rows.Count
            || columnIndex >= csv.DisplayedColumnCount)
        {
            return false;
        }

        value ??= string.Empty;
        var currentValue = columnIndex < csv.Rows[rowIndex].Count
            ? csv.Rows[rowIndex][columnIndex]
            : string.Empty;
        if (string.Equals(currentValue, value, StringComparison.Ordinal))
        {
            return true;
        }

        var normalizedValue = DocumentFileService.NormalizeNewLines(value, NewLine);
        if (string.Equals(currentValue, normalizedValue, StringComparison.Ordinal))
        {
            return true;
        }

        var ranges = csv.CellSourceRanges[rowIndex];
        var replacement = CsvTableEditingService.EncodeCsvField(normalizedValue);
        CsvSourceEdit edit;
        if (columnIndex < ranges.Count)
        {
            var range = ranges[columnIndex];
            edit = new CsvSourceEdit(range.Offset, range.Length, replacement);
        }
        else
        {
            var last = ranges[^1];
            edit = new CsvSourceEdit(last.Offset + last.Length, 0,
                new string(',', columnIndex - ranges.Count + 1) + replacement);
        }

        var editedSource = string.Concat(
            expectedSource.AsSpan(0, edit.Offset),
            edit.Replacement,
            expectedSource.AsSpan(edit.Offset + edit.Length));
        return ApplyCsvSourceEdits(expectedSource, editedSource, [edit], null);
    }

    internal bool TryGetCsvPreview(string source, out CsvDocument parsed)
    {
        parsed = _csvPreview!;
        return parsed is not null && string.Equals(_csvPreviewSource, source, StringComparison.Ordinal);
    }

    internal void CacheCsvPreview(string source, CsvDocument parsed)
    {
        if (string.Equals(Text, source, StringComparison.Ordinal))
        {
            _csvPreviewSource = source;
            _csvPreview = parsed;
        }
    }

    internal CsvDocument GetCsvPreview(string source)
    {
        if (TryGetCsvPreview(source, out var parsed))
        {
            return parsed;
        }
        parsed = CsvDocumentParser.Parse(source);
        CacheCsvPreview(source, parsed);
        return parsed;
    }

    partial void OnFilePathChanged(string? value)
    {
        if (!IsCsv)
        {
            IsCsvPreview = false;
        }
        if (!IsMarkdown)
        {
            IsMarkdownPreview = false;
        }
    }

    partial void OnEncodingChanged(DocumentEncoding value)
    {
        if (!_isLoading)
        {
            UpdateModifiedState();
        }
    }

    partial void OnNewLineChanged(string value)
    {
        if (!_isLoading)
        {
            UpdateModifiedState();
        }
    }

    public int GetLineStartOffset(int lineNumber)
        => EditorDocument.GetLineByNumber(Math.Clamp(lineNumber, 1, EditorDocument.LineCount)).Offset;

    private void OnEditorDocumentTextChanged(object? sender, EventArgs args)
    {
        _csvPreviewSource = null;
        _csvPreview = null;
        OnPropertyChanged(nameof(Text));
        if (IsMarkdownPreview)
        {
            OnPropertyChanged(nameof(MarkdownPreviewText));
        }

        if (IsCsvPreview)
        {
            OnPropertyChanged(nameof(CsvPreviewText));
        }

        UpdateTextStatistics();
        OnPropertyChanged(nameof(LineColumnText));
        OnPropertyChanged(nameof(CurrentLine));
    }

    private void OnEditorDocumentUpdateFinished(object? sender, EventArgs args)
    {
        if (!_isLoading)
        {
            CompareWithBaseline();
            UpdateModifiedState();
        }
    }

    partial void OnCaretIndexChanged(int value)
    {
        ForgetKeptRectangle();
        OnPropertyChanged(nameof(LineColumnText));
        OnPropertyChanged(nameof(CurrentLine));
    }

    private void OnUndoStackPropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(UndoStack.CanUndo))
        {
            OnPropertyChanged(nameof(CanUndo));
        }

        if (args.PropertyName == nameof(UndoStack.CanRedo))
        {
            OnPropertyChanged(nameof(CanRedo));
        }
    }

    private void UpdateModifiedState()
        => IsModified = _restoredUnsaved || _conflictsWithDisk || _isMissingOnDisk
            || !_textMatchesBaseline
            || Encoding != _savedEncoding || NewLine != _savedNewLine;

    private void UpdateTextStatistics()
    {
        CharacterCount = EditorDocument.TextLength;
        LineCount = EditorDocument.LineCount;
    }
}
