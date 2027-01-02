using Avalonia.Controls;

namespace Fumilume.Views;

internal static class WindowBackdrop
{
    public static void SetTransparencyHint(Window window, bool useAcrylic)
        => window.TransparencyLevelHint = useAcrylic
            ? [WindowTransparencyLevel.AcrylicBlur, WindowTransparencyLevel.None]
            : [WindowTransparencyLevel.None];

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
