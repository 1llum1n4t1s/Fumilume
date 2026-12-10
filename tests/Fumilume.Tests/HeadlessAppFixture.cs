using System.Collections.Concurrent;
using Avalonia;
using Avalonia.Headless;
using Fumilume.Services;

namespace Fumilume.Tests;

/// <summary>
/// Avalonia のコントロールツリーをプロセス内で動かすための UI スレッド。
///
/// Avalonia 公式の <c>HeadlessUnitTestSession</c> はこの環境（Avalonia 12.1.1 / net10 / xunit.v3）で
/// 生成時に戻ってこないため使わない。代わりに専用スレッドを 1 本立てて、そこで
/// <see cref="AppBuilder.SetupWithoutStarting"/> を済ませ、テストの処理を同じスレッドへ送る。
/// Dispatcher はセットアップしたスレッドに紐づくので、UI 操作はすべてここを通す必要がある。
/// </summary>
public sealed class HeadlessAppFixture : IDisposable
{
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

    // 実描画での入力検証とスクリーンショットは専用プロセスで実行する。
    public static bool UsesSkia { get; } = Environment.GetEnvironmentVariable("FUMILUME_E2E_RENDER") == "1";

    /// <summary>UI スレッドで処理を実行し、終わるまで待つ。例外は呼び出し側へそのまま投げ直す。</summary>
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

        done.Wait();
        if (failure is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        }
    }

    public void Dispose() => _queue.CompleteAdding();
}

/// <summary>タブ列の動きはテストでは既定で止める。確かめるテストだけが手動の時計で有効にする。</summary>
internal static class TabMotionDefaults
{
    [System.Runtime.CompilerServices.ModuleInitializer]
    internal static void Disable() => Fumilume.Views.TabStripMotion.DefaultEnabled = false;
}

/// <summary>UI スレッドは 1 本しか無いので、使うテストは同じコレクションへ入れて直列化する。</summary>
[CollectionDefinition(HeadlessAppCollection.Name)]
public sealed class HeadlessAppCollection : ICollectionFixture<HeadlessAppFixture>
{
    public const string Name = "avalonia-headless";
}

/// <summary>
/// テストプロセス全体の既定の置き場。個別に <see cref="TemporaryStorage"/> を使わないテストや、
/// 隔離を外したあとに遅れて走る保存（ウィンドウを閉じたときの位置保存など）が、
/// 実ユーザーの settings.json（「起動時に更新を確認する」など）を上書きしないための安全網。
/// </summary>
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
                // 終了時の後始末の失敗は無視する。
            }
        };
    }
}

/// <summary>設定の読み書きを一時ディレクトリへ隔離する。実ユーザーの settings.json を壊さないため。</summary>
public sealed class TemporaryStorage : IDisposable
{
    public TemporaryStorage()
    {
        Path = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(),
            $"fumilume-tests-{Guid.NewGuid():N}");
        System.IO.Directory.CreateDirectory(Path);
        AppStoragePaths.OverrideDirectory(Path);
    }

    /// <summary>この隔離中に使われる設定の置き場。</summary>
    public string Path { get; }

    public void Dispose()
    {
        // null（実ユーザーの置き場）へ戻さず、プロセス既定の隔離先へ戻す。
        AppStoragePaths.OverrideDirectory(DefaultTestStorage.Path);
        try
        {
            System.IO.Directory.Delete(Path, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 後始末の失敗はテスト結果に影響させない。
        }
    }
}
