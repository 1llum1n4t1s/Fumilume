using Avalonia;
using Fumilume.Services;
using Velopack;

namespace Fumilume;

internal static class Program
{
    private static int _shutdownCompleted;
    public static string[] StartupArgs { get; private set; } = [];

    internal static SingleInstanceCoordinator? SingleInstance { get; private set; }

    [STAThread]
    public static void Main(string[] args)
    {
        AppLogger.Initialize();
        var log = AppLogger.For("Fumilume.Program");
        AppDomain.CurrentDomain.UnhandledException += (_, eventArgs) =>
            log.Fatal("未処理の例外でアプリを終了します。", eventArgs.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, eventArgs) =>
        {
            log.Error("監視されていない Task 例外を検出しました。", eventArgs.Exception);
            eventArgs.SetObserved();
        };

        try
        {
            StartupArgs = args;
            log.InfoFormat("Fumilume を起動します。引数: {0} 件", args.Length);
            var velopack = VelopackApp.Build().SetAutoApplyOnStartup(false);
#if WINDOWS
            velopack
                .OnAfterInstallFastCallback(_ => FileAssociationService.RefreshAssociatedFileTypes())
                .OnAfterUpdateFastCallback(_ => FileAssociationService.RefreshAssociatedFileTypes())
                .OnBeforeUninstallFastCallback(_ => CleanupBeforeUninstall());
#endif
            velopack.Run();

            using var singleInstance = SingleInstanceCoordinator.Create();
            if (!singleInstance.IsPrimary)
            {
                ForwardArgumentsOrReport(singleInstance, args);
                return;
            }

            SingleInstance = singleInstance;
            BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        }
        catch (Exception ex)
        {
            log.Fatal("Fumilume の実行に失敗しました。", ex);
            throw;
        }
        finally
        {
            CompleteShutdown();
        }
    }

    internal static void CompleteShutdown()
    {
        if (Interlocked.Exchange(ref _shutdownCompleted, 1) != 0)
        {
            return;
        }

        SingleInstance = null;
        if (AppLogger.IsInitialized)
        {
            AppLogger.For("Fumilume.Program").Info("Fumilume を終了します。");
            AppLogger.Shutdown();
        }
    }

    internal static void CleanupBeforeUninstall(Func<bool>? disassociateAllFileTypes = null)
        => _ = (disassociateAllFileTypes ?? FileAssociationService.DisassociateAllFileTypes)();

    internal static string[] NormalizeForwardedArguments(IEnumerable<string> arguments)
        => arguments.Select(argument =>
        {
            try
            {
                return FileNameRules.Resolve(argument).FullPath;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                return argument;
            }
        }).ToArray();

    internal static void ForwardArgumentsOrReport(
        SingleInstanceCoordinator singleInstance,
        IEnumerable<string> arguments,
        Action<string>? reportFailure = null,
        int connectionTimeoutMilliseconds = 3000)
    {
        var forwarded = singleInstance.ForwardArgumentsAsync(
                NormalizeForwardedArguments(arguments),
                connectionTimeoutMilliseconds: connectionTimeoutMilliseconds)
            .GetAwaiter()
            .GetResult();
        if (forwarded)
        {
            return;
        }

        const string message = "既に起動している Fumilume へファイルを渡せませんでした。"
            + "少し待ってから、もう一度ファイルを開いてください。"
            + "起動中の Fumilume と権限が違う（片方だけ管理者として起動している）ことが原因の場合もあります。";
        (reportFailure ?? StartupErrorReporter.Show)(message);
    }

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .ConfigureFonts(fontManager =>
                fontManager.AddFontCollection(new FumilumeFontCollection()));
}
