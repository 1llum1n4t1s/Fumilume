using Fumilume.Models;
using Fumilume.Services;
using Fumilume.ViewModels;

namespace Fumilume.Tests;

/// <summary>
/// 改名・移動・削除の間は PDF を閉じてファイルの保持を外し、終わったら新しいパス（無ければ元のパス）で開き直す。
/// その開き直し（位置・ピン・選択・倍率の復元と、移動先が開けないときの退避）を、実 PDF と実ファイルで確認する。
/// シェル操作そのものは、渡した関数が実ファイルを動かして成功・失敗を返す。
/// </summary>
[Collection(HeadlessAppCollection.Name)]
public sealed class PdfTabShellOperationTests(HeadlessAppFixture fixture)
{
    private sealed class Context(string root, MainWindowViewModel vm)
    {
        public MainWindowViewModel Vm { get; } = vm;

        public string WritePdf(string name)
        {
            var path = Path.Combine(root, name);
            File.WriteAllBytes(path, PdfTextSelectionE2ETests.CreateFixturePdf());
            return path;
        }

        public string WriteText(string name)
        {
            var path = Path.Combine(root, name);
            File.WriteAllText(path, "text");
            return path;
        }

        public string PathOf(string name) => Path.Combine(root, name);

        public PdfDocumentViewModel PdfOf(string path)
            => Vm.Tabs.OfType<PdfDocumentViewModel>().Single(pdf => FileNameRules.ArePathsEqual(pdf.FilePath, path));

        /// <summary>path を newPath へ動かし、動かしたことを成功として返す操作。</summary>
        public Func<Task<ShellOperationResult>> Move(string path, string newPath) => () =>
        {
            File.Move(path, newPath);
            return Task.FromResult(ShellOperationResult.Success([new ShellTransfer(path, newPath)]));
        };

        public Task<ShellOperationResult> RunAsync(string affected, Func<Task<ShellOperationResult>> operation)
            => Vm.RunShellOperationAsync([affected], operation, detachPdfs: true);
    }

    private void Run(Func<Context, Task> body) => fixture.Run(() =>
    {
        using var storage = new TemporaryStorage();
        var root = Path.Combine(storage.Path, "work");
        Directory.CreateDirectory(root);
        // 開けない移動先は利用者へエラーとして伝わる。ここでは例外にせず受け流す。
        var vm = new MainWindowViewModel(new DocumentFileService(), new IgnoringErrorDialogs(), new AppSettings());
        SingleThreadedAsync.Run(async () =>
        {
            try
            {
                await body(new Context(root, vm));
            }
            finally
            {
                foreach (var pdf in vm.Tabs.OfType<PdfDocumentViewModel>().ToArray())
                {
                    pdf.Dispose();
                }
            }
        });
    });

    private sealed class IgnoringErrorDialogs : IEditorDialogService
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

