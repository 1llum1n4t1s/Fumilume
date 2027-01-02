using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Threading;
using Fumilume.Services;
using Fumilume.ViewModels;
using Fumilume.Views;

namespace Fumilume.Tests;

[Collection(HeadlessAppCollection.Name)]
public sealed class SettingsSearchTests(HeadlessAppFixture fixture, SettingsSearchTests.SharedSettings shared)
    : IClassFixture<SettingsSearchTests.SharedSettings>
{
    [Fact]
    public void EveryTabIsIndexedIncludingTheOnesNeverShown() => fixture.Run(() =>
    {
        using var scope = new SettingsScope();

        var matches = scope.View.ApplySearch("更新");

        Assert.True(matches > 0);
        Assert.True(scope.Tabs.Items.OfType<TabItem>().Last().IsVisible);
    });

    [Fact]
    public void OnlyMatchingCardsAndTabsStayVisible() => fixture.Run(() =>
    {
        var scope = shared.Reset();

        scope.View.ApplySearch("インデント");

        var visibleTabs = scope.Tabs.Items.OfType<TabItem>().Where(tab => tab.IsVisible).ToList();
        Assert.Single(visibleTabs);
        Assert.Single(scope.CardsOf(visibleTabs[0]), card => card.IsVisible);
    });

    [Fact]
    public void TheCaptionUnderAnItemIsSearchableToo() => fixture.Run(() =>
    {
        var scope = shared.Reset();

        Assert.Equal(1, scope.View.ApplySearch("横スクロール"));
    });

    [Fact]
    public void FileAssociationsAreSearchableOnlyWhenAvailable() => fixture.Run(() =>
    {
        var scope = shared.Reset();
        var box = scope.View.FindControl<TextBox>("SettingsSearchBox")!;
        var card = scope.View.FindControl<HeaderedContentControl>("FileAssociationCard")!;
        var section = scope.View.FindControl<StackPanel>("FileAssociationSection")!;

        box.Text = "ファイルの関連付け";
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(OperatingSystem.IsWindows(), section.IsVisible);
        Assert.Equal(OperatingSystem.IsWindows(), card.IsVisible);
        Assert.Equal(OperatingSystem.IsWindows(), scope.Tabs.IsVisible);
        if (OperatingSystem.IsWindows())
        {
            var selected = Assert.IsType<TabItem>(scope.Tabs.SelectedItem);
            Assert.True(selected.IsVisible);
            Assert.Contains(card, scope.CardsOf(selected));
            Assert.Single(scope.Tabs.Items.OfType<TabItem>(), tab => tab.IsVisible);
        }

        box.Text = string.Empty;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(OperatingSystem.IsWindows(), section.IsVisible);
        Assert.Equal(OperatingSystem.IsWindows(), card.IsVisible);
    });

    [Fact]
    public void ClearingTheQueryBringsEverythingBack() => fixture.Run(() =>
    {
        var scope = shared.Reset();
        var allCards = scope.Tabs.Items.OfType<TabItem>().Sum(tab => scope.CardsOf(tab).Count);

        scope.View.ApplySearch("インデント");
        Assert.Equal(allCards, scope.View.ApplySearch(string.Empty));

        Assert.All(scope.Tabs.Items.OfType<TabItem>(), tab =>
        {
            Assert.True(tab.IsVisible);
            Assert.All(scope.CardsOf(tab), card => Assert.True(card.IsVisible));
        });
    });

    [Fact]
    public void AQueryThatMatchesNothingSaysSo() => fixture.Run(() =>
    {
        var scope = shared.Reset();

        Assert.Equal(0, scope.View.ApplySearch("該当しない語句"));

        Assert.False(scope.Tabs.IsVisible);
        Assert.True(scope.View.FindControl<TextBlock>("SettingsNoMatch")!.IsVisible);
    });

    [Fact]
    public void TheSelectionMovesToATabThatStillHasMatches() => fixture.Run(() =>
    {
        var scope = shared.Reset();
        var tabs = scope.Tabs.Items.OfType<TabItem>().ToList();
        scope.Tabs.SelectedItem = tabs[0];

        scope.View.ApplySearch("更新");

        var selected = Assert.IsType<TabItem>(scope.Tabs.SelectedItem);
        Assert.True(selected.IsVisible);
        Assert.NotSame(tabs[0], selected);
    });

    [Fact]
    public void EscapeClearsTheSearchBox() => fixture.Run(() =>
    {
        var scope = shared.Reset();
        var box = scope.View.FindControl<TextBox>("SettingsSearchBox");
        Assert.NotNull(box);

        box.Text = "インデント";
        Dispatcher.UIThread.RunJobs();
        Assert.Single(scope.Tabs.Items.OfType<TabItem>(), tab => tab.IsVisible);

        box.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
        Dispatcher.UIThread.RunJobs();

        Assert.Empty(box.Text ?? string.Empty);
        Assert.All(scope.Tabs.Items.OfType<TabItem>(), tab => Assert.True(tab.IsVisible));
    });

    public sealed class SharedSettings(HeadlessAppFixture headless) : IDisposable
    {
        private SettingsScope? _scope;

        internal SettingsScope Reset()
        {
            var scope = _scope ??= new SettingsScope();
            scope.View.FindControl<TextBox>("SettingsSearchBox")!.Text = string.Empty;
            Dispatcher.UIThread.RunJobs();
            scope.View.ApplySearch(string.Empty);
            scope.Tabs.SelectedIndex = 0;
            Dispatcher.UIThread.RunJobs();
            return scope;
        }

        public void Dispose() => headless.Run(() => _scope?.Dispose());
    }

    internal sealed class SettingsScope : IDisposable
    {
        private readonly TemporaryStorage _storage = new();
        private readonly Window _window;

        public SettingsScope()
        {
            var options = new AppOptionsViewModel(new AppSettings());
            View = new SettingsView
            {
                DataContext = new SettingsTabViewModel(
                    options,
                    new CommunityToolkit.Mvvm.Input.RelayCommand(() => { }),
                    (_, _) => Task.CompletedTask,
                    _ => Task.CompletedTask),
            };

            _window = new Window { Content = View, Width = 1000, Height = 700 };
            _window.Show();
            Dispatcher.UIThread.RunJobs();
            Tabs = View.FindControl<TabControl>("SettingsTabs")!;
        }

        public SettingsView View { get; }

        public TabControl Tabs { get; }

        public IReadOnlyList<Control> CardsOf(TabItem tab)
            => tab.Content is null ? [] : FindCards(tab.Content)
                .Where(card => card.Name != "FileAssociationCard" || OperatingSystem.IsWindows())
                .ToList();

        public void Dispose()
        {
            _window.Close();
            _storage.Dispose();
        }

        private static List<Control> FindCards(object? node)
        {
            var found = new List<Control>();
            switch (node)
            {
                case HeaderedContentControl headered when headered.Classes.Contains("settingscard"):
                    found.Add(headered);
                    break;
                case HeaderedContentControl headered:
                    found.AddRange(FindCards(headered.Content));
                    break;
                case ContentControl content:
                    found.AddRange(FindCards(content.Content));
                    break;
                case Panel panel:
                    foreach (var child in panel.Children)
                    {
                        found.AddRange(FindCards(child));
                    }

                    break;
            }

            return found;
        }
    }
}
