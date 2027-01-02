using System.Text;
using Fumilume.Models;
using Fumilume.Services;
using Fumilume.ViewModels;
using static Fumilume.Tests.MainWindowE2ETestHelper;

namespace Fumilume.Tests;

[Collection(HeadlessAppCollection.Name)]
public sealed class DiskAccessTests(HeadlessAppFixture fixture)
{
    [Theory]
    [InlineData("forwarded", "exists")]
    [InlineData("startup", "exists")]
    [InlineData("recent", "exists")]
    [InlineData("open", "length")]
    public void AnUnresponsiveDiskNeverBlocksTheCaller(string route, string expected) => fixture.Run(() =>
    {
        using var storage = new TemporaryStorage();
        var path = Path.Combine(storage.Path, "never.txt");
        var files = new SilentFileService();
        var model = Model(files);
        if (route == "forwarded")
        {
            Pump(model.InitializeAsync([]));
        }

        var pending = route switch
        {
            "forwarded" => model.OpenForwardedPathsAsync([path]),
            "startup" => model.InitializeAsync([path]),
            "recent" => model.OpenRecentFileAsync(path),
            _ => model.OpenPathsAsync([path]),
        };

        Assert.False(pending.IsCompleted);
        Assert.Equal([expected], files.Calls);
    });

