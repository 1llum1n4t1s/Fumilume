using Avalonia.Controls;
using Fumilume.Services;

namespace Fumilume.Tests;

[Collection(HeadlessAppCollection.Name)]
public sealed class MacFileClipboardTests(HeadlessAppFixture fixture)
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ACutStaysACutOnlyWhileThePasteboardIsTheOneWritten(bool copiedAgainOutside) => fixture.Run(() =>
    {
        using var storage = new TemporaryStorage();
        var path = Path.Combine(storage.Path, "a.txt");
        File.WriteAllText(path, "a");
        var window = new Window();
        window.Show();
        var change = 1L;
        var clipboard = new MacFileClipboard(
            () => window.Clipboard, () => window.StorageProvider, () => change, () => [path], url => url);

        SingleThreadedAsync.Run(async () =>
        {
            Assert.True(await clipboard.SetAsync([path], isCut: true));
            var written = await clipboard.GetAsync();
            Assert.True(written!.IsCut);
            if (copiedAgainOutside)
            {
                change++;
            }

            var read = await clipboard.GetAsync();

            Assert.Equal(!copiedAgainOutside, read!.IsCut);
            Assert.Equal(!copiedAgainOutside, await clipboard.ClearIfUnchangedAsync(written.Token));
        });
        window.Close();
    });

    [Fact]
    public void AMissingFileIsStillReadAsAPath() => fixture.Run(() =>
    {
        var window = new Window();
        window.Show();
        var gone = Path.Combine(Path.GetTempPath(), "fumilume-gone", "gone.txt");
        var clipboard = new MacFileClipboard(
            () => window.Clipboard, () => window.StorageProvider, () => 1, () => [gone], url => url);

        SingleThreadedAsync.Run(async () => Assert.Equal([gone], (await clipboard.GetAsync())!.Paths));
        window.Close();
    });

    [Fact]
    public void AReferenceUrlThatCannotBeResolvedIsKeptAndResolvingRunsOffTheUiThread() => fixture.Run(() =>
    {
        var window = new Window();
        window.Show();
        const string reference = "file:///.file/id=6571367.123";
        var found = Path.Combine(Path.GetTempPath(), "found.txt");
        var uiThread = Environment.CurrentManagedThreadId;
        var resolvedOn = new List<int>();
        var clipboard = new MacFileClipboard(
            () => window.Clipboard,
            () => window.StorageProvider,
            () => 1,
            () => ["file:///found.txt", reference],
            url =>
            {
                resolvedOn.Add(Environment.CurrentManagedThreadId);
                return url == reference ? null : found;
            });

        SingleThreadedAsync.Run(async () => Assert.Equal([found, reference], (await clipboard.GetAsync())!.Paths));

        Assert.DoesNotContain(uiThread, resolvedOn);
        window.Close();
    });
}
