using System.Diagnostics;
using System.Text.Json;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Fumilume.Services;
using Fumilume.ViewModels;
using Fumilume.Views;

namespace Fumilume.Tests;

/// <summary>
/// 実ウィンドウでだけ確かめられること。フォルダー更新後も TreeView が選択を保つこと、
/// 設定のスライダーが画面読み上げ用の名前を持つこと。更新のノード差分そのものは FolderRefreshMergeTests が持つ。
/// </summary>
[Collection(HeadlessAppCollection.Name)]
public sealed class ReviewExplorerSettingsE2ETests(HeadlessAppFixture fixture)
{
    private const int FileCount = 8;

    [Fact]
    public void TheTreeViewKeepsItsSelectionWhileTheFolderIsRefreshed() => fixture.Run(() =>
    {
        using var storage = new TemporaryStorage();
        var folder = Directory.CreateDirectory(Path.Combine(storage.Path, "workspace")).FullName;
        for (var index = 0; index < FileCount; index++)
            File.WriteAllText(Path.Combine(folder, $"file-{index:D4}.txt"), $"本文{index}");
        var window = new MainWindow(new AppSettings { CheckUpdatesOnStartup = false, RestoreSession = true });
        var viewModel = (MainWindowViewModel)window.DataContext!;
        window.Show();
        try
        {
            Complete(viewModel.OpenFolderPathAsync(folder));
            var selected = viewModel.FolderRoots.Single().Children[FileCount / 2];
            Complete(viewModel.OpenFolderNodeAsync(selected, false));
            var tree = window.FindControl<TreeView>("FolderTree")!;
            Assert.Same(selected, tree.SelectedItem);

            Complete(viewModel.RefreshFolderCommand.ExecuteAsync(null));
            Assert.Same(selected, tree.SelectedItem);

            // 一覧の先頭に追加・削除があっても、既存の選択とノードを維持する。
            var inserted = Path.Combine(folder, "aaa.txt");
            File.WriteAllText(inserted, "追加");
            Complete(viewModel.RefreshFolderCommand.ExecuteAsync(null));
            Assert.Same(selected, tree.SelectedItem);
            File.Delete(inserted);
            Complete(viewModel.RefreshFolderCommand.ExecuteAsync(null));
            Assert.Same(selected, tree.SelectedItem);
        }
        finally
        {
            window.Close();
            Until(() => !window.IsVisible);
        }
    });

    [Fact]
    public void EverySettingsSliderExposesADistinctAutomationName() => fixture.Run(() =>
    {
        using var storage = new TemporaryStorage();
        var settings = new SettingsView
        {
            DataContext = new SettingsTabViewModel(
                new AppOptionsViewModel(new AppSettings()),
                new CommunityToolkit.Mvvm.Input.RelayCommand(() => { }),
                (_, _) => Task.CompletedTask,
                _ => Task.CompletedTask),
        };
        var window = new Window { Content = settings, Width = 1000, Height = 700 };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        try
        {
            var tabs = settings.FindControl<TabControl>("SettingsTabs")!;
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var tab in tabs.Items.OfType<TabItem>())
            {
                tabs.SelectedItem = tab;
                Dispatcher.UIThread.RunJobs();
                foreach (var slider in settings.GetVisualDescendants().OfType<Slider>())
                {
                    var peer = ControlAutomationPeer.CreatePeerForElement(slider);
                    Assert.NotNull(peer);
                    var name = peer.GetName();
                    Assert.False(string.IsNullOrWhiteSpace(name));
                    names.Add(name);
                }
            }

            Assert.Equal(new[] { "UIフォントサイズ", "エディタフォントサイズ", "大容量ファイルの警告閾値", "行の高さ", "縦線の桁位置" }
                .Order(StringComparer.Ordinal), names.Order(StringComparer.Ordinal));
            WriteArtifact(names);
        }
        finally
        {
            window.Close();
        }
    });

    private static void WriteArtifact(IEnumerable<string> automationNames)
    {
        if (Environment.GetEnvironmentVariable("FUMILUME_REVIEW_ARTIFACTS") is not { Length: > 0 } artifacts)
        {
            return;
        }

        Directory.CreateDirectory(artifacts);
        File.WriteAllText(Path.Combine(artifacts, "settings-automation-names.json"), JsonSerializer.Serialize(new
        {
            Environment = "Avalonia headless control tree / SettingsView",
            AutomationNames = automationNames.Order(StringComparer.Ordinal).ToArray(),
        }, new JsonSerializerOptions { WriteIndented = true }));
    }

    private static void Complete(Task task)
    {
        Until(() => task.IsCompleted);
        task.GetAwaiter().GetResult();
        Dispatcher.UIThread.RunJobs();
    }

    private static void Until(Func<bool> condition)
    {
        var elapsed = Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(elapsed.Elapsed < TimeSpan.FromSeconds(20), "UI操作が20秒以内に完了しませんでした。");
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(5);
        }
        Dispatcher.UIThread.RunJobs();
    }
}
