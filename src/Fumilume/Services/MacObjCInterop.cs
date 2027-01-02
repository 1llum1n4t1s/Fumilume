using System.Runtime.InteropServices;

namespace Fumilume.Services;

internal static partial class MacObjCInterop
{
    private const string ObjC = "/usr/lib/libobjc.A.dylib";
    private const string LibSystem = "/usr/lib/libSystem.B.dylib";
    private const string Foundation = "/System/Library/Frameworks/Foundation.framework/Foundation";
    private const string AppKit = "/System/Library/Frameworks/AppKit.framework/AppKit";
    private const int RtldLazy = 1;

    public static string? TryMoveToTrash(string path)
    {
        var pool = objc_autoreleasePoolPush();
        try
        {
            if (dlopen(Foundation, RtldLazy) == 0)
            {
                return "Foundation を読み込めませんでした。";
            }

            var fileManager = MsgSend(GetClass("NSFileManager"), Sel("defaultManager"));
            var url = MakeFileUrl(path);
            if (fileManager == 0 || url == 0)
            {
                return "ごみ箱への移動を準備できませんでした。";
            }

            var ok = MsgSendTrash(fileManager, Sel("trashItemAtURL:resultingItemURL:error:"), url, 0, out var error);
            return ok != 0 ? null : DescribeError(error);
        }
        finally
        {
            objc_autoreleasePoolPop(pool);
        }
    }

    public static long PasteboardChangeCount()
    {
        var pool = objc_autoreleasePoolPush();
        try
        {
            if (dlopen(AppKit, RtldLazy) == 0)
            {
                return 0;
            }

            var pasteboard = MsgSend(GetClass("NSPasteboard"), Sel("generalPasteboard"));
            return pasteboard == 0 ? 0 : MsgSend(pasteboard, Sel("changeCount"));
        }
        finally
        {
            objc_autoreleasePoolPop(pool);
        }
    }

    public static IReadOnlyList<string>? PasteboardFileUrls()
    {
        var pool = objc_autoreleasePoolPush();
        try
        {
            if (dlopen(AppKit, RtldLazy) == 0)
            {
                return null;
            }

            var pasteboard = MsgSend(GetClass("NSPasteboard"), Sel("generalPasteboard"));
            var items = pasteboard == 0 ? 0 : MsgSend(pasteboard, Sel("pasteboardItems"));
            if (items == 0)
            {
                return null;
            }

            var type = MakeString("public.file-url");
            var count = MsgSend(items, Sel("count"));
            var urls = new List<string>();
            for (nint index = 0; index < count; index++)
            {
                var item = MsgSend(items, Sel("objectAtIndex:"), index);
                var text = item == 0 ? 0 : MsgSend(item, Sel("stringForType:"), type);
                if (ReadString(text) is { } url)
                {
                    urls.Add(url);
                }
            }

            return urls;
        }
        finally
        {
            objc_autoreleasePoolPop(pool);
        }
    }

    public static string? ResolveFileUrl(string value)
    {
        var pool = objc_autoreleasePoolPush();
        try
        {
            if (dlopen(Foundation, RtldLazy) == 0)
            {
                return null;
            }

            var url = MsgSend(GetClass("NSURL"), Sel("URLWithString:"), MakeString(value));
            var fileUrl = url == 0 ? 0 : MsgSend(url, Sel("filePathURL"));
            var path = fileUrl == 0 ? 0 : MsgSend(fileUrl, Sel("path"));
            return ReadString(path);
        }
        finally
        {
            objc_autoreleasePoolPop(pool);
        }
    }

    private static string? ReadString(nint text)
    {
        var utf8 = text == 0 ? 0 : MsgSend(text, Sel("UTF8String"));
        return utf8 != 0 && Marshal.PtrToStringUTF8(utf8) is { Length: > 0 } value ? value : null;
    }

    private static nint MakeString(string value)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(value + '\0');
        unsafe
        {
            fixed (byte* p = bytes)
            {
                return MsgSend(GetClass("NSString"), Sel("stringWithUTF8String:"), (nint)p);
            }
        }
    }

    private static nint MakeFileUrl(string path)
    {
        var text = MakeString(path);
        return text == 0 ? 0 : MsgSend(GetClass("NSURL"), Sel("fileURLWithPath:"), text);
    }

    private static string DescribeError(nint error)
    {
        if (error != 0)
        {
            var description = MsgSend(error, Sel("localizedDescription"));
            if (description != 0)
            {
                var utf8 = MsgSend(description, Sel("UTF8String"));
                if (utf8 != 0 && Marshal.PtrToStringUTF8(utf8) is { Length: > 0 } text)
                {
                    return text;
                }
            }
        }

        return "ごみ箱へ移せませんでした。";
    }

    private static nint Sel(string name) => sel_registerName(name);

    private static nint GetClass(string name) => objc_getClass(name);

    [LibraryImport(ObjC, StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint objc_getClass(string name);

    [LibraryImport(ObjC, StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint sel_registerName(string name);

    [LibraryImport(ObjC)]
    private static partial nint objc_autoreleasePoolPush();

    [LibraryImport(ObjC)]
    private static partial void objc_autoreleasePoolPop(nint pool);

    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    private static partial nint MsgSend(nint receiver, nint selector);

    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    private static partial nint MsgSend(nint receiver, nint selector, nint arg);

    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    private static partial byte MsgSendTrash(nint receiver, nint selector, nint url, nint resultingUrl, out nint error);

    [LibraryImport(LibSystem, StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint dlopen(string path, int mode);
}
