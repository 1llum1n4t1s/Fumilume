using Avalonia.Media;
using Avalonia.Media.Fonts;

namespace Fumilume.Services;

public sealed class FumilumeFontCollection : EmbeddedFontCollection
{
    public FumilumeFontCollection()
        : base(
            new Uri("fonts:Fumilume", UriKind.Absolute),
            new Uri("avares://Fumilume/Assets/Fonts", UriKind.Absolute))
    {
    }
}

public static class AppFontFamilies
{
    public const string IbmPlexSansJpName = "IBM Plex Sans JP";
    public const string UdevGothicJpDocName = "UDEV Gothic JPDOC";

    public static string SystemJapaneseUiName { get; } = OperatingSystem.IsMacOS() ? "Hiragino Sans" : "Yu Gothic UI";

    public const string IbmPlexSansJpUri = "fonts:Fumilume#IBM Plex Sans JP";
    public const string UdevGothicJpDocUri = "fonts:Fumilume#UDEV Gothic JPDOC";

    public static FontFamily BundledUiFont { get; } = new(IbmPlexSansJpUri);

    public static FontFamily BundledEditorFont { get; } = new(UdevGothicJpDocUri);

    public static FontFamily ResolveUiFont(string? family)
        => new(string.Equals(family, IbmPlexSansJpName, StringComparison.OrdinalIgnoreCase)
            ? IbmPlexSansJpUri
            : family?.Trim() is { Length: > 0 } value
                ? value
                : SystemJapaneseUiName);

    public static string ResolveEditorFont(string family)
        => string.Equals(family, UdevGothicJpDocName, StringComparison.OrdinalIgnoreCase)
            ? UdevGothicJpDocUri
            : family;
}
