using Avalonia.Controls;

namespace Fumilume.Views;

/// <summary>メインウィンドウとダイアログ枠で共通の、アクリル背景の指定と 3 層（アクリル・スクリム・単色）の切り替え。</summary>
internal static class WindowBackdrop
{
    /// <summary>アクリルを使う設定なら、アクリル不可の環境で単色へ落とせる順でヒントを渡す。</summary>
    public static void SetTransparencyHint(Window window, bool useAcrylic)
        => window.TransparencyLevelHint = useAcrylic
            ? [WindowTransparencyLevel.AcrylicBlur, WindowTransparencyLevel.None]
            : [WindowTransparencyLevel.None];

    /// <summary>実際にアクリルが効いているかで、アクリル・スクリムと単色の層の表示を切り替える。</summary>
    public static void UpdateLayers(Window window, bool useAcrylic)
    {
        var acrylicActive = useAcrylic
            && window.ActualTransparencyLevel == WindowTransparencyLevel.AcrylicBlur;
        var acrylic = window.FindControl<ExperimentalAcrylicBorder>("AcrylicLayer");
        var scrim = window.FindControl<Border>("AcrylicScrim");
        var fallback = window.FindControl<Border>("FallbackLayer");
        if (acrylic is not null) acrylic.IsVisible = acrylicActive;
        if (scrim is not null) scrim.IsVisible = acrylicActive;
        if (fallback is not null) fallback.IsVisible = !acrylicActive;
    }
}
