using Fumilume.Services;
using Fumilume.ViewModels;

namespace Fumilume.Tests;

public sealed class EditorCommandTests
{
    [Fact]
    public void ConversionAppliesToTheSelectionAndKeepsItSelected()
    {
        var document = CreateDocument("abc def");
        document.SelectionStart = 0;
        document.SelectionLength = 3;

        Assert.True(document.TransformSelection(TextTransforms.ToUpper));

        Assert.Equal("ABC def", document.Text);
        Assert.Equal(0, document.SelectionStart);
        Assert.Equal(3, document.SelectionLength);
    }

    [Fact]
    public void ConversionWithoutSelectionChangesNothing()
    {
        var document = CreateDocument("abc");

        Assert.False(document.TransformSelection(TextTransforms.ToUpper));
        Assert.Equal("abc", document.Text);
    }

    [Fact]
    public void FailedDecodeLeavesTheDocumentAlone()
    {
        var document = CreateDocument("!!!not base64!!!");
        document.SelectionStart = 0;
        document.SelectionLength = document.Text.Length;

        Assert.False(document.TryTransformSelection(TextTransforms.Base64Decode));
        Assert.Equal("!!!not base64!!!", document.Text);
    }

    [Fact]
    public void LineCommandsFallBackToTheCaretLine()
    {
        var document = CreateDocument("one\ntwo\nthree");
        document.CaretIndex = 5;

        document.TransformSelectedLines(TextTransforms.ToUpper);

        Assert.Equal("one\nTWO\nthree", document.Text);
    }

    [Fact]
    public void DuplicateInsertsACopyBelow()
    {
        var document = CreateDocument("one\ntwo");
        document.CaretIndex = 0;

        document.DuplicateLines();

        Assert.Equal("one\none\ntwo", document.Text);
    }

    [Fact]
    public void DeleteLineRemovesTheLineWithItsNewLine()
    {
        var document = CreateDocument("one\ntwo\nthree");
        document.CaretIndex = 4;

        document.DeleteLines();

        Assert.Equal("one\nthree", document.Text);
    }

    [Fact]
    public void DeletingTheLastLineDoesNotLeaveAnEmptyLine()
    {
        var document = CreateDocument("one\ntwo");
        document.CaretIndex = 4;

        document.DeleteLines();

        Assert.Equal("one", document.Text);
    }

    [Fact]
    public void IndentAndUnindentAreSymmetric()
    {
        var document = CreateDocument("a\nb");
        document.SelectionStart = 0;
        document.SelectionLength = document.Text.Length;

        document.IndentLines("\t");
        Assert.Equal("\ta\n\tb", document.Text);

        document.UnindentLines("\t");
        Assert.Equal("a\nb", document.Text);
    }

    [Theory]
    [InlineData("        x", 4, "    x")]
    [InlineData("        x", 2, "      x")]
    [InlineData("  x", 4, "x")]
    [InlineData("\t\tx", 4, "\tx")]
    [InlineData("    \tx", 4, "\tx")]
    public void UnindentTabRemovesOnlyOneLevelOfSpaces(string line, int tabWidth, string expected)
    {
        var document = CreateDocument(line);
        document.SelectionStart = 0;
        document.SelectionLength = document.Text.Length;

        document.UnindentLines("\t", tabWidth);

        Assert.Equal(expected, document.Text);
    }

    [Fact]
    public void LineTransformsPreserveCrOnlyNewLines()
    {
        var document = CreateDocument("a\rb");
        document.SelectionStart = 0;
        document.SelectionLength = document.Text.Length;

        document.IndentLines("\t");

        Assert.Equal("\ta\r\tb", document.Text);
    }

    [Fact]
    public void DeleteToLineEdgesKeepsTheNewLine()
    {
        var document = CreateDocument("hello world\nnext");
        document.CaretIndex = 5;
        document.DeleteToLineEnd();
        Assert.Equal("hello\nnext", document.Text);

        document.CaretIndex = 5;
        document.DeleteToLineStart();
        Assert.Equal("\nnext", document.Text);
    }

    [Fact]
    public void InsertReplacesTheSelection()
    {
        var document = CreateDocument("abc");
        document.SelectionStart = 1;
        document.SelectionLength = 1;

        document.InsertText("XY");

        Assert.Equal("aXYc", document.Text);
        Assert.Equal(3, document.CaretIndex);
    }

    [Fact]
    public void CommandsAreUndoable()
    {
        var document = CreateDocument("abc");
        document.SelectionStart = 0;
        document.SelectionLength = 3;

        document.TransformSelection(TextTransforms.ToUpper);
        Assert.Equal("ABC", document.Text);

        document.EditorDocument.UndoStack.Undo();
        Assert.Equal("abc", document.Text);
    }

