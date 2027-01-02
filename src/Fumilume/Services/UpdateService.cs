using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using Fumilume.ViewModels;
using Fumilume.Views;
using Velopack;
using Velopack.Locators;
using Velopack.Sources;
using VelopackUpdateDialog;

namespace Fumilume.Services;

public static class UpdateService
{
    public const string CanonicalUpdateBaseUrl = "https://fumilume.kagayoi.com";

    private static TaskCompletionSource? _manualRequest;

    private static Window? _screen;

    private static bool _cleaningUp;

    public static async Task CheckAsync(Window? owner, bool manually)
    {
        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsMacOS())
        {
            return;
        }

        await CheckAsync(owner, manually, CreateManager, TimeSpan.FromSeconds(30));
    }

    private static UpdateManager CreateManager(MainWindow mainWindow)
    {
        var currentLocator = VelopackLocator.Current;
        var process = new SessionSavingUpdateProcess(
            currentLocator.Process,
            mainWindow.PrepareForUpdateRestartAsync,
            mainWindow.AbandonUpdateRestart,
            mainWindow.KeepUnopenedFilesForRestart);
        var locator = VelopackLocator.CreateDefaultForPlatform(process, currentLocator.Log);
        return new UpdateManager(new SimpleWebSource(CanonicalUpdateBaseUrl),
            new UpdateOptions { ExplicitChannel = OperatingSystem.IsMacOS() ? "osx-arm64" : null }, locator);
    }

    internal static async Task CheckAsync(
        Window? owner, bool manually, Func<MainWindow, UpdateManager> createManager, TimeSpan limit)
    {
        if (_manualRequest is { } running)
        {
            if (manually && _screen?.IsVisible != true)
            {
                running.TrySetResult();
                if (_cleaningUp)
                {
                    Announce(owner);
                }
            }

            return;
        }

        _manualRequest = new TaskCompletionSource();
        if (manually)
        {
            _manualRequest.SetResult();
        }

        try
        {
            await RunCheckAsync(owner, createManager, limit);
            while (_manualRequest.Task.IsCompleted && owner is MainWindow { IsVisible: true } window)
            {
                if (window.IsClosingInProgress || !EditorDialogService.AreDialogsIdle(window))
                {
                    await Task.Delay(50);
                    continue;
                }

                await RunCheckAsync(owner, createManager, limit);
            }
        }
        finally
        {
            _manualRequest = null;
            _screen = null;
            _cleaningUp = false;
        }
    }

    private static void Announce(Window? owner)
    {
        if (owner?.DataContext is MainWindowViewModel viewModel)
        {
            viewModel.StatusMessage = FumilumeUpdateDialogStrings.Instance.CheckingMessage;
        }
    }

    private static void Withdraw(Window owner)
    {
        if (owner.DataContext is MainWindowViewModel viewModel
            && viewModel.StatusMessage == FumilumeUpdateDialogStrings.Instance.CheckingMessage)
        {
            viewModel.StatusMessage = string.Empty;
        }
    }

    private static async Task RunCheckAsync(Window? owner, Func<MainWindow, UpdateManager> createManager, TimeSpan limit)
    {
        var manually = _manualRequest!.Task.IsCompleted;
        try
        {
            if (owner is not MainWindow mainWindow)
            {
                throw new InvalidOperationException("更新を適用するには作業中のウィンドウが必要です。");
            }

            var manager = createManager(mainWindow);
            var options = CreateOptions(owner);
            options.ErrorOccurred += LogUpdateError;
            options.ErrorOccurred += _ => Dispatcher.UIThread.Post(mainWindow.AbandonUpdateRestart);
            await ShowWhenFoundAsync(mainWindow, new UpdateDialogViewModel(manager, options), manually, limit);
        }
        catch (OperationCanceledException) when (!manually)
        {
        }
        catch (Exception ex)
        {
            LogUpdateError(ex);
            if (owner is not null)
            {
                Withdraw(owner);
            }

            if (manually && owner is not null)
            {
                _manualRequest = new TaskCompletionSource();
                await new EditorDialogService(owner).ShowErrorAsync(
                    "更新の確認",
                    $"更新を確認できませんでした。\n{ex.Message}");
            }
        }
    }

    private static async Task ShowWhenFoundAsync(
        MainWindow owner, UpdateDialogViewModel viewModel, bool manually, TimeSpan limit)
    {
        using var checking = new CancellationTokenSource();
        var check = Task.CompletedTask;
        try
        {
            var manualRequest = _manualRequest!.Task;
            if (!manually)
            {
                check = viewModel.CheckAsync(manualCheck: false, checking.Token);
                using var expiry = new CancellationTokenSource();
                var first = await Task.WhenAny(check, manualRequest, Task.Delay(limit, expiry.Token));
                await expiry.CancelAsync();
                if (!manualRequest.IsCompleted)
                {
                    if (first != check)
                    {
                        return;
                    }

                    await check;
                    if (viewModel.State != UpdateState.Available)
                    {
                        return;
                    }

                    while (!manualRequest.IsCompleted
                        && owner.IsVisible
                        && (owner.IsClosingInProgress || !EditorDialogService.AreDialogsIdle(owner)))
                    {
                        await Task.WhenAny(manualRequest, Task.Delay(50));
                    }
                }
                else if (check.IsCompleted && !check.IsCompletedSuccessfully)
                {
                    return;
                }
            }

            if (!owner.IsVisible)
            {
                return;
            }

            var window = new UpdateDialogWindow(viewModel);
            var closed = window.ShowDialog(owner);
            _screen = window;
            _manualRequest = new TaskCompletionSource();
            Withdraw(owner);
            if (manually)
            {
                check = viewModel.CheckAsync(manualCheck: true, checking.Token);
            }

            await closed;
        }
        finally
        {
            _cleaningUp = true;
            viewModel.Dispose();
            await checking.CancelAsync();
            await check.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ContinueOnCapturedContext);
            await viewModel.WaitForDownloadCompletionAsync();
            _cleaningUp = false;
        }
    }

    private static UpdateDialogOptions CreateOptions(Window? owner)
    {
        IBrush? accentBrush = null;
        if (owner?.TryFindResource("AccentBrush", out var resource) == true)
        {
            accentBrush = resource as IBrush;
        }

        return new UpdateDialogOptions
        {
            Strings = FumilumeUpdateDialogStrings.Instance,
            ChromeMode = WindowChromeMode.Custom,
            ResizeMode = WindowResizeMode.Fixed,
            AccentBrush = accentBrush,
            AllowIgnoreVersion = false,
            SuppressUpToDateOnAutoCheck = true,
        };
    }

    private static void LogUpdateError(Exception exception)
        => AppLogger.For("Fumilume.UpdateService").Error("Fumilume の更新確認に失敗しました。", exception);

    internal sealed class SessionSavingUpdateProcess(
        IProcessImpl process,
        Func<Task<bool>> prepareRestart,
        Action? abandonRestart = null,
        Action? beforeExit = null) : IProcessImpl
    {
        private bool _prepared;

        public string GetCurrentProcessPath() => process.GetCurrentProcessPath();

        public uint GetCurrentProcessId() => process.GetCurrentProcessId();

        public void StartProcess(string exePath, IEnumerable<string> args, string workDir, bool showWindow)
        {
            var arguments = args.ToArray();
            if (arguments.Contains("apply", StringComparer.Ordinal))
            {
                _prepared = false;
                if (Dispatcher.UIThread.CheckAccess())
                {
                    throw new InvalidOperationException("更新の適用は UI スレッドから実行できません。");
                }

                if (!Dispatcher.UIThread.InvokeAsync(prepareRestart).GetAwaiter().GetResult())
                {
                    throw new InvalidOperationException("保存が完了しなかったため、更新の適用を中止しました。");
                }

                try
                {
                    process.StartProcess(exePath, arguments, workDir, showWindow);
                }
                catch
                {
                    if (abandonRestart is not null)
                    {
                        Dispatcher.UIThread.Invoke(abandonRestart);
                    }

                    throw;
                }

                _prepared = true;
                return;
            }

            process.StartProcess(exePath, arguments, workDir, showWindow);
        }

        public void Exit(int exitCode)
        {
            if (!_prepared)
            {
                throw new InvalidOperationException("保存前に更新のため終了することはできません。");
            }

            try
            {
                if (beforeExit is not null)
                {
                    Dispatcher.UIThread.Invoke(beforeExit);
                }

                process.Exit(exitCode);
            }
            finally
            {
                if (abandonRestart is not null)
                {
                    Dispatcher.UIThread.Invoke(abandonRestart);
                }
            }
        }
    }

    private sealed class FumilumeUpdateDialogStrings : IUpdateDialogStrings
    {
        public static readonly FumilumeUpdateDialogStrings Instance = new();

        public string Title => "Fumilume の更新";

        public string AvailableHeader => "新しいバージョンがあります";

        public string DownloadAndInstall => "更新して再起動";

        public string IgnoreThisVersion => "このバージョンを無視";

        public string UpToDateMessage => "Fumilume は最新です。";

        public string ErrorHeader => "更新を確認できませんでした";

        public string Close => "閉じる";

        public string CheckingMessage => "更新を確認しています…";
    }
}
