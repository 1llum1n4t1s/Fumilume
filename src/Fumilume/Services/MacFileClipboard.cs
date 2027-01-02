using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Platform.Storage;

namespace Fumilume.Services;

internal sealed class MacFileClipboard(
    Func<IClipboard?> getClipboard,
    Func<IStorageProvider?> getStorageProvider,
    Func<long> readChangeCount,
    Func<IReadOnlyList<string>?> readFileUrls,
    Func<string, string?> resolveFileUrl)
{
    private sealed record Marker(IReadOnlyList<string> Paths, bool IsCut, long Token, long ChangeCount);

    private Marker? _marker;
    private long _lastToken;

    public async Task<bool> SetAsync(IReadOnlyList<string> paths, bool isCut)
    {
        using var prepared = await PrepareAsync(paths, isCut);
        return await prepared.CommitAsync();
    }

    public async Task<PreparedClipboard> PrepareAsync(IReadOnlyList<string> paths, bool isCut)
    {
        var clipboard = getClipboard();
        var provider = getStorageProvider();
        if (clipboard is null || provider is null || paths.Count == 0)
        {
            return Refused();
        }

        var items = new List<IStorageItem>(paths.Count);
        try
        {
            foreach (var path in paths)
            {
                var item = await Task.Run<IStorageItem?>(async () => Directory.Exists(path)
                    ? await provider.TryGetFolderFromPathAsync(path)
                    : await provider.TryGetFileFromPathAsync(path));
                if (item is null)
                {
                    DisposeAll(items);
                    return Refused();
                }

                items.Add(item);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            AppLogger.For<MacFileClipboard>().Warn("ファイルをクリップボードへ入れられませんでした。", ex);
            DisposeAll(items);
            return Refused();
        }

        return new PreparedClipboard(() => StoreAsync(clipboard, items, paths, isCut), () => DisposeAll(items));
    }

    private static PreparedClipboard Refused() => new(() => Task.FromResult(false));

    private static void DisposeAll(List<IStorageItem> items)
        => items.ForEach(item => item.Dispose());

    private async Task<bool> StoreAsync(
        IClipboard clipboard, List<IStorageItem> items, IReadOnlyList<string> paths, bool isCut)
    {
        try
        {
            await clipboard.SetFilesAsync(items);
            _marker = new Marker(paths.ToArray(), isCut, ++_lastToken, readChangeCount());
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            AppLogger.For<MacFileClipboard>().Warn("ファイルをクリップボードへ入れられませんでした。", ex);
            return false;
        }
        finally
        {
            DisposeAll(items);
        }
    }

    public async Task<FileClipboardContent?> GetAsync()
    {
        var changeCount = readChangeCount();
        var paths = await ReadPathsAsync();
        if (paths is not { Count: > 0 })
        {
            return null;
        }

        return _marker is { } marker && marker.ChangeCount == changeCount && SamePaths(marker.Paths, paths)
            ? new FileClipboardContent(paths, marker.IsCut, marker.Token)
            : new FileClipboardContent(paths, false, 0);
    }

    public async Task<bool> HasAsync()
    {
        var clipboard = getClipboard();
        if (clipboard is null)
        {
            return false;
        }

        try
        {
            return (await clipboard.GetDataFormatsAsync()).Contains(DataFormat.File);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return false;
        }
    }

    public async Task<bool> ClearIfUnchangedAsync(long token)
    {
        var clipboard = getClipboard();
        if (clipboard is null || _marker is not { } marker || token == 0 || marker.Token != token)
        {
            return false;
        }

        var paths = await ReadPathsAsync();
        if (paths is null || !IsStillOnPasteboard(marker, paths))
        {
            return false;
        }

        try
        {
            await clipboard.ClearAsync();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return false;
        }

        _marker = null;
        return true;
    }

    private async Task<IReadOnlyList<string>?> ReadPathsAsync()
    {
        if (getClipboard() is null)
        {
            return null;
        }

        try
        {
            var urls = readFileUrls();
            return urls is null
                ? null
                : await Task.Run(() => urls.Select(url => resolveFileUrl(url) ?? url).ToArray());
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            AppLogger.For<MacFileClipboard>().Warn("クリップボードのファイルを読めませんでした。", ex);
            return null;
        }
    }

    private bool IsStillOnPasteboard(Marker marker, IReadOnlyList<string> paths)
        => marker.ChangeCount == readChangeCount() && SamePaths(marker.Paths, paths);

    private static bool SamePaths(IReadOnlyList<string> left, IReadOnlyList<string> right)
        => left.Count == right.Count
            && left.Order(StringComparer.Ordinal).SequenceEqual(right.Order(StringComparer.Ordinal), StringComparer.Ordinal);
}
