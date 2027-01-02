using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Fumilume.Services;
using Fumilume.ViewModels;
using Fumilume.Views;
using Windows.Data.Pdf;
using Windows.Storage;
using Windows.Storage.Streams;
using static Fumilume.Tests.MainWindowTestKit;

namespace Fumilume.Tests;

[Collection(HeadlessAppCollection.Name)]
public sealed class UiInteractionRegressionTests(HeadlessAppFixture fixture)
{
    public static TheoryData<Key, RawInputModifiers> InterposedShortcuts => new()
    {
        { Key.B, RawInputModifiers.Control },
        { Key.B, RawInputModifiers.Control | RawInputModifiers.Shift },
        { Key.S, RawInputModifiers.Control },
        { Key.A, RawInputModifiers.None },
    };

    [Theory]
    [MemberData(nameof(InterposedShortcuts))]
    public void AnotherKeyBetweenTheChordStrokesCancelsTheChord(Key key, RawInputModifiers modifiers) => fixture.Run(() =>
    {
        using var scope = new MainWindowE2ETestHelper.Scope();
        var dialogs = new CountingDialogs();
        SetDialogs(scope.Model, dialogs);

        scope.Window.KeyPress(Key.K, RawInputModifiers.Control, default, null);
        scope.Window.KeyPress(key, modifiers, default, null);
        scope.Window.KeyPress(Key.O, RawInputModifiers.Control, default, null);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(0, dialogs.FolderPickCount);
        Assert.Equal(1, dialogs.FilePickCount);
    });

    [Fact]
    public void ModifierKeyAloneKeepsTheChordPending() => fixture.Run(() =>
    {
        using var scope = new MainWindowE2ETestHelper.Scope();
        var dialogs = new CountingDialogs();
        SetDialogs(scope.Model, dialogs);

        scope.Window.KeyPress(Key.K, RawInputModifiers.Control, default, null);
        scope.Window.KeyPress(Key.LeftCtrl, RawInputModifiers.Control, default, null);
        scope.Window.KeyPress(Key.O, RawInputModifiers.Control, default, null);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(1, dialogs.FolderPickCount);
        Assert.Equal(0, dialogs.FilePickCount);
    });

    [Fact]
    public void LeavingAPdfTabDiscardsTheUncommittedPageNumber() => fixture.Run(() =>
    {
        using var scope = new WindowScope();
        using var pdf = new PdfDocumentViewModel(@"C:\tmp\guide.pdf",
            new PdfDocumentViewModelTests.StubPdfRenderer(3), _ => Task.CompletedTask);
        var previous = scope.ViewModel.SelectedTab;
        scope.ViewModel.Tabs.Add(pdf);
        scope.ViewModel.SelectedTab = pdf;
        Dispatcher.UIThread.RunJobs();
        pdf.PageInputText = "3";

        scope.ViewModel.SelectedTab = previous;
        Dispatcher.UIThread.RunJobs();

        Assert.Equal("1", pdf.PageInputText);
    });

