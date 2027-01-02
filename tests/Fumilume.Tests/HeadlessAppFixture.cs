using System.Collections.Concurrent;
using Avalonia;
using Avalonia.Headless;
using Fumilume.Services;

namespace Fumilume.Tests;

public sealed class HeadlessAppFixture : IDisposable
{
    private static readonly TimeSpan RunTimeout = TimeSpan.FromMinutes(2);

    private readonly BlockingCollection<Action> _queue = new();
    private readonly Thread _thread;

    public HeadlessAppFixture()
    {
        var ready = new ManualResetEventSlim();
        Exception? setupFailure = null;

        _thread = new Thread(() =>
        {
            try
            {
                var builder = AppBuilder.Configure<App>()
                    .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = !UsesSkia });
                if (UsesSkia)
                {
                    builder.UseSkia();
                }
                builder.ConfigureFonts(fontManager =>
                    fontManager.AddFontCollection(new FumilumeFontCollection()))
                    .SetupWithoutStarting();
            }
            catch (Exception ex)
            {
                setupFailure = ex;
            }
            finally
            {
                ready.Set();
            }

            foreach (var action in _queue.GetConsumingEnumerable())
            {
                action();
            }
        })
        {
            IsBackground = true,
            Name = "avalonia-headless",
        };

        if (OperatingSystem.IsWindows())
        {
            _thread.SetApartmentState(ApartmentState.STA);
        }

        _thread.Start();
        ready.Wait();

        if (setupFailure is not null)
        {
            throw new InvalidOperationException("ヘッドレス Avalonia を初期化できませんでした。", setupFailure);
        }
    }

    public static bool UsesSkia { get; } = Environment.GetEnvironmentVariable("FUMILUME_E2E_RENDER") == "1";

    public void Run(Action action)
    {
        Exception? failure = null;
        var done = new ManualResetEventSlim();

        _queue.Add(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
            finally
            {
                done.Set();
            }
        });

        if (!done.Wait(RunTimeout))
        {
            throw new TimeoutException($"ヘッドレス UI スレッドの処理が{RunTimeout.TotalMinutes}分以内に終わりませんでした。");
        }

        if (failure is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        }
    }

    public void Dispose() => _queue.CompleteAdding();
}

internal static class TabMotionDefaults
{
    [System.Runtime.CompilerServices.ModuleInitializer]
    internal static void Disable() => Fumilume.Views.TabStripMotion.DefaultEnabled = false;
}

[CollectionDefinition(HeadlessAppCollection.Name)]
public sealed class HeadlessAppCollection : ICollectionFixture<HeadlessAppFixture>
{
    public const string Name = "avalonia-headless";
}

internal static class DefaultTestStorage
{
    internal static string Path { get; } = System.IO.Path.Combine(
        System.IO.Path.GetTempPath(),
        $"fumilume-tests-default-{Guid.NewGuid():N}");

    [System.Runtime.CompilerServices.ModuleInitializer]
    internal static void Isolate()
    {
        System.IO.Directory.CreateDirectory(Path);
        AppStoragePaths.OverrideDirectory(Path);
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            try
            {
                System.IO.Directory.Delete(Path, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        };
    }
}

public sealed class TemporaryStorage : IDisposable
{
    private readonly string _previous = AppStoragePaths.Directory;

    public TemporaryStorage()
    {
        Path = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(),
            $"fumilume-tests-{Guid.NewGuid():N}");
        System.IO.Directory.CreateDirectory(Path);
        AppStoragePaths.OverrideDirectory(Path);
    }

    public string Path { get; }

    public void Dispose()
    {
        AppStoragePaths.OverrideDirectory(
            System.IO.Directory.Exists(_previous) ? _previous : DefaultTestStorage.Path);
        try
        {
            System.IO.Directory.Delete(Path, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
