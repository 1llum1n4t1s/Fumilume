using Fumilume.Models;
using Fumilume.ViewModels;

namespace Fumilume.Tests;

public sealed class SavedStateTests
{
    private const string Path = @"C:\tmp\saved-state.txt";

    private static DocumentViewModel Loaded(string text)
    {
        var document = new DocumentViewModel("saved-state", _ => Task.CompletedTask);
        document.Load(Path, new TextDocumentContent(text, DocumentEncoding.Utf8, "\n"));
        return document;
    }

    private static void Group(DocumentViewModel document, object descriptor, Action edit)
    {
        Open(document, descriptor);
        edit();
        document.EditorDocument.UndoStack.EndUndoGroup();
    }

    private static void Open(DocumentViewModel document, object descriptor)
    {
        var undo = document.EditorDocument.UndoStack;
        if (ReferenceEquals(undo.LastGroupDescriptor, descriptor))
        {
            undo.StartContinuedUndoGroup(descriptor);
        }
        else
        {
            undo.StartUndoGroup(descriptor);
        }
    }

    private static void AssertFlagFollowsText(DocumentViewModel document, string saved)
        => Assert.Equal(document.Text != saved, document.IsModified);

    private static void AssertFlagFollowsTextThroughHistory(DocumentViewModel document, string saved)
    {
        document.MarkSavedContentPresent(new TextDocumentContent(saved, DocumentEncoding.Utf8, "\n"));
        AssertFlagFollowsText(document, saved);
        while (document.CanUndo)
        {
            document.EditorDocument.UndoStack.Undo();
            AssertFlagFollowsText(document, saved);
        }

        while (document.CanRedo)
        {
            document.EditorDocument.UndoStack.Redo();
            AssertFlagFollowsText(document, saved);
        }

        document.Encoding = DocumentEncoding.Utf8Bom;
        document.Encoding = DocumentEncoding.Utf8;
        AssertFlagFollowsText(document, saved);
    }

    [Fact]
    public void AContinuedGroupAfterASaveDuringTypingKeepsTheDifference()
    {
        var document = Loaded("a,b\n");
        document.EditorDocument.Insert(0, "z");
        var content = document.CreateSaveContent();
        var version = document.EditorDocument.Version;
        document.EditorDocument.Insert(1, "x");
        document.MarkSaved(Path, content, version);

        var macro = new object();
        Group(document, macro, () => document.EditorDocument.Remove(1, 1));
        Group(document, macro, () => document.EditorDocument.Insert(document.EditorDocument.TextLength, ",\n"));

        AssertFlagFollowsTextThroughHistory(document, content.Text);
    }

    [Theory]
    [InlineData("abc def", "!")]
    [InlineData("abc\ndef", "!?")]
    public void AGroupOpenedByTheEditorItselfKeepsTheDifference(string text, string typed)
    {
        var document = Loaded(text);
        var content = document.CreateSaveContent();
        var version = document.EditorDocument.Version;
        void Move(int from, int to, int length)
        {
            var undo = document.EditorDocument.UndoStack;
            undo.StartUndoGroup(new object());
            var moved = document.EditorDocument.GetText(from, length);
            document.EditorDocument.Remove(from, length);
            document.EditorDocument.Insert(to, moved);
            undo.EndUndoGroup();
        }

        Move(0, 3, 4);
        document.MarkSaved(Path, content, version);
        Move(3, 0, 4);
        Assert.False(document.IsModified);
        foreach (var character in typed)
        {
            document.EditorDocument.Insert(0, character.ToString());
            Assert.True(document.IsModified);
        }

        AssertFlagFollowsTextThroughHistory(document, content.Text);
    }