    [Fact]
    public void WholeDocumentReplacementIsOneUndoableEditAndKeepsTheCaretLine()
    {
        var document = CreateDocument("one\ntwo\nthree");
        document.CaretIndex = 5;

        Assert.True(document.ReplaceWholeDocument("one\n  two\nthree"));
        Assert.Equal(7, document.CaretIndex);

        document.EditorDocument.UndoStack.Undo();
        Assert.Equal("one\ntwo\nthree", document.Text);
    }

    [Fact]
    public void EveryCommandIdHasACatalogEntry()
    {
        var declared = Enum.GetValues<EditorCommandId>();
        var listed = EditorCommandCatalog.All.Select(command => command.Id).ToHashSet();

        Assert.Equal(declared.Length, EditorCommandCatalog.All.Count);
        Assert.All(declared, id => Assert.Contains(id, listed));
    }

    [Fact]
    public void BookmarksToggleOnTheCaretLine()
    {
        var document = CreateDocument("one\ntwo\nthree");
        document.CaretIndex = document.GetLineStartOffset(2);

        Assert.True(document.ToggleBookmark());
        Assert.Equal([2], document.Bookmarks.Lines);

        Assert.False(document.ToggleBookmark());
        Assert.Empty(document.Bookmarks.Lines);
    }

    [Fact]
    public void BookmarksFollowTheLineWhenTextIsInsertedAbove()
    {
        var document = CreateDocument("one\ntwo\nthree");
        document.CaretIndex = document.GetLineStartOffset(3);
        document.ToggleBookmark();
        Assert.Equal([3], document.Bookmarks.Lines);

        document.EditorDocument.Insert(0, "zero\n");

        Assert.Equal([4], document.Bookmarks.Lines);
    }

    [Fact]
    public void BookmarksDisappearWithTheirLine()
    {
        var document = CreateDocument("one\ntwo\nthree");
        document.CaretIndex = document.GetLineStartOffset(2);
        document.ToggleBookmark();

        document.DeleteLines();

        Assert.Empty(document.Bookmarks.Lines);
    }

    [Fact]
    public void BookmarkNavigationWrapsAround()
    {
        var document = CreateDocument("a\nb\nc\nd");
        foreach (var line in (int[])[2, 4])
        {
            document.CaretIndex = document.GetLineStartOffset(line);
            document.ToggleBookmark();
        }

        document.CaretIndex = 0;
        Assert.True(document.GoToNextBookmark());
        Assert.Equal(2, document.CurrentLine);

        Assert.True(document.GoToNextBookmark());
        Assert.Equal(4, document.CurrentLine);

        Assert.True(document.GoToNextBookmark());
        Assert.Equal(2, document.CurrentLine);

        Assert.True(document.GoToPreviousBookmark());
        Assert.Equal(4, document.CurrentLine);
    }

    [Fact]
    public void BookmarkNavigationReportsWhenThereAreNone()
    {
        var document = CreateDocument("a\nb");

        Assert.False(document.GoToNextBookmark());
        Assert.False(document.GoToPreviousBookmark());
    }

    [Fact]
    public void PatternMarkingHitsEveryMatchingLine()
    {
        var document = CreateDocument("alpha\nbeta\nalphabet\ngamma");

        var marked = document.Bookmarks.MarkMatching(line => line.Contains("alpha", StringComparison.Ordinal));

        Assert.Equal(2, marked);
        Assert.Equal([1, 3], document.Bookmarks.Lines);
    }

    [Theory]
    [InlineData("(abc)", 0, 4)]
    [InlineData("(abc)", 4, 0)]
    [InlineData("((a))", 0, 4)]
    [InlineData("((a))", 1, 3)]
    [InlineData("「あ」", 0, 2)]
    public void MatchingBracketIsFound(string text, int caret, int expected)
    {
        var document = CreateDocument(text);
        document.CaretIndex = caret;

        Assert.Equal(expected, document.FindMatchingBracket());
    }

    [Fact]
    public void UnbalancedBracketHasNoMatch()
    {
        var document = CreateDocument("(abc");
        document.CaretIndex = 0;

        Assert.Null(document.FindMatchingBracket());
    }

    [Fact]
    public void CaretAwayFromBracketsFindsNothing()
    {
        var document = CreateDocument("abc");
        document.CaretIndex = 2;

        Assert.Null(document.FindMatchingBracket());
    }

    private static DocumentViewModel CreateDocument(string text)
    {
        var document = new DocumentViewModel("無題", _ => Task.CompletedTask);
        document.Text = text;
        return document;
    }
}