    [Fact]
    public void MatchingATabThatDiffersOnlyInCaseDoesNotBlockTheCaller() => fixture.Run(() =>
    {
        using var storage = new TemporaryStorage();
        var path = Path.Combine(storage.Path, "never.txt");
        var files = new SilentFileService();
        var model = Model(files);
        model.SelectedDocument!.Load(path, new TextDocumentContent("a", DocumentEncoding.Utf8, "\n"));

        var pending = model.OpenPathsAsync([path.ToUpperInvariant()]);

        Assert.False(pending.IsCompleted);
        Assert.Equal(["same"], files.Calls);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RestoringAsksTheServiceWhetherTheFileExists(bool modifiedWithoutBuffer) => fixture.Run(() =>
    {
        using var storage = new TemporaryStorage();
        var path = Path.Combine(storage.Path, "never.txt");
        Assert.True(SessionStateService.Save(new SessionState
        {
            Tabs = [new SessionTabState { FilePath = path, IsModified = modifiedWithoutBuffer }],
        }));
        var files = new SilentFileService();

        var pending = Model(files, restore: true).InitializeAsync([]);

        Assert.False(pending.IsCompleted);
        Assert.Equal(["exists"], files.Calls);
    });

    [Fact]
    public async Task TheBaselineIsTheStateThatWasReadAndNotALaterOne()
    {
        using var storage = new TemporaryStorage();
        var path = Path.Combine(storage.Path, "a.txt");
        File.WriteAllText(path, "first");
        var files = new DocumentFileService();
        var content = await files.ReadAsync(path, TestContext.Current.CancellationToken);
        var read = DiskStamp.TryRead(path);
        File.WriteAllText(path, "changed after reading");

        fixture.Run(() =>
        {
            var document = new DocumentViewModel("a", _ => Task.CompletedTask);
            document.Load(path, content);
            document.Text = "mine";
            Assert.Equal(read, document.CaptureDiskStamp());
        });
    }

    [Fact]
    public async Task AWriteReportsTheStateItLeftOnDisk()
    {
        using var storage = new TemporaryStorage();
        var path = Path.Combine(storage.Path, "a.txt");
        File.WriteAllText(path, "first");
        var files = new DocumentFileService();

        var written = await files.WriteStampedAsync(path, new("second", DocumentEncoding.Utf8, "\n"),
            createBackup: true, TestContext.Current.CancellationToken);

        Assert.Equal(DiskStamp.TryRead(path), written.DiskStamp);
    }

    [Fact]
    public void AnOlderBufferMatchingTheLinkItselfIsUnchanged() => fixture.Run(() =>
    {
        var link = new DiskStamp(10, 0);
        var document = new DocumentViewModel("a", _ => Task.CompletedTask);
        document.RestoreUnsaved(null, new("mine", DocumentEncoding.Utf8, "\n"));
        document.SetRestoredDiskStamp(link);
        var content = new TextDocumentContent("disk", DocumentEncoding.Utf8, "\n")
        {
            DiskStamp = new DiskStamp(20, 4),
            LinkStamp = link,
        };

        Assert.False(document.ChangedSinceRestore(content));
        Assert.True(document.ChangedSinceRestore(content with { LinkStamp = null }));
    });

    [Theory]
    [InlineData("missing-nothing")]
    [InlineData("truncated")]
    [InlineData("short")]
    public void ADamagedExactBufferFallsBackToTheTextBuffer(string damage)
    {
        using var storage = new TemporaryStorage();
        Assert.True(SessionStateService.Save(new SessionState
        {
            Tabs = [new SessionTabState { UntitledName = "x", IsModified = true, Text = "abc\uD800def" }],
        }));
        var exact = Assert.Single(Directory.EnumerateFiles(storage.Path, "*.utf16", SearchOption.AllDirectories));
        var bytes = File.ReadAllBytes(exact);
        File.WriteAllBytes(exact, damage switch
        {
            "truncated" => bytes[..^1],
            "short" => bytes[..4],
            _ => bytes,
        });

        var text = Assert.Single(SessionStateService.Load().Tabs).Text;

        Assert.Equal(damage == "missing-nothing" ? "abc\uD800def" : "abc\uFFFDdef", text);
    }

    [Theory]
    [InlineData("EFBBBF61", "\uFEFFa")]
    [InlineData("EFBBBFEFBBBF61", "\uFEFFa")]
    [InlineData("FFFE6100", "\uFFFD\uFFFDa\0")]
    public void TextBuffersAreReadAsUtf8WithoutDroppingAMark(string hex, string expected)
    {
        using var storage = new TemporaryStorage();
        Assert.True(SessionStateService.Save(new SessionState
        {
            Tabs = [new SessionTabState { UntitledName = "x", IsModified = true, Text = "seed" }],
        }));
        var buffer = Assert.Single(Directory.EnumerateFiles(storage.Path, "tab-*.txt", SearchOption.AllDirectories));
        File.WriteAllBytes(buffer, Convert.FromHexString(hex));

        Assert.Equal(expected, Assert.Single(SessionStateService.Load().Tabs).Text);
    }

    [Theory]
    [InlineData("82A0EEE082A20A", DocumentEncoding.ShiftJis)]
    [InlineData("82A0879082A20A", DocumentEncoding.ShiftJis)]
    [InlineData("82A0879582A20A", DocumentEncoding.ShiftJis)]
    [InlineData("A4A2ADF5A4A40A", DocumentEncoding.EucJp)]
    [InlineData("A4A2ADF0A4A40D0A", DocumentEncoding.EucJp)]
    [InlineData("1B244224222D7524241B28420A", DocumentEncoding.Iso2022Jp)]
    [InlineData("1B244224222D7521261B28420A", DocumentEncoding.Iso2022Jp)]
    public void DuplicateMappingsOpenAndStayByteForByte(string hex, DocumentEncoding expected) => fixture.Run(() =>
    {
        using var storage = new TemporaryStorage();
        var path = Path.Combine(storage.Path, "a.txt");
        var bytes = Convert.FromHexString(hex);
        File.WriteAllBytes(path, bytes);
        var model = Model(new DocumentFileService());
        Pump(model.OpenPathsAsync([path]));
        var document = model.SelectedDocument!;
        Assert.Equal(expected, document.Encoding);
        Assert.DoesNotContain('\u30FB', document.Text[..2]);

        Pump(model.SaveCommand.ExecuteAsync(null));
        Assert.Equal(bytes, File.ReadAllBytes(path));
        document.Text = "x" + document.Text;
        Pump(model.SaveCommand.ExecuteAsync(null));

        Assert.Equal(document.Text, DocumentEncodingService.Decode(File.ReadAllBytes(path), expected).Text);
    });

    [Theory]
    [InlineData("EFFF")]
    [InlineData("82A0854082A2")]
    [InlineData("A4A28130")]
    public void UnassignedCodesAreStillRejected(string hex)
        => Assert.Throws<InvalidDataException>(() => DocumentEncodingService.Decode(Convert.FromHexString(hex)));

    [Theory]
    [InlineData(DocumentEncoding.ShiftJis)]
    [InlineData(DocumentEncoding.EucJp)]
    public void EverythingTheStrictLegacyDecodersAcceptEncodesBackToTheSameBytes(DocumentEncoding encoding)
    {
        var codec = DocumentEncodingService.GetEncoding(encoding);
        var failures = new List<string>();
        for (var first = 0; first < 256; first++)
        {
            Check([(byte)first]);
            for (var second = 0; second < 256; second++)
            {
                Check([(byte)first, (byte)second]);
            }
        }

        for (var second = 0xA1; second <= 0xFE; second++)
        for (var third = 0xA1; third <= 0xFE; third++)
        {
            Check([0x8F, (byte)second, (byte)third]);
        }

        Assert.Empty(failures);

        void Check(byte[] bytes)
        {
            string text;
            try
            {
                text = codec.GetString(bytes);
            }
            catch (DecoderFallbackException)
            {
                return;
            }

            if (!codec.GetBytes(text).AsSpan().SequenceEqual(bytes))
            {
                failures.Add(Convert.ToHexString(bytes));
            }
        }
    }

    private static MainWindowViewModel Model(IDocumentFileService files, bool restore = false)
        => new(files, new Dialogs(), new AppSettings { RestoreSession = restore, CheckUpdatesOnStartup = false });

    private sealed class SilentFileService : IDocumentFileService
    {
        private readonly TaskCompletionSource<bool> _never = new();

        public List<string> Calls { get; } = [];

        public Task<TextDocumentContent> ReadAsync(string path, CancellationToken cancellationToken = default)
        {
            Calls.Add("read");
            return new TaskCompletionSource<TextDocumentContent>().Task;
        }

        public Task WriteAsync(
            string path,
            TextDocumentContent content,
            bool createBackup = false,
            CancellationToken cancellationToken = default)
            => _never.Task;

        public Task<bool> IsSameItemAsync(string left, string right)
        {
            Calls.Add("same");
            return _never.Task;
        }

        public Task<bool> FileExistsAsync(string path, CancellationToken cancellationToken = default)
        {
            Calls.Add("exists");
            return _never.Task;
        }

        public Task<long?> GetLengthAsync(string path, CancellationToken cancellationToken = default)
        {
            Calls.Add("length");
            return new TaskCompletionSource<long?>().Task;
        }
    }

    private sealed class Dialogs : IEditorDialogService
    {
        public Task<IReadOnlyList<string>> PickOpenPathsAsync() => Task.FromResult<IReadOnlyList<string>>([]);
        public Task<string?> PickSavePathAsync(string suggestedFileName) => Task.FromResult<string?>(null);
        public Task<UnsavedDocumentDecision> ConfirmUnsavedAsync(string documentName)
            => Task.FromResult(UnsavedDocumentDecision.Discard);
        public Task ShowErrorAsync(string title, string message) => Task.CompletedTask;
        public Task<int?> PickLineNumberAsync(int currentLine, int maximumLine) => Task.FromResult<int?>(null);
        public Task<string?> PromptTextAsync(string title, string message, string initialText) => Task.FromResult<string?>(null);
        public Task<bool> ConfirmAsync(string title, string message) => Task.FromResult(true);
        public Task<GrepQuery?> PickGrepQueryAsync(GrepQuery initial) => Task.FromResult<GrepQuery?>(null);
        public Task CheckForUpdatesAsync(bool manually) => Task.CompletedTask;
    }
}