    [Fact]
    public void RandomEditsAndSavesKeepTheFlagExact()
    {
        for (var seed = 0; seed < 300; seed++)
        {
            var random = new Random(seed);
            var document = Loaded("ab\nab\n");
            string? saved = document.Text;
            var savedEncoding = document.Encoding;
            var savedNewLine = document.NewLine;
            var (restored, conflicting, missing, grouped) = (false, false, false, false);
            var macro = new object();
            (TextDocumentContent Content, object Version)? saving = null;
            var log = new List<int>();
            var text = document.EditorDocument;

            for (var step = 0; step < 80; step++)
            {
                var action = random.Next(17);
                log.Add(action);
                var offset = random.Next(text.TextLength + 1);
                var piece = new[] { "a", "b", "\n" }[random.Next(3)];
                switch (action)
                {
                    case 0: text.Insert(offset, piece); break;
                    case 1: if (offset < text.TextLength) { text.Remove(offset, 1); } break;
                    case 2: if (offset < text.TextLength) { text.Replace(offset, 1, piece); } break;
                    case 3: text.Text = text.Text.Contains('a') ? text.Text.Replace('a', 'b') : text.Text.Replace('b', 'a'); break;
                    case 4: if (document.CanUndo && !grouped) { text.UndoStack.Undo(); } break;
                    case 5: if (document.CanRedo && !grouped) { text.UndoStack.Redo(); } break;
                    case 6:
                        if (grouped) { text.UndoStack.EndUndoGroup(); }
                        else { Open(document, macro); }
                        grouped = !grouped;
                        break;
                    case 7: saving = (document.CreateSaveContent(), text.Version); break;
                    case 8:
                        if (saving is { } write)
                        {
                            document.MarkSaved(Path, write.Content, write.Version);
                            (saved, savedEncoding, savedNewLine) = (write.Content.Text, write.Content.Encoding, write.Content.NewLine);
                            (restored, conflicting, missing, saving) = (false, false, false, null);
                        }

                        break;
                    case 9:
                        document.Encoding = random.Next(2) == 0 ? DocumentEncoding.Utf8 : DocumentEncoding.Utf8Bom;
                        break;
                    case 10: document.NewLine = random.Next(2) == 0 ? "\n" : "\r\n"; break;
                    case 11: document.MarkConflictingWithDisk(); conflicting = true; break;
                    case 12: document.MarkMissingOnDisk(); missing = true; break;
                    case 13:
                        if (saved is not null)
                        {
                            document.MarkSavedContentPresent(new TextDocumentContent(saved, savedEncoding, savedNewLine));
                            (conflicting, missing) = (false, false);
                        }

                        break;
                    case 14 when !grouped && step % 3 == 0:
                        var disk = random.Next(2) == 0 ? "ab\n" : document.Text;
                        document.Load(Path, new TextDocumentContent(disk, DocumentEncoding.Utf8, "\n"));
                        (saved, savedEncoding, savedNewLine) = (disk, DocumentEncoding.Utf8, "\n");
                        (restored, conflicting, missing) = (false, false, false);
                        break;
                    case 15 when !grouped && step % 7 == 0:
                        document.RestoreUnsaved(Path, new TextDocumentContent(document.Text, document.Encoding, document.NewLine));
                        (saved, restored, conflicting, saving) = (null, true, false, null);
                        missing = document.IsMissingOnDisk;
                        break;
                    case 16:
                        if (offset + 1 < text.TextLength)
                        {
                            using (text.RunUpdate())
                            {
                                var moved = text.GetText(offset, 1);
                                text.Remove(offset, 1);
                                text.Insert(0, moved);
                            }
                        }

                        break;
                }

                var expected = restored || conflicting || missing || document.Encoding != savedEncoding
                    || document.NewLine != savedNewLine || document.Text != saved;
                Assert.True(expected == document.IsModified, $"seed {seed}: {string.Join(' ', log)}");
            }

            if (grouped)
            {
                text.UndoStack.EndUndoGroup();
            }
        }
    }

    [Fact]
    public void ADifferenceFarFromTheLastEditIsStillSeen()
    {
        var saved = new string('a', 200_000);
        var document = Loaded(saved);
        var text = document.EditorDocument;

        text.Replace(10, 1, "b");
        text.Replace(150_000, 1, "b");
        text.Replace(10, 1, "a");
        Assert.True(document.IsModified);
        text.Replace(150_000, 1, "a");

        Assert.False(document.IsModified);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RevertingManyDifferencesDoesNotRescanTheWholeText(bool fromTheBottom)
    {
        const int Differences = 200;
        const int Spacing = 5_000;
        var document = Loaded(new string('a', Differences * Spacing));
        var text = document.EditorDocument;
        for (var i = 0; i < Differences; i++)
        {
            text.Replace(i * Spacing, 1, "b");
        }

        var before = document.ComparedCharacters;
        for (var i = 0; i < Differences; i++)
        {
            text.Replace((fromTheBottom ? Differences - 1 - i : i) * Spacing, 1, "a");
        }

        Assert.False(document.IsModified);
        Assert.InRange(document.ComparedCharacters - before, 1, 10L * text.TextLength);
    }
}
