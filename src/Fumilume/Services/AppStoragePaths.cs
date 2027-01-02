namespace Fumilume.Services;

public static class AppStoragePaths
{
    private static string? _overrideDirectory;

    public static string Directory => _overrideDirectory ?? (OperatingSystem.IsMacOS()
        ? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "Library", "Application Support", "Fumilume")
        : Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Fumilume"));

    internal static void OverrideDirectory(string? directory) => _overrideDirectory = directory;
}
