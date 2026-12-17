using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Fumilume.Views;

/// <summary>Windows は透過効果 OFF やリモートデスクトップでもアクリルを適用済みと報告するため、OS 側の状態を別に確かめる。</summary>
internal static partial class AcrylicAvailability
{
    private const int SmRemoteSession = 0x1000;

    public static bool IsBlockedByOs()
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        if (GetSystemMetrics(SmRemoteSession) != 0)
        {
            return true;
        }

        try
        {
            return Registry.GetValue(
                @"HKEY_CURRENT_USER\SOFTWARE\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                "EnableTransparency",
                1) is int enabled && enabled == 0;
        }
        catch (Exception exception) when (exception is System.Security.SecurityException or IOException)
        {
            // 読めない場合はアクリルを維持する。
            return false;
        }
    }

    [LibraryImport("user32.dll")]
    private static partial int GetSystemMetrics(int nIndex);
}