        public Task CopyTextAsync(string text) => Task.CompletedTask;
    }

    [Fact]
    public void OpeningOnlyAPdfAtStartupReplacesTheBlankInitialDocument() => Run(async ctx =>
    {
        var path = ctx.WritePdf("a.pdf");

        await ctx.Vm.OpenPathsAsync([path]);

        Assert.Empty(ctx.Vm.Documents);
        Assert.Equal([path], ctx.Vm.Tabs.OfType<PdfDocumentViewModel>().Select(pdf => pdf.FilePath));
    });

    [Fact]
    public void OpeningNothingKeepsTheBlankDocumentAlongsideAPdf() => Run(async ctx =>
    {
        await ctx.Vm.OpenPathsAsync([ctx.WritePdf("a.pdf")]);
        ctx.Vm.NewDocumentCommand.Execute(null);
        var blank = Assert.Single(ctx.Vm.Documents);

        await ctx.Vm.OpenPathsAsync([]);
        await ctx.Vm.OpenPathsAsync([ctx.PathOf("missing.txt")]);

        Assert.Same(blank, Assert.Single(ctx.Vm.Documents));
        Assert.Same(blank, ctx.Vm.SelectedTab);
    });

    [Fact]
    public void AMovedPdfIsReopenedAtItsNewPath() => Run(async ctx =>
    {
        var path = ctx.WritePdf("a.pdf");
        var renamed = ctx.PathOf("b.pdf");
        await ctx.Vm.OpenPathsAsync([path]);

        await ctx.RunAsync(path, ctx.Move(path, renamed));

        Assert.Equal([renamed], ctx.Vm.Tabs.OfType<PdfDocumentViewModel>().Select(pdf => pdf.FilePath));
    });

    [Fact]
    public void AMovedPdfKeepsItsTabPosition() => Run(async ctx =>
    {
        var first = ctx.WriteText("first.txt");
        var path = ctx.WritePdf("a.pdf");
        var last = ctx.WriteText("last.txt");
        var renamed = ctx.PathOf("b.pdf");
        await ctx.Vm.OpenPathsAsync([first, path, last]);
        var before = ctx.Vm.Tabs.IndexOf(ctx.PdfOf(path));

        await ctx.RunAsync(path, ctx.Move(path, renamed));

        Assert.Equal(before, ctx.Vm.Tabs.IndexOf(ctx.PdfOf(renamed)));
    });

    [Fact]
    public void AMovedPdfStaysPinned() => Run(async ctx =>
    {
        var path = ctx.WritePdf("a.pdf");
        var renamed = ctx.PathOf("b.pdf");
        await ctx.Vm.OpenPathsAsync([path]);
        ctx.PdfOf(path).IsPinned = true;

        await ctx.RunAsync(path, ctx.Move(path, renamed));

        Assert.True(ctx.PdfOf(renamed).IsPinned);
    });

    [Fact]
    public void ASelectedPdfStaysSelectedAfterTheMove() => Run(async ctx =>
    {
        var path = ctx.WritePdf("a.pdf");
        var renamed = ctx.PathOf("b.pdf");
        await ctx.Vm.OpenPathsAsync([path]);
        ctx.Vm.SelectedTab = ctx.PdfOf(path);

        await ctx.RunAsync(path, ctx.Move(path, renamed));

        Assert.Same(ctx.PdfOf(renamed), ctx.Vm.SelectedTab);
    });

    [Fact]
    public void ADifferentSelectedTabStaysSelectedAfterTheMove() => Run(async ctx =>
    {
        var path = ctx.WritePdf("a.pdf");
        var text = ctx.WriteText("note.txt");
        var renamed = ctx.PathOf("b.pdf");
        await ctx.Vm.OpenPathsAsync([path, text]);
        var selected = ctx.Vm.Documents.Single(document => document.FilePath == text);
        ctx.Vm.SelectedTab = selected;

        await ctx.RunAsync(path, ctx.Move(path, renamed));

        Assert.Same(selected, ctx.Vm.SelectedTab);
    });

    [Fact]
    public void AMovedPdfKeepsItsManualZoom() => Run(async ctx =>
    {
        var path = ctx.WritePdf("a.pdf");
        var renamed = ctx.PathOf("b.pdf");
        await ctx.Vm.OpenPathsAsync([path]);
        await ctx.PdfOf(path).ActualSizeCommand.ExecuteAsync(null);

        await ctx.RunAsync(path, ctx.Move(path, renamed));

        var reopened = ctx.PdfOf(renamed);
        Assert.Equal((PdfZoomMode.Manual, 1.0), (reopened.ZoomMode, reopened.Zoom));
    });

    [Fact]
    public void ADeletedPdfIsNotReopened() => Run(async ctx =>
    {
        var path = ctx.WritePdf("a.pdf");
        await ctx.Vm.OpenPathsAsync([path]);

        await ctx.RunAsync(path, () =>
        {
            File.Delete(path);
            return Task.FromResult(ShellOperationResult.Success([new ShellTransfer(path, string.Empty)]));
        });

        Assert.Empty(ctx.Vm.Tabs.OfType<PdfDocumentViewModel>());
    });

    [Fact]
    public void AFailedOperationReopensThePdfAtItsOriginalPath() => Run(async ctx =>
    {
        var path = ctx.WritePdf("a.pdf");
        await ctx.Vm.OpenPathsAsync([path]);

        await ctx.RunAsync(path, () => Task.FromResult(ShellOperationResult.Failed("失敗")));

        Assert.Equal([path], ctx.Vm.Tabs.OfType<PdfDocumentViewModel>().Select(pdf => pdf.FilePath));
    });

    [Fact]
    public void AnOperationThatThrowsReopensThePdfAtItsOriginalPath() => Run(async ctx =>
    {
        var path = ctx.WritePdf("a.pdf");
        await ctx.Vm.OpenPathsAsync([path]);

        await ctx.RunAsync(path, () => throw new IOException("使用中"));

        Assert.Equal([path], ctx.Vm.Tabs.OfType<PdfDocumentViewModel>().Select(pdf => pdf.FilePath));
    });

    [Fact]
    public void ADestinationThatCannotBeOpenedFallsBackToTheOriginalPath() => Run(async ctx =>
    {
        var path = ctx.WritePdf("a.pdf");
        var missing = ctx.PathOf("never-created.pdf");
        await ctx.Vm.OpenPathsAsync([path]);

        // 移動したと報告されたが、移動先のファイルはない（元のファイルは残っている）。
        await ctx.RunAsync(path, () => Task.FromResult(ShellOperationResult.Success([new ShellTransfer(path, missing)])));

        Assert.Equal([path], ctx.Vm.Tabs.OfType<PdfDocumentViewModel>().Select(pdf => pdf.FilePath));
    });

    [Fact]
    public void APdfOutsideTheOperationIsLeftOpen() => Run(async ctx =>
    {
        var path = ctx.WritePdf("a.pdf");
        var other = ctx.WritePdf("other.pdf");
        await ctx.Vm.OpenPathsAsync([path, other]);
        var untouched = ctx.PdfOf(other);

        await ctx.RunAsync(path, ctx.Move(path, ctx.PathOf("b.pdf")));

        Assert.Same(untouched, ctx.PdfOf(other));
    });
}