    [Fact]
    public void KeyboardContextMenuOnANestedNodeIsAnchoredToThatNode() => fixture.Run(() =>
    {
        using var scope = new WindowScope(width: 1100, height: 800);
        var root = Path.Combine(scope.StoragePath, "root");
        Directory.CreateDirectory(Path.Combine(root, "sub"));
        File.WriteAllText(Path.Combine(root, "sub", "note.txt"), "x");
        MainWindowE2ETestHelper.Pump(scope.ViewModel.OpenFolderPathAsync(root));
        scope.ViewModel.SidePanel.SelectSidePanelCommand.Execute(SidePanelKind.Explorer);
        var tree = scope.Window.FindControl<FolderTreeList>("FolderTree")!;
        var top = scope.ViewModel.FolderRoots[0];
        FolderTreeNode Child(FolderTreeNode parent, string name)
        {
            parent.IsExpanded = true;
            var timer = System.Diagnostics.Stopwatch.StartNew();
            while (parent.Children.All(node => node.Name != name) && timer.Elapsed < TimeSpan.FromSeconds(20))
            {
                Dispatcher.UIThread.RunJobs();
                Thread.Sleep(1);
            }

            scope.Window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            return parent.Children.Single(node => node.Name == name);
        }

        var sub = top.Name == "root" ? Child(top, "sub") : scope.ViewModel.FolderRoots.Single(node => node.Name == "sub");
        var note = Child(sub, "note.txt");
        scope.ViewModel.SelectedTreeNode = note;
        scope.Window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        tree.RaiseEvent(new ContextRequestedEventArgs());
        Dispatcher.UIThread.RunJobs();

        var flyout = scope.Window.ShownContextFlyout!;
        var target = typeof(Avalonia.Controls.Primitives.FlyoutBase)
            .GetProperty("Target", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!
            .GetValue(flyout);
        Assert.Same(note, Assert.IsType<FolderTreeItem>(target).DataContext);
        flyout.Hide();
    });

    [Fact]
    public void PdfLoadingTextStaysReadableOnTheWhitePageInBothThemes() => fixture.Run(() =>
    {
        using var scope = new WindowScope(width: 1100, height: 800);
        using var pdf = new PdfDocumentViewModel(@"C:\tmp\guide.pdf",
            new PdfDocumentViewModelTests.PausedRenderer(1), _ => Task.CompletedTask);
        scope.ViewModel.Tabs.Add(pdf);
        scope.ViewModel.SelectedTab = pdf;
        for (var round = 0; round < 8; round++)
        {
            scope.Window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
        }

        var label = scope.Window.GetVisualDescendants().OfType<TextBlock>()
            .First(block => block.Text == "PDF を描画しています…");
        var previous = Application.Current!.RequestedThemeVariant;
        try
        {
            foreach (var theme in new[] { ThemeVariant.Light, ThemeVariant.Dark })
            {
                Application.Current.RequestedThemeVariant = theme;
                Dispatcher.UIThread.RunJobs();
                var color = Assert.IsAssignableFrom<ISolidColorBrush>(label.Foreground).Color;
                Assert.True(ContrastRatio(color, Colors.White) >= 4.5, $"{theme}: {color}");
            }
        }
        finally
        {
            Application.Current.RequestedThemeVariant = previous;
        }
    });

    [Fact]
    public void InputDialogsSelectTheTextOnOpenAndCloseWithEscape() => fixture.Run(() =>
    {
        using var scope = new WindowScope();
        var dialogs = new EditorDialogService(scope.Window);
        Check(dialogs.PickLineNumberAsync(12, 100), "12");
        Check(dialogs.PromptTextAsync("名前の変更", "新しい名前", "a.txt"), "a.txt");
        Check(dialogs.PickGrepQueryAsync(new GrepQuery("needle", "C:\\work", "*.*", true, false, false)), "needle");

        void Check<T>(Task<T> task, string initial)
        {
            Dispatcher.UIThread.RunJobs();
            var dialog = Assert.Single(scope.Window.OwnedWindows);
            var input = Assert.IsType<TextBox>(dialog.FocusManager!.GetFocusedElement());
            Assert.Equal(initial, input.SelectedText);
            dialog.KeyPress(Key.Escape, RawInputModifiers.None, default, null);
            MainWindowE2ETestHelper.Pump(task);
            Assert.Null(task.Result);
        }
    });

    [Fact]
    public void PdfPagesUseTheFastEncoderUnlessTheImageIsVeryLarge()
    {
        Assert.Equal(Windows.Graphics.Imaging.BitmapEncoder.BmpEncoderId, WindowsPdfRenderer.EncoderIdFor(4000, 4000));
        Assert.Equal(Windows.Graphics.Imaging.BitmapEncoder.PngEncoderId, WindowsPdfRenderer.EncoderIdFor(4001, 4000));
    }

    [Fact]
    public void CancelledRenderingDoesNotReturnABitmap() => fixture.Run(() =>
    {
        using var storage = new TemporaryStorage();
        var path = Path.Combine(storage.Path, "page.pdf");
        File.WriteAllBytes(path, CreatePdf(transparent: false));
        var opening = WindowsPdfRenderer.OpenAsync(path);
        MainWindowE2ETestHelper.Pump(opening);
        using var renderer = opening.Result;
        using var cancellation = new CancellationTokenSource();
        var rendering = renderer.RenderAsync(0, 4, cancellation.Token);
        cancellation.Cancel();
        var timer = System.Diagnostics.Stopwatch.StartNew();
        while (!rendering.IsCompleted && timer.Elapsed < TimeSpan.FromSeconds(30))
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(1);
        }

        Assert.True(rendering.IsCanceled);
    });

    [Theory(Skip = "実描画E2E: FUMILUME_E2E_RENDER=1 で個別実行",
        SkipType = typeof(HeadlessAppFixture), SkipUnless = nameof(HeadlessAppFixture.UsesSkia))]
    [InlineData(false)]
    [InlineData(true)]
    public void RenderedPixelsMatchThePreviousPngOutput(bool transparent) => fixture.Run(() =>
    {
        using var storage = new TemporaryStorage();
        var path = Path.Combine(storage.Path, "page.pdf");
        File.WriteAllBytes(path, CreatePdf(transparent));
        var opening = WindowsPdfRenderer.OpenAsync(path);
        MainWindowE2ETestHelper.Pump(opening);
        using var renderer = opening.Result;
        var rendering = renderer.RenderAsync(0, 2);
        MainWindowE2ETestHelper.Pump(rendering);
        using var actual = rendering.Result;
        var reference = RenderAsPngAsync(path, actual.PixelSize);
        MainWindowE2ETestHelper.Pump(reference);
        using var expected = reference.Result;

        var actualPixels = Composite(actual);
        Assert.Equal(Composite(expected), actualPixels);
        Assert.True(actualPixels.Chunk(4).Select(pixel => BitConverter.ToUInt32(pixel)).Distinct().Count() > 2);
    });

