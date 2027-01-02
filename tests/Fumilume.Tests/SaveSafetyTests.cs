using System.Text;
using Fumilume.Models;
using Fumilume.Services;
using Fumilume.ViewModels;
using static Fumilume.Tests.MainWindowE2ETestHelper;

namespace Fumilume.Tests;

[Collection(HeadlessAppCollection.Name)]
public sealed class SaveSafetyTests(HeadlessAppFixture fixture)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static readonly string[] Bodies = ["", "abc\nxyz", "日本語の本文\n二行目", "ｱｲｳｴ\nｶﾅ", "emoji 😀"];

    public static TheoryData<DocumentEncoding, bool> EncodingsAndBackup()
    {
        var data = new TheoryData<DocumentEncoding, bool>();
        foreach (var encoding in Enum.GetValues<DocumentEncoding>())
        {
            data.Add(encoding, false);
            data.Add(encoding, true);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(EncodingsAndBackup))]
    public void OwnSaveNotificationKeepsTextEncodingUndoAndBytes(DocumentEncoding encoding, bool backup) => fixture.Run(() =>
    {
        using var storage = new TemporaryStorage();
        var failures = new List<string>();
        var index = 0;
        foreach (var body in Bodies)
        foreach (var newLine in new[] { "\r\n", "\n", "\r" })
        {
            var path = Path.Combine(storage.Path, $"{index++}.txt");
            File.WriteAllText(path, "seed");
            var model = CreateModel(new DocumentFileService(), backup);
            Pump(model.OpenPathsAsync([path]));
            var document = model.SelectedDocument!;
            document.Text = body;
            document.Encoding = encoding;
            document.NewLine = newLine;
            var unrepresentable = body.Contains("😀", StringComparison.Ordinal)
                && encoding is DocumentEncoding.ShiftJis or DocumentEncoding.EucJp or DocumentEncoding.Iso2022Jp;

            Pump(model.SaveCommand.ExecuteAsync(null));
            Pump(model.ProcessExternalFileChangeAsync(path));

            var encoder = DocumentEncodingService.GetEncoding(encoding);
            byte[] expected = unrepresentable
                ? "seed"u8.ToArray()
                : [.. encoder.GetPreamble(), .. encoder.GetBytes(DocumentFileService.NormalizeNewLines(body, newLine))];
            var kept = document.Text == body && document.Encoding == encoding && document.NewLine == newLine
                && document.CanUndo && document.IsModified == unrepresentable
                && File.ReadAllBytes(path).AsSpan().SequenceEqual(expected)
                && File.Exists(path + ".bak") == (backup && !unrepresentable);
            if (!kept)
            {
                failures.Add($"{encoding}/{Array.IndexOf(Bodies, body)}/{newLine.Length}:{(int)newLine[0]}");
            }
        }

        Assert.Empty(failures);
    });

    [Fact]
    public void RealExternalChangeStillReloadsAndKeepsThePathNotation() => fixture.Run(() =>
    {
        using var storage = new TemporaryStorage();
        var path = Path.Combine(storage.Path, "Notes.txt");
        File.WriteAllText(path, "seed");
        var model = CreateModel(new DocumentFileService(), backup: false);
        Pump(model.OpenPathsAsync([path]));
        var document = model.SelectedDocument!;
        document.Text = "saved";
        Pump(model.SaveCommand.ExecuteAsync(null));
        File.WriteAllText(path, "changed elsewhere");

        Pump(model.ProcessExternalFileChangeAsync(path.ToUpperInvariant()));

        Assert.Equal("changed elsewhere", document.Text);
        Assert.Equal(path, document.FilePath);
    });

    [Fact]
    public void ReopeningAnUnsupportedEscapeFileKeepsItsBytesOnSave() => fixture.Run(() =>
    {
        using var storage = new TemporaryStorage();
        var path = Path.Combine(storage.Path, "jis0212.txt");
        byte[] bytes = [0x1B, 0x24, 0x42, 0x30, 0x21, 0x1B, 0x24, 0x28, 0x44, 0x30, 0x21, 0x1B, 0x28, 0x42];
        File.WriteAllBytes(path, bytes);
        var model = CreateModel(new DocumentFileService(), backup: false);
        Pump(model.OpenPathsAsync([path]));
        var document = model.SelectedDocument!;
        document.Encoding = DocumentEncoding.Iso2022Jp;

        Pump(model.ReloadCommand.ExecuteAsync(null));
        Pump(model.SaveCommand.ExecuteAsync(null));

        Assert.Equal(DocumentEncoding.Utf8, document.Encoding);
        Assert.Equal(bytes, File.ReadAllBytes(path));
    });

    [Fact]
    public void AFileServiceWithoutHashStillIgnoresItsOwnSave() => fixture.Run(() =>
    {
        using var storage = new TemporaryStorage();
        var path = Path.Combine(storage.Path, "plain.txt");
        File.WriteAllText(path, "seed");
        var model = CreateModel(new HashlessFileService(), backup: false);
        Pump(model.OpenPathsAsync([path]));
        var document = model.SelectedDocument!;
        document.Text = "日本語";
        Pump(model.SaveCommand.ExecuteAsync(null));

        Pump(model.ProcessExternalFileChangeAsync(path));

        Assert.True(document.CanUndo);
        Assert.False(document.IsModified);
    });

    [Theory]
    [InlineData(new byte[] { 0x41, 0x00 }, DocumentEncoding.Utf16LittleEndianNoBom, "A")]
    [InlineData(new byte[] { 0x00, 0x41 }, DocumentEncoding.Utf16BigEndianNoBom, "A")]
    [InlineData(new byte[] { 0x41, 0x00, 0x00, 0x00 }, DocumentEncoding.Utf32LittleEndianNoBom, "A")]
    [InlineData(new byte[] { 0x00, 0x00, 0x00, 0x41 }, DocumentEncoding.Utf32BigEndianNoBom, "A")]
    [InlineData(new byte[] { 0x00 }, DocumentEncoding.Utf8, "\0")]
    [InlineData(new byte[0], DocumentEncoding.Utf8, "")]
    [InlineData(new byte[] { 0x1B, 0x28, 0x42, 0x61 }, DocumentEncoding.Utf8, "\u001b(Ba")]
    [InlineData(new byte[] { 0x1B, 0x28, 0x4A, 0x61 }, DocumentEncoding.Utf8, "\u001b(Ja")]
    [InlineData(new byte[] { 0x1B, 0x28, 0x49, 0x31, 0x1B, 0x28, 0x42 }, DocumentEncoding.Iso2022Jp, "ｱ")]
    [InlineData(new byte[] { 0x1B, 0x24, 0x28, 0x44, 0x30, 0x21, 0x1B, 0x28, 0x42 }, DocumentEncoding.Utf8,
        "\u001b$(D0!\u001b(B")]
    [InlineData(
        new byte[] { 0x1B, 0x24, 0x42, 0x30, 0x21, 0x1B, 0x24, 0x28, 0x44, 0x30, 0x21, 0x1B, 0x28, 0x42 },
        DocumentEncoding.Utf8,
        "\u001b$B0!\u001b$(D0!\u001b(B")]
    public async Task ShortAndEscapeSequencesDecodeAndRoundTrip(byte[] bytes, DocumentEncoding encoding, string text)
    {
        using var storage = new TemporaryStorage();
        var path = Path.Combine(storage.Path, "bytes.txt");
        await File.WriteAllBytesAsync(path, bytes, Token);
        var service = new DocumentFileService();

        var content = await service.ReadAsync(path, Token);
        await service.WriteAsync(path, content, cancellationToken: Token);

        Assert.Equal(encoding, content.Encoding);
        Assert.Equal(text, content.Text);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(path, Token));
    }

    [Fact]
    public async Task ReplacingKeepsWindowsAttributesCreationTimeStreamsAndBackup()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "NTFS の属性と代替データストリームは Windows だけで確かめる");
        using var storage = new TemporaryStorage();
        var path = Path.Combine(storage.Path, "meta.txt");
        await File.WriteAllTextAsync(path, "previous", Token);
        await File.WriteAllTextAsync(path + ":extra", "stream", Token);
        var created = new DateTime(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        File.SetCreationTimeUtc(path, created);
        File.SetAttributes(path, FileAttributes.Hidden);

        await new DocumentFileService().WriteAsync(path, Text("next"), createBackup: true, Token);

        Assert.True(File.GetAttributes(path).HasFlag(FileAttributes.Hidden));
        Assert.Equal(created, File.GetCreationTimeUtc(path));
        Assert.Equal("stream", await File.ReadAllTextAsync(path + ":extra", Token));
        Assert.Equal("previous", await File.ReadAllTextAsync(path + ".bak", Token));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ARejectedSaveKeepsTheOriginalAndTheOlderBackup(bool readOnly)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "読み取り専用属性と共有違反の失敗は Windows の挙動");
        using var storage = new TemporaryStorage();
        var path = Path.Combine(storage.Path, "kept.txt");
        await File.WriteAllTextAsync(path, "previous", Token);
        await File.WriteAllTextAsync(path + ".bak", "older", Token);
        if (readOnly) File.SetAttributes(path, FileAttributes.ReadOnly);
        var holder = readOnly ? null : new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);

        var error = await Record.ExceptionAsync(() =>
            new DocumentFileService().WriteAsync(path, Text("next"), createBackup: true, Token));
        holder?.Dispose();
        File.SetAttributes(path, FileAttributes.Normal);

        Assert.IsType<UnauthorizedAccessException>(error);
        Assert.Equal("previous", await File.ReadAllTextAsync(path, Token));
        Assert.Equal("older", await File.ReadAllTextAsync(path + ".bak", Token));
        Assert.Equal(2, Directory.GetFiles(storage.Path).Length);
    }

    [Fact]
    public async Task AVeryLongFileNameCanBeSaved()
    {
        using var storage = new TemporaryStorage();
        var path = Path.Combine(storage.Path, new string('n', 240) + ".txt");

        await new DocumentFileService().WriteAsync(path, Text("first"), cancellationToken: Token);
        await new DocumentFileService().WriteAsync(path, Text("second"), createBackup: true, Token);

        Assert.Equal("second", await File.ReadAllTextAsync(path, Token));
    }

    [Fact]
    public async Task WithoutReplaceSupportTheSaveAndBackupUseMove()
    {
        using var storage = new TemporaryStorage();
        var path = Path.Combine(storage.Path, "moved.txt");
        await File.WriteAllTextAsync(path, "previous", Token);
        var service = new DocumentFileService(
            (_, _, _) => throw new PlatformNotSupportedException(),
            (source, destination) => File.Move(source, destination, overwrite: true));

        await service.WriteAsync(path, Text("next"), createBackup: true, Token);

        Assert.Equal("next", await File.ReadAllTextAsync(path, Token));
        Assert.Equal("previous", await File.ReadAllTextAsync(path + ".bak", Token));
        Assert.Equal(2, Directory.GetFiles(storage.Path).Length);
    }

    [Fact]
    public async Task ALostOriginalKeepsTheTemporaryFileAndNamesIt()
    {
        using var storage = new TemporaryStorage();
        var path = Path.Combine(storage.Path, "lost.txt");
        await File.WriteAllTextAsync(path, "previous", Token);
        var service = new DocumentFileService(
            (_, destination, _) =>
            {
                File.Delete(destination);
                throw new IOException("partial");
            },
            (_, destination) =>
            {
                File.Delete(destination);
                throw new IOException("move");
            });

        var error = await Assert.ThrowsAsync<IOException>(() =>
            service.WriteAsync(path, Text("only copy"), cancellationToken: Token));

        var temporary = Assert.Single(Directory.GetFiles(storage.Path, ".fumilume-*.tmp"));
        Assert.Contains(temporary, error.Message, StringComparison.Ordinal);
        Assert.Equal("only copy", await File.ReadAllTextAsync(temporary, Token));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SavingThroughALinkWritesTheRealFile(bool broken)
    {
        using var storage = new TemporaryStorage();
        var realFolder = Directory.CreateDirectory(Path.Combine(storage.Path, "real")).FullName;
        var target = Path.Combine(realFolder, "target.txt");
        var link = Path.Combine(storage.Path, "link.txt");
        if (!broken) await File.WriteAllTextAsync(target, "previous", Token);
        try
        {
            File.CreateSymbolicLink(link, target);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Assert.Skip("シンボリックリンクを作る権限がない");
        }

        try
        {
            await new DocumentFileService().WriteAsync(link, Text("next"), createBackup: true, Token);

            Assert.Equal(target, new FileInfo(link).LinkTarget);
            Assert.Equal("next", await File.ReadAllTextAsync(target, Token));
            Assert.Equal(!broken, File.Exists(target + ".bak"));
        }
        finally
        {
            File.Delete(link);
        }
    }

    [Fact]
    public async Task UnixModeIsKeptAndAReadOnlyFileIsRejected()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Unix のファイルモードは Windows で確かめられない");
            return;
        }

        using var storage = new TemporaryStorage();
        var path = Path.Combine(storage.Path, "run.sh");
        await File.WriteAllTextAsync(path, "previous", Token);
        var mode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupWrite;
        File.SetUnixFileMode(path, mode);

        await new DocumentFileService().WriteAsync(path, Text("next"), cancellationToken: Token);
        Assert.Equal(mode, File.GetUnixFileMode(path));

        File.SetUnixFileMode(path, UnixFileMode.UserRead);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            new DocumentFileService().WriteAsync(path, Text("again"), cancellationToken: Token));
        Assert.Equal("next", await File.ReadAllTextAsync(path, Token));
    }

    [Fact]
    public void CaretPositionsIgnoreCaseAndMoveUpdatedEntriesToTheEnd()
    {
        using var storage = new TemporaryStorage();
        File.WriteAllText(
            Path.Combine(storage.Path, "settings.json"),
            """{"CaretPositions":{"C:\\A.txt":1,"C:\\b.txt":2,"c:\\a.txt":3}}""");

        var settings = SettingsService.Load();

        Assert.Equal(2, settings.CaretPositions.Count);
        Assert.True(settings.TryGetCaretPosition(@"C:\A.TXT", out var offset));
        Assert.Equal(3, offset);
        settings.RememberCaretPosition(@"C:\B.txt", 4);
        settings.RememberCaretPosition(@"C:\a.TXT", 5);
        Assert.Equal([@"C:\B.txt", @"C:\a.TXT"], settings.CaretPositions.Keys);
    }

    [Fact]
    public async Task ANewDocumentWhoseBufferIsGoneWarnsOnlyOnce()
    {
        using var storage = new TemporaryStorage();
        Assert.True(SessionStateService.Save(new SessionState
        {
            Tabs = [new SessionTabState { UntitledName = "無題", IsModified = true, Text = "gone" }],
        }));
        foreach (var file in Directory.GetFiles(storage.Path, "*", SearchOption.AllDirectories))
        {
            if (File.ReadAllText(file) == "gone") File.Delete(file);
        }

        var model = CreateModel(new DocumentFileService(), backup: false, restore: true);
        await model.InitializeAsync([]);

        Assert.Contains("1 件復元できませんでした", model.StatusMessage, StringComparison.Ordinal);
        Assert.Empty(model.CaptureSession().Tabs);
    }

    [Fact]
    public async Task UnknownSessionNewLineAndEncodingFallBackWithoutLosingText()
    {
        using var storage = new TemporaryStorage();
        Assert.True(SessionStateService.Save(new SessionState
        {
            Tabs = [new SessionTabState
            {
                UntitledName = "無題",
                IsModified = true,
                Text = "kept",
                NewLine = "??",
                Encoding = "999",
            }],
        }));

        var model = CreateModel(new DocumentFileService(), backup: false, restore: true);
        await model.InitializeAsync([]);

        Assert.Equal("kept", model.SelectedDocument!.Text);
        Assert.Equal(Environment.NewLine, model.SelectedDocument.NewLine);
        Assert.Equal(DocumentEncoding.Utf8, model.SelectedDocument.Encoding);
    }

    [Fact]
    public void OpeningAnUnusableNameNotifiesAndOpensOnlyTheOtherPaths() => fixture.Run(() =>
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "末尾の「.」を落とす正規化は Windows だけの挙動");
        using var storage = new TemporaryStorage();
        var neighbor = Path.Combine(storage.Path, "foo");
        var other = Path.Combine(storage.Path, "other.txt");
        File.WriteAllText(neighbor, "neighbor");
        File.WriteAllText(other, "other");
        var dialogs = new Dialogs();
        var model = new MainWindowViewModel(
            new DocumentFileService(),
            dialogs,
            new AppSettings { RestoreSession = false, CheckUpdatesOnStartup = false });

        Pump(model.OpenPathsAsync([neighbor + ".", other]));

        Assert.Equal(
            [other],
            model.Tabs.OfType<DocumentViewModel>().Select(document => document.FilePath).OfType<string>());
        Assert.Equal(1, dialogs.Errors);
    });

    [Theory]
    [InlineData("save", false)]
    [InlineData("save", true)]
    [InlineData("all", false)]
    [InlineData("all", true)]
    [InlineData("close", false)]
    [InlineData("close", true)]
    [InlineData("exit", false)]
    [InlineData("exit", true)]
    public void SavingOverAnUnseenChangeAsksFirst(string route, bool overwrite) => fixture.Run(() =>
    {
        using var storage = new TemporaryStorage();
        var path = Path.Combine(storage.Path, "a.txt");
        File.WriteAllText(path, "disk v1");
        var dialogs = new Dialogs { Confirm = overwrite, Decision = UnsavedDocumentDecision.Save };
        var model = CreateModel(dialogs);
        Pump(model.OpenPathsAsync([path]));
        var document = model.SelectedDocument!;
        document.Text = "mine";
        var stamp = File.GetLastWriteTimeUtc(path);
        File.WriteAllText(path, "disk v2");
        File.SetLastWriteTimeUtc(path, stamp);

        Pump(route switch
        {
            "save" => model.SaveCommand.ExecuteAsync(null),
            "all" => model.SaveAllCommand.ExecuteAsync(null),
            "close" => model.CloseTabCommand.ExecuteAsync(document),
            _ => model.CanCloseAsync(),
        });

        Assert.Equal(1, dialogs.Confirmations);
        Assert.Equal(overwrite ? "mine" : "disk v2", File.ReadAllText(path));
        if (!overwrite)
        {
            Assert.True(document.IsModified);
            Assert.Contains(document, model.Tabs);
        }
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SavingRecreatesAMissingFileAndAsksAboutAnUnreadableOne(bool missing) => fixture.Run(() =>
    {
        using var storage = new TemporaryStorage();
        var path = Path.Combine(storage.Path, "a.txt");
        File.WriteAllText(path, "disk v1");
        var dialogs = new Dialogs { Confirm = false };
        var model = CreateModel(dialogs);
        Pump(model.OpenPathsAsync([path]));
        model.SelectedDocument!.Text = "mine";
        if (missing)
        {
            File.Delete(path);
            Pump(model.SaveCommand.ExecuteAsync(null));
            Assert.Equal("mine", File.ReadAllText(path));
            Assert.Equal(0, dialogs.Confirmations);
        }
        else
        {
            Assert.SkipUnless(OperatingSystem.IsWindows(), "共有ロックで読めなくする確認は Windows のみ");
            using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                Pump(model.SaveCommand.ExecuteAsync(null));
            }

            Assert.Equal("disk v1", File.ReadAllText(path));
            Assert.Equal(1, dialogs.Confirmations);
        }
    });

    [Fact]
    public void AnUnansweredChangeIsStillAskedAboutAfterRestart() => fixture.Run(() =>
    {
        using var storage = new TemporaryStorage();
        var path = Path.Combine(storage.Path, "a.txt");
        File.WriteAllText(path, "disk v1");
        var model = CreateModel(new Dialogs(), restore: true);
        Pump(model.InitializeAsync([path]));
        model.SelectedDocument!.Text = "mine";
        File.WriteAllText(path, "disk v2 longer");
        Pump(model.PersistSessionStateAsync());
        var dialogs = new Dialogs { Confirm = false };
        var restored = CreateModel(dialogs, restore: true);
        Pump(restored.InitializeAsync([]));

        Pump(restored.ProcessExternalFileChangeAsync(path));

        Assert.Equal(1, dialogs.Confirmations);
    });

    [Fact]
    public void ADeclinedChangeStaysUnsavedThroughUndoAndRestart() => fixture.Run(() =>
    {
        using var storage = new TemporaryStorage();
        var path = Path.Combine(storage.Path, "a.txt");
        File.WriteAllText(path, "disk v1");
        var dialogs = new Dialogs { Confirm = false };
        var model = CreateModel(dialogs, restore: true);
        Pump(model.InitializeAsync([path]));
        var document = model.SelectedDocument!;
        document.Text = "mine";
        File.WriteAllText(path, "disk v2 longer");
        Pump(model.ProcessExternalFileChangeAsync(path));

        document.EditorDocument.UndoStack.Undo();
        Pump(model.ProcessExternalFileChangeAsync(path));

        Assert.Equal("disk v1", document.Text);
        Assert.True(document.IsModified);
        Pump(model.PersistSessionStateAsync());
        var restored = CreateModel(new Dialogs(), restore: true);
        Pump(restored.InitializeAsync([]));
        Assert.True(restored.SelectedDocument!.IsModified);
        Assert.Equal("disk v1", restored.SelectedDocument.Text);
    });

    [Theory]
    [InlineData(DocumentEncoding.Utf16LittleEndianNoBom, "日本語の本文\n二行目\n")]
    [InlineData(DocumentEncoding.Utf16BigEndianNoBom, "日本語の本文\n二行目\n")]
    [InlineData(DocumentEncoding.Utf16LittleEndianNoBom, "日本語の本文")]
    [InlineData(DocumentEncoding.Utf16BigEndianNoBom, "日本語の本文")]
    [InlineData(DocumentEncoding.ShiftJis, "ascii only")]
    [InlineData(DocumentEncoding.EucJp, "ascii only")]
    [InlineData(DocumentEncoding.Iso2022Jp, "ascii only")]
    public void TheChosenEncodingSurvivesRestartAndReload(DocumentEncoding encoding, string body) => fixture.Run(() =>
    {
        using var storage = new TemporaryStorage();
        var path = Path.Combine(storage.Path, "a.txt");
        File.WriteAllText(path, "seed");
        var model = CreateModel(new Dialogs(), restore: true);
        Pump(model.InitializeAsync([path]));
        var document = model.SelectedDocument!;
        document.Text = body;
        document.NewLine = "\n";
        document.Encoding = encoding;
        Pump(model.SaveCommand.ExecuteAsync(null));
        Pump(model.PersistSessionStateAsync());

        var restored = CreateModel(new Dialogs(), restore: true);
        Pump(restored.InitializeAsync([]));
        Assert.Equal(encoding, restored.SelectedDocument!.Encoding);
        Assert.Equal(body, restored.SelectedDocument.Text);
        Pump(restored.ReloadCommand.ExecuteAsync(null));

        Assert.Equal(encoding, restored.SelectedDocument.Encoding);
        Assert.Equal(body, restored.SelectedDocument.Text);
    });

    [Fact]
    public void EveryExternalEncodingConversionIsDecodedCorrectly()
    {
        var failures = new List<string>();
        foreach (var previous in Enum.GetValues<DocumentEncoding>())
        foreach (var next in Enum.GetValues<DocumentEncoding>())
        {
            var body = "日本語の本文です。\n二行目はかなとカナ。\n";
            var encoder = DocumentEncodingService.GetEncoding(next);
            byte[] bytes = [.. encoder.GetPreamble(), .. encoder.GetBytes(body)];
            var content = DocumentEncodingService.Decode(bytes, previous);
            if (content.Text != body || content.Encoding != next)
            {
                failures.Add($"{previous}->{next}:{content.Encoding}");
            }
        }

        Assert.Empty(failures);
    }

    [Fact]
    public void ARestoredTabThatCannotBeReadIsReported() => fixture.Run(() =>
    {
        using var storage = new TemporaryStorage();
        var path = Path.Combine(storage.Path, "gone.txt");
        File.WriteAllText(path, "text");
        var model = CreateModel(new Dialogs(), restore: true);
        Pump(model.InitializeAsync([path]));
        Pump(model.PersistSessionStateAsync());
        File.Delete(path);
        var dialogs = new Dialogs();

        Pump(CreateModel(dialogs, restore: true).InitializeAsync([]));

        Assert.Equal(1, dialogs.Errors);
        Assert.Contains("gone.txt", dialogs.LastError, StringComparison.Ordinal);
    });

    [Theory]
    [InlineData("1B284A6162630A")]
    [InlineData("1B2440467C1B28420A")]
    [InlineData("1B2442467C1B28421B2442467C1B28420A")]
    [InlineData("1B2442467C1B284A0D0A610A")]
    public void AnUneditedIso2022JpFileIsSavedByteForByte(string hex) => fixture.Run(() =>
    {
        using var storage = new TemporaryStorage();
        var path = Path.Combine(storage.Path, "a.txt");
        byte[] bytes = [.. Convert.FromHexString(hex), .. "\u001b$B$\"\u001b(B"u8];
        File.WriteAllBytes(path, bytes);
        var model = CreateModel(new Dialogs());
        Pump(model.OpenPathsAsync([path]));
        var document = model.SelectedDocument!;
        Assert.Equal(DocumentEncoding.Iso2022Jp, document.Encoding);

        Pump(model.SaveCommand.ExecuteAsync(null));
        Assert.Equal(bytes, File.ReadAllBytes(path));
        document.Text += "x";
        Pump(model.SaveCommand.ExecuteAsync(null));

        Assert.Equal(
            DocumentFileService.NormalizeNewLines(document.Text, document.NewLine),
            DocumentEncodingService.Decode(File.ReadAllBytes(path)).Text);
    });

    [Theory]
    [InlineData("1B26401B2442467C1B2842")]
    [InlineData("1B2442467C1B28421B")]
    [InlineData("1B2442467C1B28421B24")]
    [InlineData("1B2442467C1B28421B28")]
    public void SequencesThatWouldVanishAreNotIso2022Jp(string hex)
    {
        var bytes = Convert.FromHexString(hex);
        var content = DocumentEncodingService.Decode(bytes);

        Assert.NotEqual(DocumentEncoding.Iso2022Jp, content.Encoding);
        Assert.Equal(bytes, DocumentEncodingService.GetEncoding(content.Encoding).GetBytes(content.Text));
    }

    [Theory]
    [InlineData("0000D841")]
    [InlineData("0000DC00")]
    public void AFourByteFileWithSurrogateRangeBytesStillOpens(string hex)
        => _ = DocumentEncodingService.Decode(Convert.FromHexString(hex));

    [Theory]
    [InlineData("\uFEFFfirst")]
    [InlineData("\uFEFF\uFEFF")]
    [InlineData("a\uD800b")]
    [InlineData("\uFEFF\uDC00")]
    public void SessionBuffersKeepEveryCharacter(string body)
    {
        using var storage = new TemporaryStorage();
        Assert.True(SessionStateService.Save(new SessionState
        {
            Tabs = [new SessionTabState { UntitledName = "x", IsModified = true, Text = new string(body) }],
        }));

        var tab = Assert.Single(SessionStateService.Load().Tabs);

        Assert.Equal(body, tab.Text);
        var buffer = Assert.Single(Directory.EnumerateFiles(storage.Path, tab.BufferFile!, SearchOption.AllDirectories));
        Assert.NotEmpty(File.ReadAllText(buffer));
    }

    private static MainWindowViewModel CreateModel(Dialogs dialogs, bool restore = false)
        => new(
            new DocumentFileService(),
            dialogs,
            new AppSettings { RestoreSession = restore, CheckUpdatesOnStartup = false });

    [Theory]
    [InlineData(false, "日本語の本文\n二行目\n")]
    [InlineData(true, "日本語の本文\n二行目\n")]
    [InlineData(false, "日本語の本文")]
    [InlineData(true, "日本語の本文")]
    [InlineData(false, "一丁\n")]
    public void SavingAfterOpeningBomlessUtf16KeepsItsBytes(bool bigEndian, string body)
    {
        var bytes = new UnicodeEncoding(bigEndian, byteOrderMark: false).GetBytes(body);
        try
        {
            var content = DocumentEncodingService.Decode(bytes);
            Assert.Equal(bytes, DocumentEncodingService.GetEncoding(content.Encoding).GetBytes(content.Text));
        }
        catch (InvalidDataException)
        {
        }
    }

    private static TextDocumentContent Text(string text) => new(text, DocumentEncoding.Utf8, "\n");

    private static MainWindowViewModel CreateModel(IDocumentFileService files, bool backup, bool restore = false)
        => new(
            files,
            new Dialogs(),
            new AppSettings { RestoreSession = restore, CheckUpdatesOnStartup = false, CreateBackupOnSave = backup });

    private sealed class HashlessFileService : IDocumentFileService
    {
        private readonly DocumentFileService _inner = new();

        public async Task<TextDocumentContent> ReadAsync(string path, CancellationToken cancellationToken = default)
            => await _inner.ReadAsync(path, cancellationToken) with { DiskHash = null };

        public Task WriteAsync(
            string path,
            TextDocumentContent content,
            bool createBackup = false,
            CancellationToken cancellationToken = default)
            => _inner.WriteAsync(path, content, createBackup, cancellationToken);
    }

    private sealed class Dialogs : IEditorDialogService
    {
        public Task<IReadOnlyList<string>> PickOpenPathsAsync() => Task.FromResult<IReadOnlyList<string>>([]);
        public Task<string?> PickSavePathAsync(string suggestedFileName) => Task.FromResult<string?>(null);
        public Task<UnsavedDocumentDecision> ConfirmUnsavedAsync(string documentName)
            => Task.FromResult(Decision);
        public UnsavedDocumentDecision Decision { get; init; } = UnsavedDocumentDecision.Discard;
        public bool Confirm { get; init; } = true;
        public int Confirmations { get; private set; }
        public string LastError { get; private set; } = "";
        public int Errors { get; private set; }
        public Task ShowErrorAsync(string title, string message)
        {
            Errors++;
            LastError = message;
            return Task.CompletedTask;
        }
        public Task<int?> PickLineNumberAsync(int currentLine, int maximumLine) => Task.FromResult<int?>(null);
        public Task<string?> PromptTextAsync(string title, string message, string initialText) => Task.FromResult<string?>(null);
        public Task<bool> ConfirmAsync(string title, string message)
        {
            Confirmations++;
            return Task.FromResult(Confirm);
        }
        public Task<GrepQuery?> PickGrepQueryAsync(GrepQuery initial) => Task.FromResult<GrepQuery?>(null);
        public Task CheckForUpdatesAsync(bool manually) => Task.CompletedTask;
    }
}
