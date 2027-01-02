using System.Runtime.InteropServices;

namespace Fumilume.Services;

internal static partial class WindowsFileClipboard
{
    private const uint CfHdrop = 15;
    private const uint GmemMoveable = 0x0002;
    private const uint DropEffectCopy = 1;
    private const uint DropEffectMove = 2;
    private const int OpenClipboardAttempts = 6;
    private const int OpenClipboardRetryDelayMs = 10;
    private const string PreferredDropEffect = "Preferred DropEffect";

    public static bool HasFiles() => IsClipboardFormatAvailable(CfHdrop);

    public static long Sequence() => GetClipboardSequenceNumber();

    public static bool SetFiles(IReadOnlyList<string> paths, bool cut)
    {
        if (paths.Count == 0 || !TryOpenClipboard())
        {
            return false;
        }

        try
        {
            var hDrop = CreateHDrop(paths);
            if (hDrop == 0)
            {
                return false;
            }

            var effectFormat = RegisterClipboardFormatW(PreferredDropEffect);
            var hEffect = effectFormat == 0 ? 0 : CreateDword(cut ? DropEffectMove : DropEffectCopy);
            if (hEffect == 0 && cut)
            {
                _ = GlobalFree(hDrop);
                return false;
            }

            EmptyClipboard();
            if (SetClipboardData(CfHdrop, hDrop) == 0)
            {
                _ = GlobalFree(hDrop);
                if (hEffect != 0)
                {
                    _ = GlobalFree(hEffect);
                }

                return false;
            }

            if (hEffect != 0 && SetClipboardData(effectFormat, hEffect) == 0)
            {
                _ = GlobalFree(hEffect);
                if (cut)
                {
                    EmptyClipboard();
                    return false;
                }
            }

            return true;
        }
        finally
        {
            CloseClipboard();
        }
    }

    public static FileClipboardContent? TryGetFiles()
    {
        if (!IsClipboardFormatAvailable(CfHdrop) || !TryOpenClipboard())
        {
            return null;
        }

        try
        {
            var hDrop = GetClipboardData(CfHdrop);
            if (hDrop == 0)
            {
                return null;
            }

            var files = new List<string>();
            var count = DragQueryFileW(hDrop, 0xFFFFFFFF, 0, 0);
            for (uint i = 0; i < count; i++)
            {
                if (ReadPath(hDrop, i) is { Length: > 0 } path)
                {
                    files.Add(path);
                }
            }

            if (files.Count == 0)
            {
                return null;
            }

            return new FileClipboardContent(files, ReadIsCut(), GetClipboardSequenceNumber());
        }
        finally
        {
            CloseClipboard();
        }
    }

    public static bool ClearIfUnchanged(long sequence)
    {
        if (sequence <= 0 || !TryOpenClipboard())
        {
            return false;
        }

        try
        {
            return GetClipboardSequenceNumber() == sequence && EmptyClipboard();
        }
        finally
        {
            CloseClipboard();
        }
    }

    private static unsafe string? ReadPath(nint hDrop, uint index)
    {
        var needed = DragQueryFileW(hDrop, index, 0, 0);
        if (needed == 0)
        {
            return null;
        }

        var buffer = new char[needed + 1];
        fixed (char* p = buffer)
        {
            var length = DragQueryFileW(hDrop, index, (nint)p, (uint)buffer.Length);
            return length == 0 ? null : new string(buffer, 0, (int)Math.Min(length, needed));
        }
    }

    private static bool ReadIsCut()
    {
        var effectFormat = RegisterClipboardFormatW(PreferredDropEffect);
        var hEffect = effectFormat == 0 ? 0 : GetClipboardData(effectFormat);
        if (hEffect == 0)
        {
            return false;
        }

        var pointer = GlobalLock(hEffect);
        if (pointer == 0)
        {
            return false;
        }

        try
        {
            return (Marshal.ReadInt32(pointer) & DropEffectMove) != 0;
        }
        finally
        {
            GlobalUnlock(hEffect);
        }
    }

    private static unsafe nint CreateHDrop(IReadOnlyList<string> paths)
    {
        var joined = string.Join('\0', paths) + "\0\0";
        var bytes = 20 + joined.Length * 2;
        var handle = GlobalAlloc(GmemMoveable, (nuint)bytes);
        if (handle == 0)
        {
            return 0;
        }

        var pointer = GlobalLock(handle);
        if (pointer == 0)
        {
            _ = GlobalFree(handle);
            return 0;
        }

        Marshal.WriteInt32(pointer, 0, 20);
        Marshal.WriteInt32(pointer, 4, 0);
        Marshal.WriteInt32(pointer, 8, 0);
        Marshal.WriteInt32(pointer, 12, 0);
        Marshal.WriteInt32(pointer, 16, 1);
        fixed (char* source = joined)
        {
            Buffer.MemoryCopy(source, (void*)(pointer + 20), joined.Length * 2, joined.Length * 2);
        }

        GlobalUnlock(handle);
        return handle;
    }

    private static nint CreateDword(uint value)
    {
        var handle = GlobalAlloc(GmemMoveable, 4);
        if (handle == 0)
        {
            return 0;
        }

        var pointer = GlobalLock(handle);
        if (pointer == 0)
        {
            _ = GlobalFree(handle);
            return 0;
        }

        Marshal.WriteInt32(pointer, (int)value);
        GlobalUnlock(handle);
        return handle;
    }

    private static bool TryOpenClipboard()
    {
        for (var attempt = 0; attempt < OpenClipboardAttempts; attempt++)
        {
            if (OpenClipboard(0))
            {
                return true;
            }

            if (attempt + 1 < OpenClipboardAttempts)
            {
                Thread.Sleep(OpenClipboardRetryDelayMs);
            }
        }

        return false;
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool OpenClipboard(nint hwnd);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseClipboard();

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool EmptyClipboard();

    [LibraryImport("user32.dll")]
    private static partial uint GetClipboardSequenceNumber();

    [LibraryImport("user32.dll")]
    private static partial nint SetClipboardData(uint format, nint handle);

    [LibraryImport("user32.dll")]
    private static partial nint GetClipboardData(uint format);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsClipboardFormatAvailable(uint format);

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint RegisterClipboardFormatW(string name);

    [LibraryImport("shell32.dll")]
    private static partial uint DragQueryFileW(nint hDrop, uint index, nint buffer, uint cch);

    [LibraryImport("kernel32.dll")]
    private static partial nint GlobalAlloc(uint flags, nuint bytes);

    [LibraryImport("kernel32.dll")]
    private static partial nint GlobalFree(nint handle);

    [LibraryImport("kernel32.dll")]
    private static partial nint GlobalLock(nint handle);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GlobalUnlock(nint handle);
}
