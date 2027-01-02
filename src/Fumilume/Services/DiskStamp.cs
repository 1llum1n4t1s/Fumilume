namespace Fumilume.Services;

public readonly record struct DiskStamp(long LastWriteUtcTicks, long Length)
{
    public static string FinalTarget(string path)
    {
        try
        {
            if (OperatingSystem.IsMacOS())
            {
                return FileIdentity.RealPath(path);
            }

            return File.ResolveLinkTarget(path, returnFinalTarget: true)?.FullName ?? path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
                                       or NotSupportedException)
        {
            return path;
        }
    }

    public static DiskStamp? TryRead(string path, Func<string, string>? resolveLink = null)
    {
        try
        {
            var info = new FileInfo((resolveLink ?? FinalTarget)(path));
            return info.Exists ? new DiskStamp(info.LastWriteTimeUtc.Ticks, info.Length) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
                                       or NotSupportedException)
        {
            return null;
        }
    }

    public static DiskStamp? FromSession(long? ticks, long? length)
        => ticks is { } t && t >= 0 && t <= DateTime.MaxValue.Ticks && length is { } l && l >= 0
            ? new DiskStamp(t, l)
            : null;
}
