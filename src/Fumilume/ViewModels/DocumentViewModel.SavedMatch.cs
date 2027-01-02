using AvaloniaEdit.Document;
using Fumilume.Models;
using Fumilume.Services;

namespace Fumilume.ViewModels;

public sealed partial class DocumentViewModel
{
    private const int ComparisonChunk = 32 * 1024;

    private string? _baseline;
    private bool _baselineNeedsNormalizing;
    private bool _textMatchesBaseline;
    private int _unchangedPrefix;
    private int _unchangedSuffix;
    private int _knownDifference = -1;

    internal long ComparedCharacters { get; private set; }

    private void SetBaselineMatching(string text)
    {
        _baseline = text;
        MarkTextAsMatching();
    }

    private void SetBaseline(string text)
    {
        _baseline = text;
        _unchangedPrefix = _unchangedSuffix = 0;
        _knownDifference = -1;
        CompareWithBaseline();
    }

    private void ForgetBaseline()
    {
        _baseline = null;
        _textMatchesBaseline = false;
    }

    private void OnEditorDocumentChangedForBaseline(object? sender, DocumentChangeEventArgs change)
    {
        _unchangedPrefix = Math.Min(_unchangedPrefix, change.Offset);
        _unchangedSuffix = Math.Min(_unchangedSuffix,
            EditorDocument.TextLength - change.Offset - change.InsertionLength);
    }

    private void CompareWithBaseline()
    {
        var length = EditorDocument.TextLength;
        if (_baseline is null || _baseline.Length != length
            || _knownDifference >= 0 && _knownDifference < length
                && EditorDocument.GetCharAt(_knownDifference) != _baseline[_knownDifference])
        {
            _textMatchesBaseline = false;
            return;
        }

        var end = length - _unchangedSuffix;
        for (var offset = _unchangedPrefix; offset < end; offset += ComparisonChunk)
        {
            var count = Math.Min(ComparisonChunk, end - offset);
            ComparedCharacters += count;
            var same = EditorDocument.GetText(offset, count).AsSpan().CommonPrefixLength(_baseline.AsSpan(offset, count));
            if (same < count)
            {
                _knownDifference = _unchangedPrefix = offset + same;
                _textMatchesBaseline = false;
                return;
            }
        }

        MarkTextAsMatching();
    }

    private void MarkTextAsMatching()
    {
        _unchangedPrefix = _unchangedSuffix = EditorDocument.TextLength;
        _knownDifference = -1;
        _textMatchesBaseline = true;
    }

    internal TextDocumentContent? TryMatchUnsavedWithDisk(TextDocumentContent disk)
    {
        if (!IsModified
            || disk.Encoding != Encoding
            || disk.DiskHash is null
            || disk.DiskHash != DocumentFileService.HashOfSavedBytes(CreateSaveContent()))
        {
            return null;
        }

        return disk.Text.AsSpan().ContainsAny('\r', '\n') ? disk : disk with { NewLine = NewLine };
    }
}
