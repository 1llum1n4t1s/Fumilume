using System.Text;

namespace Fumilume.Services;

internal static class AtomicFile
{
    public static void WriteAllText(string path, string text, string? backupPath = null)
        => WriteAllBytes(path, new UTF8Encoding(false).GetBytes(text), backupPath);

    public static void WriteAllBytes(string path, byte[] bytes, string? backupPath)
    {
        var full = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(full)
            ?? throw new IOException($"書き込み先のディレクトリを特定できません: {path}");
        System.IO.Directory.CreateDirectory(directory);

        var temporary = Path.Combine(directory, $".fumilume-{Guid.NewGuid():N}.tmp");
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes, 0, bytes.Length);
                stream.Flush(flushToDisk: true);
            }

            Replace(temporary, full, backupPath);
        }
        finally
        {
            try
            {
                File.Delete(temporary);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    private static void Replace(string temporary, string destination, string? backupPath)
    {
        if (!File.Exists(destination))
        {
            File.Move(temporary, destination);
            return;
        }

        try
        {
            File.Replace(temporary, destination, backupPath, ignoreMetadataErrors: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            if (backupPath is not null)
            {
                try
                {
                    File.Copy(destination, backupPath, overwrite: true);
                }
                catch (Exception backupEx) when (backupEx is IOException or UnauthorizedAccessException)
                {
                }
            }

            File.Move(temporary, destination, overwrite: true);
        }
    }
}