    private static async Task<Bitmap> RenderAsPngAsync(string path, PixelSize size)
    {
        var document = await PdfDocument.LoadFromFileAsync(await StorageFile.GetFileFromPathAsync(path));
        using var page = document.GetPage(0);
        using var output = new InMemoryRandomAccessStream();
        await page.RenderToStreamAsync(output, new PdfPageRenderOptions
        {
            DestinationWidth = (uint)size.Width,
            DestinationHeight = (uint)size.Height,
        });
        output.Seek(0);
        using var stream = output.AsStreamForRead();
        return new Bitmap(stream);
    }

    private static byte[] Composite(Bitmap bitmap)
    {
        var size = bitmap.PixelSize;
        using var target = new RenderTargetBitmap(size);
        using (var context = target.CreateDrawingContext())
        {
            context.FillRectangle(Brushes.Magenta, new Rect(0, 0, size.Width, size.Height));
            context.DrawImage(bitmap, new Rect(0, 0, size.Width, size.Height));
        }

        var pixels = new byte[size.Width * size.Height * 4];
        var handle = System.Runtime.InteropServices.GCHandle.Alloc(pixels, System.Runtime.InteropServices.GCHandleType.Pinned);
        try
        {
            target.CopyPixels(new PixelRect(size), handle.AddrOfPinnedObject(), pixels.Length, size.Width * 4);
        }
        finally
        {
            handle.Free();
        }

        return pixels;
    }

    private static byte[] CreatePdf(bool transparent)
    {
        var content = transparent
            ? "/Half gs 1 0 0 rg 20 20 100 100 re f 0 0 1 rg 60 60 100 100 re f"
            : "1 0 0 rg 20 20 100 100 re f 0 0 0 RG 10 10 180 180 re S";
        string[] objects =
        [
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Resources << /ExtGState << /Half << /ca 0.5 >> >> >> /Contents 4 0 R >>",
            $"<< /Length {content.Length} >>\nstream\n{content}\nendstream",
        ];
        var builder = new System.Text.StringBuilder("%PDF-1.4\n");
        var offsets = new List<int>();
        for (var index = 0; index < objects.Length; index++)
        {
            offsets.Add(builder.Length);
            builder.Append(index + 1).Append(" 0 obj\n").Append(objects[index]).Append("\nendobj\n");
        }

        var xref = builder.Length;
        builder.Append("xref\n0 5\n0000000000 65535 f \n");
        foreach (var offset in offsets)
        {
            builder.Append(offset.ToString("D10", System.Globalization.CultureInfo.InvariantCulture)).Append(" 00000 n \n");
        }

        builder.Append("trailer\n<< /Size 5 /Root 1 0 R >>\nstartxref\n").Append(xref).Append("\n%%EOF\n");
        return System.Text.Encoding.ASCII.GetBytes(builder.ToString());
    }

    private static void SetDialogs(MainWindowViewModel model, IEditorDialogService dialogs)
        => typeof(MainWindowViewModel).GetField("_dialogs", BindingFlags.NonPublic | BindingFlags.Instance)!
            .SetValue(model, dialogs);

    private sealed class CountingDialogs : IEditorDialogService
    {
        public int FilePickCount { get; private set; }

        public int FolderPickCount { get; private set; }

        public Task<IReadOnlyList<string>> PickOpenPathsAsync()
        {
            FilePickCount++;
            return Task.FromResult<IReadOnlyList<string>>([]);
        }

        public Task<string?> PickFolderPathAsync()
        {
            FolderPickCount++;
            return Task.FromResult<string?>(null);
        }

        public Task<string?> PickSavePathAsync(string suggestedFileName) => Task.FromResult<string?>(null);

        public Task<UnsavedDocumentDecision> ConfirmUnsavedAsync(string documentName)
            => Task.FromResult(UnsavedDocumentDecision.Discard);

        public Task ShowErrorAsync(string title, string message) => Task.CompletedTask;

        public Task<int?> PickLineNumberAsync(int currentLine, int maximumLine) => Task.FromResult<int?>(null);

        public Task<string?> PromptTextAsync(string title, string message, string initialText)
            => Task.FromResult<string?>(null);

        public Task<bool> ConfirmAsync(string title, string message) => Task.FromResult(true);

        public Task<GrepQuery?> PickGrepQueryAsync(GrepQuery initial) => Task.FromResult<GrepQuery?>(null);

        public Task CheckForUpdatesAsync(bool manually) => Task.CompletedTask;
    }
}
