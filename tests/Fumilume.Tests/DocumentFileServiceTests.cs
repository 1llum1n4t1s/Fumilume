using System.Text;
using Fumilume.Models;
using Fumilume.Services;

namespace Fumilume.Tests;

public sealed class DocumentFileServiceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"Fumilume-docfile-{Guid.NewGuid():N}");

    public DocumentFileServiceTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string PathOf(string name) => Path.Combine(_root, name);

    [Theory]
    [InlineData(DocumentEncoding.Utf8, "")]
    [InlineData(DocumentEncoding.Utf8, "ログ一行目\r\n")]
    [InlineData(DocumentEncoding.Utf8Bom, "ログ一行目\r\n")]
    [InlineData(DocumentEncoding.Utf16LittleEndian, "ログ一行目\r\n")]
    [InlineData(DocumentEncoding.Utf16BigEndian, "ログ一行目\r\n")]
    [InlineData(DocumentEncoding.Utf32LittleEndian, "ログ一行目\r\n")]
    [InlineData(DocumentEncoding.Utf32BigEndian, "ログ一行目\r\n")]
    [InlineData(DocumentEncoding.ShiftJis, "ログ一行目\r\n")]
    [InlineData(DocumentEncoding.EucJp, "ログ一行目\r\n")]
    [InlineData(DocumentEncoding.Iso2022Jp, "ログ一行目\r\n")]
    public async Task ReadWhileWriterIsOpenPreservesContentAndAllowsFurtherWrites(
        DocumentEncoding encoding, string text)
    {
        var path = PathOf("log.log");
        var service = new DocumentFileService();
        await service.WriteAsync(path, new TextDocumentContent(text, encoding, "\r\n"),
            cancellationToken: TestContext.Current.CancellationToken);
        await using var writer = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.Read);
        writer.Seek(0, SeekOrigin.End);

        var loaded = await service.ReadAsync(path, TestContext.Current.CancellationToken);

        Assert.Equal(text, loaded.Text);
        Assert.Equal(encoding, loaded.Encoding);
        Assert.Equal(text.Length == 0 ? Environment.NewLine : "\r\n", loaded.NewLine);
        await writer.WriteAsync(new byte[] { 0x0A }, TestContext.Current.CancellationToken);
        await writer.FlushAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task ReadRejectsExclusivelyLockedFile()
    {
        var path = PathOf("locked.log");
        await using var writer = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);

        await Assert.ThrowsAsync<IOException>(() =>
            new DocumentFileService().ReadAsync(path, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ReadRejectsAMissingFile()
    {
        var path = PathOf("missing.txt");

        await Assert.ThrowsAsync<FileNotFoundException>(() =>
            new DocumentFileService().ReadAsync(path, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ReadStopsWhenTheTokenIsAlreadyCanceled()
    {
        var path = PathOf("canceled.txt");
        await File.WriteAllTextAsync(path, "text", TestContext.Current.CancellationToken);
        using var canceled = new CancellationTokenSource();
        await canceled.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new DocumentFileService().ReadAsync(path, canceled.Token));
    }

    [Theory]
    [InlineData(DocumentEncoding.Utf8, false)]
    [InlineData(DocumentEncoding.Utf8Bom, true)]
    [InlineData(DocumentEncoding.Utf16LittleEndian, true)]
    [InlineData(DocumentEncoding.Utf16BigEndian, true)]
    [InlineData(DocumentEncoding.Utf32LittleEndian, true)]
    [InlineData(DocumentEncoding.Utf32BigEndian, true)]
    [InlineData(DocumentEncoding.ShiftJis, false)]
    [InlineData(DocumentEncoding.EucJp, false)]
    [InlineData(DocumentEncoding.Iso2022Jp, false)]
    public async Task WriteThenReadPreservesEncodingAndNewLines(DocumentEncoding encoding, bool hasPreamble)
    {
        var path = PathOf("round-trip.txt");
        var service = new DocumentFileService();
        var content = new TextDocumentContent("一行目\n二行目\r\n三行目", encoding, "\r\n");

        await service.WriteAsync(path, content, cancellationToken: TestContext.Current.CancellationToken);
        var loaded = await service.ReadAsync(path, TestContext.Current.CancellationToken);
        var bytes = await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken);

        Assert.Equal(encoding, loaded.Encoding);
        Assert.Equal("\r\n", loaded.NewLine);
        Assert.Equal("一行目\r\n二行目\r\n三行目", loaded.Text);
        Assert.Equal(hasPreamble, HasPreamble(bytes, encoding));
    }

    [Fact]
    public async Task ReadRejectsBytesInvalidAsSupportedEncodings()
    {
        var path = PathOf("invalid.txt");
        await File.WriteAllBytesAsync(path, [0x81, 0x20], TestContext.Current.CancellationToken);

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            new DocumentFileService().ReadAsync(path, TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(DocumentEncoding.Utf16LittleEndianNoBom)]
    [InlineData(DocumentEncoding.Utf16BigEndianNoBom)]
    [InlineData(DocumentEncoding.Utf32LittleEndianNoBom)]
    [InlineData(DocumentEncoding.Utf32BigEndianNoBom)]
    public async Task ReadDetectsBomlessUnicodeWhenNullLayoutIsUnambiguous(DocumentEncoding encoding)
    {
        var path = PathOf("bomless.txt");
        Encoding encoder = encoding switch
        {
            DocumentEncoding.Utf16LittleEndianNoBom => new UnicodeEncoding(false, false, true),
            DocumentEncoding.Utf16BigEndianNoBom => new UnicodeEncoding(true, false, true),
            DocumentEncoding.Utf32LittleEndianNoBom => new UTF32Encoding(false, false, true),
            DocumentEncoding.Utf32BigEndianNoBom => new UTF32Encoding(true, false, true),
            _ => throw new ArgumentOutOfRangeException(nameof(encoding)),
        };
        await File.WriteAllBytesAsync(
            path,
            encoder.GetBytes("plain text\r\nsecond line"),
            TestContext.Current.CancellationToken);

        var loaded = await new DocumentFileService().ReadAsync(path, TestContext.Current.CancellationToken);

        Assert.Equal(encoding, loaded.Encoding);
        Assert.Equal("plain text\r\nsecond line", loaded.Text);

        await new DocumentFileService().WriteAsync(path, loaded,
            cancellationToken: TestContext.Current.CancellationToken);
        var saved = await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken);
        var bom = encoding switch
        {
            DocumentEncoding.Utf16LittleEndianNoBom => new UnicodeEncoding(false, true).GetPreamble(),
            DocumentEncoding.Utf16BigEndianNoBom => new UnicodeEncoding(true, true).GetPreamble(),
            DocumentEncoding.Utf32LittleEndianNoBom => new UTF32Encoding(false, true).GetPreamble(),
            DocumentEncoding.Utf32BigEndianNoBom => new UTF32Encoding(true, true).GetPreamble(),
            _ => throw new ArgumentOutOfRangeException(nameof(encoding)),
        };
        Assert.False(saved.AsSpan().StartsWith(bom));
    }

    [Fact]
    public async Task ReadRetriesWhenAUtf8CharacterIsCompletedDuringTheRead()
    {
        var path = PathOf("growing.txt");
        await File.WriteAllBytesAsync(path, [0xE3, 0x81], TestContext.Current.CancellationToken);
        var appended = 0;
        var service = new DocumentFileService
        {
            WaitForAppend = async token =>
            {
                appended++;
                await using var writer = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
                await writer.WriteAsync(new byte[] { 0x82 }, token);
            },
        };

        var loaded = await service.ReadAsync(path, TestContext.Current.CancellationToken);
        Assert.Equal(1, appended);

        Assert.Equal(DocumentEncoding.Utf8, loaded.Encoding);
        Assert.Equal("あ", loaded.Text);
    }

    [Fact]
    public async Task WriteDoesNotReplaceTheOriginalWhenTextCannotBeEncoded()
    {
        var path = PathOf("original.txt");
        await File.WriteAllTextAsync(path, "original", TestContext.Current.CancellationToken);
        var content = new TextDocumentContent("emoji 😀", DocumentEncoding.ShiftJis, DocumentNewLines.Lf);

        await Assert.ThrowsAsync<EncoderFallbackException>(() =>
            new DocumentFileService().WriteAsync(
                path,
                content,
                cancellationToken: TestContext.Current.CancellationToken));

        Assert.Equal("original", await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task WriteCreatesTheMissingFolders()
    {
        var path = Path.Combine(_root, "new", "deeper", "file.txt");

        await new DocumentFileService().WriteAsync(
            path,
            new TextDocumentContent("body", DocumentEncoding.Utf8, DocumentNewLines.Lf),
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal("body", await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task WriteReplacesTheWholeContentOfAnExistingFile()
    {
        var path = PathOf("existing.txt");
        await File.WriteAllTextAsync(path, "a much longer previous body", TestContext.Current.CancellationToken);

        await new DocumentFileService().WriteAsync(
            path,
            new TextDocumentContent("new", DocumentEncoding.Utf8, DocumentNewLines.Lf),
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal("new", await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task WritingTheSameContentTwiceLeavesOnlyTheFile()
    {
        var path = PathOf("twice.txt");
        var service = new DocumentFileService();
        var content = new TextDocumentContent("same", DocumentEncoding.Utf8, DocumentNewLines.Lf);

        await service.WriteAsync(path, content, cancellationToken: TestContext.Current.CancellationToken);
        await service.WriteAsync(path, content, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal([path], Directory.GetFileSystemEntries(_root));
        Assert.Equal("same", await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task AFailedWriteLeavesNoTemporaryFileBehind()
    {
        var path = PathOf("failed.txt");
        var content = new TextDocumentContent("emoji 😀", DocumentEncoding.ShiftJis, DocumentNewLines.Lf);

        await Assert.ThrowsAsync<EncoderFallbackException>(() =>
            new DocumentFileService().WriteAsync(
                path,
                content,
                cancellationToken: TestContext.Current.CancellationToken));

        Assert.Empty(Directory.GetFileSystemEntries(_root));
    }

    [Fact]
    public async Task WriteWithBackupKeepsThePreviousContentInABakFile()
    {
        var path = PathOf("backed-up.txt");
        await File.WriteAllTextAsync(path, "previous", TestContext.Current.CancellationToken);

        await new DocumentFileService().WriteAsync(
            path,
            new TextDocumentContent("next", DocumentEncoding.Utf8, DocumentNewLines.Lf),
            createBackup: true,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal("previous", await File.ReadAllTextAsync(path + ".bak", TestContext.Current.CancellationToken));
        Assert.Equal("next", await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task WriteWithBackupOverwritesTheOlderBackup()
    {
        var path = PathOf("rebacked-up.txt");
        await File.WriteAllTextAsync(path, "previous", TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(path + ".bak", "older backup", TestContext.Current.CancellationToken);

        await new DocumentFileService().WriteAsync(
            path,
            new TextDocumentContent("next", DocumentEncoding.Utf8, DocumentNewLines.Lf),
            createBackup: true,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal("previous", await File.ReadAllTextAsync(path + ".bak", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task WriteWithoutBackupLeavesNoBakFile()
    {
        var path = PathOf("plain.txt");
        await File.WriteAllTextAsync(path, "previous", TestContext.Current.CancellationToken);

        await new DocumentFileService().WriteAsync(
            path,
            new TextDocumentContent("next", DocumentEncoding.Utf8, DocumentNewLines.Lf),
            createBackup: false,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal([path], Directory.GetFileSystemEntries(_root));
    }

    [Fact]
    public async Task WriteWithBackupOfANewFileHasNothingToBackUp()
    {
        var path = PathOf("fresh.txt");

        await new DocumentFileService().WriteAsync(
            path,
            new TextDocumentContent("first", DocumentEncoding.Utf8, DocumentNewLines.Lf),
            createBackup: true,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal([path], Directory.GetFileSystemEntries(_root));
    }

    [Fact]
    public async Task WriteStillSavesWhenTheBackupCannotBeMade()
    {
        var path = PathOf("unbackable.txt");
        await File.WriteAllTextAsync(path, "previous", TestContext.Current.CancellationToken);
        Directory.CreateDirectory(path + ".bak");

        await new DocumentFileService().WriteAsync(
            path,
            new TextDocumentContent("next", DocumentEncoding.Utf8, DocumentNewLines.Lf),
            createBackup: true,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal("next", await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void TemporaryFileCleanupDoesNotThrowWhenTheFileIsLocked()
    {
        var path = PathOf("locked.tmp");
        using var locked = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);

        DocumentFileService.TryDeleteTemporaryFile(path);

        Assert.True(File.Exists(path));
    }

    private static bool HasPreamble(byte[] bytes, DocumentEncoding encoding)
    {
        var preamble = encoding switch
        {
            DocumentEncoding.Utf8Bom => Encoding.UTF8.GetPreamble(),
            DocumentEncoding.Utf16LittleEndian => Encoding.Unicode.GetPreamble(),
            DocumentEncoding.Utf16BigEndian => Encoding.BigEndianUnicode.GetPreamble(),
            DocumentEncoding.Utf32LittleEndian => new UTF32Encoding(false, true).GetPreamble(),
            DocumentEncoding.Utf32BigEndian => new UTF32Encoding(true, true).GetPreamble(),
            _ => [],
        };
        return preamble.Length > 0 && bytes.AsSpan().StartsWith(preamble);
    }

    [Fact]
    public async Task ALegacyTextReadAgainUnchangedStillCarriesTheLinkStamp()
    {
        using var storage = new TemporaryStorage();
        var target = Path.Combine(storage.Path, "target.txt");
        byte[] text = [0x93, 0xFA, 0x96, 0x7B, 0x8C, 0xEA, 0x82, 0xCC, 0x95, 0xB6, 0x8F, 0xCD, 0x81, 0x42, 0xC4];
        await File.WriteAllBytesAsync(target, text, TestContext.Current.CancellationToken);
        var stamp = new DiskStamp(1, 2);
        var service = new DocumentFileService { LinkStampOf = _ => stamp };

        var content = await service.ReadAsync(target, TestContext.Current.CancellationToken);

        Assert.Equal(DocumentEncoding.ShiftJis, content.Encoding);
        Assert.Equal(stamp, content.LinkStamp);
    }
}
