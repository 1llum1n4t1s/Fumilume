using System.Text.Json;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Fumilume.Services;
using Fumilume.ViewModels;
using Fumilume.Views;

namespace Fumilume.Tests;

[Collection(HeadlessAppCollection.Name)]
public sealed class ReviewExplorerSettingsE2ETests(HeadlessAppFixture fixture)
{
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
}
