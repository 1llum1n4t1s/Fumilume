using Fumilume.Models;
using Fumilume.ViewModels;

namespace Fumilume.Tests;

public sealed class BookmarkUndoTests
{
    private static DocumentViewModel Document(string text, string newLine = "\n")
    {
        var document = new DocumentViewModel("test.txt", _ => Task.CompletedTask);
        document.Load(Path.Combine(Path.GetTempPath(), "test.txt"), new TextDocumentContent(text, document.Encoding, newLine));
        return document;
    }

    [Fact]
    public void RedoAfterEnterMovesAMarkSetInTheUndoneState()
    {
        var document = Document("a\nb\nc");
        var stack = document.EditorDocument.UndoStack;
        document.EditorDocument.Insert(2, "\n");
        stack.Undo();
        document.Bookmarks.Toggle(3);
        stack.Redo();

        Assert.Equal([4], document.Bookmarks.Lines);
    }

    [Fact]
    public void RedoAfterDeletingALineMovesAMarkSetInTheUndoneState()
    {
        var document = Document("a\nb\nc");
        var stack = document.EditorDocument.UndoStack;
        document.CaretIndex = 2;
        document.DeleteLines();
        stack.Undo();
        document.Bookmarks.Toggle(3);
        stack.Redo();

        Assert.Equal([2], document.Bookmarks.Lines);
    }

    [Fact]
    public void RedoAfterJoiningLinesKeepsTheRemainingMarkOnTheJoinedLine()
    {
        var document = Document("a\nb\nc");
        var stack = document.EditorDocument.UndoStack;
        document.Bookmarks.Toggle(1);
        document.Bookmarks.Toggle(2);
        document.EditorDocument.Remove(1, 1);
        stack.Undo();
        document.Bookmarks.Toggle(1);
        stack.Redo();

        Assert.Equal([1], document.Bookmarks.Lines);
        stack.Undo();
        Assert.Equal([2], document.Bookmarks.Lines);
    }

    [Fact]
    public void UndoingARectanglePasteThatAddsLinesReturnsMarksToTheOriginalLines()
    {
        var document = Document("aa\nbb\ncc");
        var stack = document.EditorDocument.UndoStack;
        document.SetRectangleSelection(() => [new RectangleLine(0, 0, 0), new RectangleLine(3, 0, 0)]);
        document.InsertText("p\nq\nr");
        Assert.Equal("paa\nq\nrbb\ncc", document.Text);
        document.Bookmarks.Toggle(3);
        document.Bookmarks.Toggle(4);

        stack.Undo();

        Assert.Equal("aa\nbb\ncc", document.Text);
        Assert.Equal([2, 3], document.Bookmarks.Lines);
        stack.Redo();
        Assert.Equal([3, 4], document.Bookmarks.Lines);
    }

    [Fact]
    public void AMarkSetAfterUndoingAReorderFollowsItsContentThroughRedo()
    {
        var document = Document("a\nb\nc");
        var stack = document.EditorDocument.UndoStack;
        Assert.True(document.ReplaceWholeDocument("b\na\nc"));
        stack.Undo();
        document.Bookmarks.Toggle(1);
        stack.Redo();

        Assert.Equal([2], document.Bookmarks.Lines);
    }

    [Fact]
    public void UndoDropsOnlyTheOriginalOfAMarkThatWasRemoved()
    {
        var document = Document("a\nb\nc\nd");
        var stack = document.EditorDocument.UndoStack;
        document.Bookmarks.Restore([2, 3, 4]);
        document.EditorDocument.Insert(2, "x\n");
        Assert.Equal([3, 4, 5], document.Bookmarks.Lines);
        document.Bookmarks.Toggle(4);

        stack.Undo();

        Assert.Equal([2, 4], document.Bookmarks.Lines);
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    [InlineData("\r")]
    public void RandomRedoMatchesTheSameEditAppliedFreshly(string newLine)
    {
        for (var seed = 0; seed < 600; seed++)
        {
            var random = new Random(seed);
            var text = string.Join(newLine, Enumerable.Range(0, random.Next(1, 8))
                .Select(_ => new[] { "a", "bb", "", "  c", "d d" }[random.Next(5)]));
            var operation = RandomOperation(random, text, newLine);
            var document = Document(text, newLine);
            var stack = document.EditorDocument.UndoStack;
            var original = RandomMarks(random, document);
            document.Bookmarks.Restore(original);

            operation(document);
            if (!stack.CanUndo) continue;
            stack.Undo();
            Assert.True(original.SequenceEqual(document.Bookmarks.Lines), $"seed {seed} plain undo");
            var toggled = RandomMarks(random, document);
            document.Bookmarks.Restore(toggled);
            stack.Redo();

            var fresh = Document(text, newLine);
            fresh.Bookmarks.Restore(toggled);
            operation(fresh);
            Assert.Equal(fresh.Text, document.Text);
            Assert.True(fresh.Bookmarks.Lines.SequenceEqual(document.Bookmarks.Lines),
                $"seed {seed} redo: {string.Join(',', fresh.Bookmarks.Lines)} / {string.Join(',', document.Bookmarks.Lines)}");

            var changed = RandomMarks(random, document);
            document.Bookmarks.Restore(changed);
            stack.Undo();
            stack.Redo();
            Assert.True(changed.SequenceEqual(document.Bookmarks.Lines),
                $"seed {seed} round trip: {string.Join(',', changed)} / {string.Join(',', document.Bookmarks.Lines)}");


            var removing = Document(text, newLine);
            removing.Bookmarks.Restore(original);
            operation(removing);
            var kept = removing.Bookmarks.Lines.Where(_ => random.Next(2) == 0).ToArray();
            removing.Bookmarks.Restore(kept);
            removing.EditorDocument.UndoStack.Undo();
            Assert.True(!removing.Bookmarks.Lines.Except(original).Any(),
                $"seed {seed} removal only: {string.Join(',', original)} / {string.Join(',', removing.Bookmarks.Lines)}");
            removing.EditorDocument.UndoStack.Redo();
            Assert.True(kept.SequenceEqual(removing.Bookmarks.Lines), $"seed {seed} removal redo");
        }
    }

    private static int[] RandomMarks(Random random, DocumentViewModel document)
        => [.. Enumerable.Range(1, document.EditorDocument.LineCount).Where(_ => random.Next(3) == 0)];

    private static Action<DocumentViewModel> RandomOperation(Random random, string text, string newLine)
    {
        var offset = random.Next(text.Length + 1);
        var length = random.Next(text.Length - offset + 1);
        void Select(DocumentViewModel document)
        {
            document.SelectionStart = offset;
            document.SelectionLength = length;
            document.CaretIndex = offset + length;
        }

        switch (random.Next(4))
        {
            case 0:
                var piece = new[] { "x", newLine, "y" + newLine + "z", "", newLine + newLine }[random.Next(5)];
                return document => document.EditorDocument.Replace(offset, length, piece);
            case 1:
                return document =>
                {
                    Select(document);
                    document.DuplicateLines();
                };
            case 2:
                return document =>
                {
                    Select(document);
                    document.DeleteLines();
                };
            default:
                var lines = text.Split(newLine).Where(_ => random.Next(4) != 0).OrderBy(_ => random.Next()).ToList();
                var replacement = string.Join(newLine, lines.Append("new"));
                return document => document.ReplaceWholeDocument(replacement);
        }
    }
}
