using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Fumilume.Services;
using Fumilume.Views;

namespace Fumilume;

public sealed class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
        Resources["DefaultUiFont"] = AppFontFamilies.ResolveUiFont(AppSettingsDefaults.UiFontFamily);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var settings = SettingsService.Load();
            ThemeService.Initialize(this, settings);
            var mainWindow = new MainWindow(settings);
            desktop.MainWindow = mainWindow;
            if (OperatingSystem.IsMacOS())
            {
                desktop.Exit += (_, _) => Program.CompleteShutdown();
            }
            Program.SingleInstance?.SetArgumentsHandler(mainWindow.ReceiveForwardedArguments);

            if (OperatingSystem.IsMacOS() && this.TryGetFeature<IActivatableLifetime>() is { } lifetime)
            {
                lifetime.Activated += (_, args) =>
                {
                    if (args is not FileActivatedEventArgs fileArgs)
                    {
                        return;
                    }

                    var paths = fileArgs.Files
                        .Select(file => file.TryGetLocalPath())
                        .OfType<string>()
                        .ToArray();
                    if (paths.Length > 0)
                    {
                        mainWindow.ReceiveForwardedArguments(paths);
                    }
                };
            }
        }

        base.OnFrameworkInitializationCompleted();
    }
}
