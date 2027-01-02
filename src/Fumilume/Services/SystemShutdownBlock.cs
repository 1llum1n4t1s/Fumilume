using System.Runtime.InteropServices;

namespace Fumilume.Services;

internal static partial class SystemShutdownBlock
{
    private const string Reason = "保存していない内容があります。Fumilume の確認に答えてください。";

    public static void Set(IntPtr window, bool blocked)
    {
        if (!OperatingSystem.IsWindows() || window == IntPtr.Zero)
        {
            return;
        }

        var succeeded = blocked
            ? ShutdownBlockReasonCreate(window, Reason)
            : ShutdownBlockReasonDestroy(window);
        if (!succeeded)
        {
            AppLogger.For("Fumilume.SystemShutdownBlock").Warn(
                $"システム終了を妨げる理由を更新できませんでした（{Marshal.GetLastPInvokeError()}）。");
        }
    }

    [LibraryImport("user32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ShutdownBlockReasonCreate(IntPtr window, string reason);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ShutdownBlockReasonDestroy(IntPtr window);
}
