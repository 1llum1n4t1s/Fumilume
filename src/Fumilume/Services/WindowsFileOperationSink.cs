using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace Fumilume.Services;

[GeneratedComClass]
internal sealed partial class WindowsFileOperationSink : IFileOperationProgressSink
{
    private const int SigdnDesktopAbsoluteParsing = unchecked((int)0x80028000);
    private const int SigdnFilesysPath = unchecked((int)0x80058000);

    private const int CopyEngineDontProcessChildren = 0x00270008;

    private readonly Dictionary<string, int> _itemFailures = new(StringComparer.OrdinalIgnoreCase);
    private int? _finishFailureHResult;

    public List<ShellTransfer> Renamed { get; } = [];

    public List<ShellTransfer> Moved { get; } = [];

    public List<ShellTransfer> Copied { get; } = [];

    public List<ShellTransfer> Deleted { get; } = [];

    public int? FirstFailureHResult => _itemFailures.Count > 0 ? _itemFailures.First().Value : _finishFailureHResult;

    public int PostDeleteItem(uint flags, nint item, int deleteResult, nint newlyCreated)
    {
        WithBorrowedItems(item, newlyCreated, (shellItem, created) =>
        {
            RememberItemResult(deleteResult, shellItem, created);
            if (deleteResult >= 0 && GetName(shellItem) is { Length: > 0 } original)
            {
                Deleted.Add(new ShellTransfer(original, string.Empty));
            }
        });

        return 0;
    }

    public int PostRenameItem(uint flags, nint item, string newName, int renameResult, nint newlyCreated)
    {
        WithBorrowedItems(item, newlyCreated, (shellItem, created) => RecordTransfer(Renamed, shellItem, renameResult, created, renameResult == CopyEngineDontProcessChildren));
        return 0;
    }

    public int PostMoveItem(uint flags, nint item, nint destinationFolder, string? newName, int moveResult, nint newlyCreated)
    {
        WithBorrowedItems(item, newlyCreated, (shellItem, created) => RecordTransfer(Moved, shellItem, moveResult, created, moveResult == CopyEngineDontProcessChildren));
        return 0;
    }

    public int PostCopyItem(uint flags, nint item, nint destinationFolder, string? newName, int copyResult, nint newlyCreated)
    {
        WithBorrowedItems(item, newlyCreated, (shellItem, created) => RecordTransfer(Copied, shellItem, copyResult, created, movedWhole: false));
        return 0;
    }

    private static void WithBorrowedItems(nint item, nint newlyCreated, Action<IShellItem?, IShellItem?> body)
    {
        IShellItem? shellItem = null;
        IShellItem? created = null;
        try
        {
            shellItem = item == 0 ? null : WindowsComRelease.WrapBorrowed<IShellItem>(item);
            created = newlyCreated == 0 ? null : WindowsComRelease.WrapBorrowed<IShellItem>(newlyCreated);
            body(shellItem, created);
        }
        finally
        {
            WindowsComRelease.Release(created);
            WindowsComRelease.Release(shellItem);
        }
    }

    private void RecordTransfer(List<ShellTransfer> target, IShellItem? item, int result, IShellItem? newlyCreated, bool movedWhole)
    {
        RememberItemResult(result, item, newlyCreated);
        var source = GetName(item);
        if (result < 0
            || newlyCreated is null
            || source.Length == 0
            || GetName(newlyCreated, SigdnFilesysPath) is not { Length: > 0 } destination)
        {
            return;
        }

        target.Add(new ShellTransfer(source, destination, movedWhole));
    }

    private void RememberItemResult(int result, IShellItem? item, IShellItem? newlyCreated)
    {
        var path = GetName(item);
        if (result < 0)
        {
            if (path.Length == 0)
            {
                _itemFailures.TryAdd(path, result);
            }
            else
            {
                _itemFailures[path] = result;
            }
        }
        else if (path.Length > 0 && (result == 0 || newlyCreated is not null))
        {
            _itemFailures.Remove(path);
        }
    }

    private static string GetName(IShellItem? item)
    {
        var path = GetName(item, SigdnFilesysPath);
        return path.Length > 0 ? path : GetName(item, SigdnDesktopAbsoluteParsing);
    }

    private static string GetName(IShellItem? item, int kind)
    {
        if (item is null || item.GetDisplayName(kind, out var pointer) < 0 || pointer == 0)
        {
            return string.Empty;
        }

        try
        {
            return Marshal.PtrToStringUni(pointer) ?? string.Empty;
        }
        finally
        {
            Marshal.FreeCoTaskMem(pointer);
        }
    }

    public int FinishOperations(int result)
    {
        _finishFailureHResult = result < 0 ? result : null;
        return 0;
    }

    public int StartOperations() => 0;

    public int PreRenameItem(uint flags, nint item, string newName) => 0;

    public int PreMoveItem(uint flags, nint item, nint destinationFolder, string? newName) => 0;

    public int PreCopyItem(uint flags, nint item, nint destinationFolder, string? newName) => 0;

    public int PreDeleteItem(uint flags, nint item) => 0;

    public int PreNewItem(uint flags, nint destinationFolder, string? newName) => 0;

    public int PostNewItem(uint flags, nint destinationFolder, string? newName, string? templateName, uint fileAttributes, int newResult, nint newItem) => 0;

    public int UpdateProgress(uint workTotal, uint workSoFar) => 0;

    public int ResetTimer() => 0;

    public int PauseTimer() => 0;

    public int ResumeTimer() => 0;
}

[GeneratedComInterface(StringMarshalling = StringMarshalling.Utf16)]
[Guid("04b0f1a7-9490-44bc-96e1-4296a31252e2")]
internal partial interface IFileOperationProgressSink
{
    [PreserveSig]
    int StartOperations();

    [PreserveSig]
    int FinishOperations(int result);

    [PreserveSig]
    int PreRenameItem(uint flags, nint item, string newName);

    [PreserveSig]
    int PostRenameItem(uint flags, nint item, string newName, int renameResult, nint newlyCreated);

    [PreserveSig]
    int PreMoveItem(uint flags, nint item, nint destinationFolder, string? newName);

    [PreserveSig]
    int PostMoveItem(uint flags, nint item, nint destinationFolder, string? newName, int moveResult, nint newlyCreated);

    [PreserveSig]
    int PreCopyItem(uint flags, nint item, nint destinationFolder, string? newName);

    [PreserveSig]
    int PostCopyItem(uint flags, nint item, nint destinationFolder, string? newName, int copyResult, nint newlyCreated);

    [PreserveSig]
    int PreDeleteItem(uint flags, nint item);

    [PreserveSig]
    int PostDeleteItem(uint flags, nint item, int deleteResult, nint newlyCreated);

    [PreserveSig]
    int PreNewItem(uint flags, nint destinationFolder, string? newName);

    [PreserveSig]
    int PostNewItem(uint flags, nint destinationFolder, string? newName, string? templateName, uint fileAttributes, int newResult, nint newItem);

    [PreserveSig]
    int UpdateProgress(uint workTotal, uint workSoFar);

    [PreserveSig]
    int ResetTimer();

    [PreserveSig]
    int PauseTimer();

    [PreserveSig]
    int ResumeTimer();
}
