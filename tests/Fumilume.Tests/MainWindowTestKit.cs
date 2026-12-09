using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.TextInput;
using Avalonia.Input.Platform;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using AvaloniaEdit.Indentation.CSharp;
using AvaloniaEdit.Search;
using Fumilume.Models;
using Fumilume.Services;
using Fumilume.ViewModels;
using Fumilume.Views;

namespace Fumilume.Tests;

/// <summary>メインウィンドウの結合テストが共有する、ウィンドウの組み立てと操作の補助。</summary>
internal static class MainWindowTestKit
{
    internal sealed class EmptyGrepService : IGrepService
    {
        public Task<GrepResult> SearchAsync(GrepQuery query, CancellationToken cancellationToken = default)
            => Task.FromResult(GrepResult.Empty);
    }

    internal static void PressKey(TextEditor editor, Key key, KeyModifiers modifiers = KeyModifiers.None)
    {
        editor.TextArea.RaiseEvent(new KeyEventArgs
        {
            RoutedEvent = InputElement.KeyDownEvent,
            Source = editor.TextArea,
            Key = key,
            KeyModifiers = modifiers,
        });
        Dispatcher.UIThread.RunJobs();
    }

    internal sealed class WindowScope : IDisposable
    {
        private readonly TemporaryStorage _storage = new();

        public WindowScope(double? width = null, double? height = null, IShellFileService? shell = null)
        {
            // 起動時の更新確認は外部通信になるためテストでは切る。
            // 右クリックメニューの検査では、実機のクリップボードやシェルに触れないよう偽のシェル操作を渡す。
            Window = new MainWindow(
                new AppSettings { CheckUpdatesOnStartup = false },
                shell ?? new FakeShellFileService(Path.Combine(Path.GetTempPath(), "unused")));
            ViewModel = (MainWindowViewModel)Window.DataContext!;
            if (width is not null)
            {
                Window.Width = width.Value;
            }

            if (height is not null)
            {
                Window.Height = height.Value;
            }

            Window.Show();
            Dispatcher.UIThread.RunJobs();
        }

        public MainWindow Window { get; }

        public string StoragePath => _storage.Path;

        public MainWindowViewModel ViewModel { get; }

        public void Dispose()
        {
            Window.Close();
            _storage.Dispose();
        }
    }

    internal static double ContrastRatio(Color first, Color second)
    {
        var lighter = Math.Max(RelativeLuminance(first), RelativeLuminance(second));
        var darker = Math.Min(RelativeLuminance(first), RelativeLuminance(second));
        return (lighter + 0.05) / (darker + 0.05);
    }

    internal static double RelativeLuminance(Color color)
        => (0.2126 * Linearize(color.R)) + (0.7152 * Linearize(color.G)) + (0.0722 * Linearize(color.B));

    internal static double Linearize(byte channel)
    {
        var value = channel / 255.0;
        return value <= 0.04045
            ? value / 12.92
            : Math.Pow((value + 0.055) / 1.055, 2.4);
    }
}
