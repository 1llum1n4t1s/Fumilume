using System.Runtime.InteropServices;
using Fumilume.Services;

namespace Fumilume.Tests;

public sealed class WindowsFileOperationSinkTests
{
    [Fact]
    public void ARenameThatTurnedIntoAMergeIsNotWholeAndCarriesItsChildren()
    {
        using var storage = new TemporaryStorage();
        var folder = Directory.CreateDirectory(Path.Combine(storage.Path, "from")).FullName;
        var merged = Directory.CreateDirectory(Path.Combine(storage.Path, "to")).FullName;
        var child = Path.Combine(folder, "a.txt");
        var arrived = Path.Combine(merged, "a.txt");
        File.WriteAllText(child, "a");
        File.WriteAllText(arrived, "a");
        var sink = new WindowsFileOperationSink();

        With(folder, merged, (item, created) => sink.PostRenameItem(0, item, "to", 0x00270006, created));
        With(child, arrived, (item, created) => sink.PostMoveItem(0, item, 0, null, 0x00270008, created));
        var completed = WindowsShellFileService.RenameCompleted(
            sink, ShellOperationOutcome.Success, new ShellTransfer(folder, merged, MovedWhole: true));

        Assert.Equal([new ShellTransfer(folder, merged), new ShellTransfer(child, arrived, MovedWhole: true)], completed);
    }

    private static void With(string source, string destination, Action<nint, nint> notify)
    {
        var interfaceId = new Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe");
        SHCreateItemFromParsingName(source, 0, in interfaceId, out var item);
        SHCreateItemFromParsingName(destination, 0, in interfaceId, out var created);
        try
        {
            notify(item, created);
        }
        finally
        {
            Marshal.Release(created);
            Marshal.Release(item);
        }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    private static extern void SHCreateItemFromParsingName(
        string path, nint bindContext, in Guid interfaceId, out nint shellItem);
}
