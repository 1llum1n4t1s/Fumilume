using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Fumilume.Models;
using Fumilume.Services;
using Fumilume.ViewModels;
using Fumilume.Views;

namespace Fumilume.Tests;

/// <summary>メインウィンドウの枠まわり（ツールバー・パレット・タブ列）のレイアウト。</summary>
[Collection(HeadlessAppCollection.Name)]
public sealed class MainWindowChromeTests(HeadlessAppFixture fixture)
{
    [Fact]
    public void MinimumWidth_ToolbarAndPaletteDoNotOverlap() => fixture.Run(() =>
    {
        using var scope = new Scope(720);
        var window = scope.Window;
        var button = window.FindControl<Button>("CommandPaletteButton")!;
        var undo = window.FindControl<Button>("FindToolbarButton")!;
        var preview = window.FindControl<Button>("TogglePreviewToolbarButton")!;
        Assert.True(preview.IsVisible);

        var left = BoundsIn(undo, window);
        var palette = BoundsIn(button, window);
        var right = BoundsIn(preview, window);
        Assert.True(
            palette.Left >= left.Right && palette.Right <= right.Left,
            $"left={left} palette={palette} right={right}");
        Assert.False(window.FindControl<TextBlock>("CommandPaletteShortcutLabel")!.IsVisible);

        var settings = BoundsIn(window.FindControl<Button>("SettingsToolbarButton")!, window);
        var island = BoundsIn(window.FindControl<Border>("ContentIsland")!, window);
        Assert.True(settings.Right <= island.Right, $"settings={settings} island={island}");

        scope.ViewModel.OpenCommandPaletteCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        var input = BoundsIn(window.FindControl<TextBox>("CommandPaletteInput")!, window);
        Assert.True(input.Left >= 0 && input.Right <= window.Bounds.Width, $"input={input}");

        // 暗幕はタブ列やサイドパネルも覆い、外側を押すと閉じる。
        window.MouseDown(new Point(60, 200), MouseButton.Left);
        window.MouseUp(new Point(60, 200), MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        Assert.False(scope.ViewModel.IsCommandPaletteOpen);
    });

    [Fact]
    public void DisabledToolbarButton_HasNoBackgroundFill() => fixture.Run(() =>
    {
        using var scope = new Scope(1180);
        var undo = scope.Window.FindControl<Button>("UndoToolbarButton")!;
        Assert.False(undo.IsEffectivelyEnabled);
        var presenter = undo.GetVisualDescendants().OfType<ContentPresenter>()
            .Single(item => item.Name == "PART_ContentPresenter");

        Assert.Equal(0, (presenter.Background as ISolidColorBrush)?.Color.A ?? 0);
        Assert.True(scope.Window.FindControl<TextBlock>("CommandPaletteShortcutLabel")!.IsVisible);
    });

    [Fact]
    public void OverflowingTabStrip_TrimsLeadingSpaceAndStaysStable() => fixture.Run(() =>
    {
        using var scope = new Scope(720);
        for (var index = 0; index < 8; index++) scope.ViewModel.NewDocumentCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        var panel = scope.Window.FindControl<TabStripPanel>("TabStripLayout")!;
        var list = scope.Window.FindControl<ListBox>("TabList")!;

        Assert.True(panel.IsOverflowing);
        Assert.Equal(14, list.Padding.Left);

        while (scope.ViewModel.Tabs.Count > 1) scope.ViewModel.Tabs.RemoveAt(scope.ViewModel.Tabs.Count - 1);
        Dispatcher.UIThread.RunJobs();
        Assert.False(panel.IsOverflowing);
        Assert.Equal(28, list.Padding.Left);
    });

    [Fact]
    public void ClosingSidePanel_MovesFocusFromPanelToEditor() => fixture.Run(() =>
    {
        using var scope = new Scope(1180);
        var window = scope.Window;
        var button = window.GetVisualDescendants().OfType<Button>()
            .First(item => item.Classes.Contains("panelswitch"));
        Assert.True(button.Focus(NavigationMethod.Tab));

        window.KeyPress(Key.B, RawInputModifiers.Control | RawInputModifiers.Shift, default, null);
        Dispatcher.UIThread.RunJobs();

        Assert.False(scope.ViewModel.SidePanel.IsOpen);
        Assert.True(window.EditorBodyHasFocus(), $"focus={window.FocusManager?.GetFocusedElement()}");
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ClosingSidePanelOnTabWithoutEditor_MovesFocusToToggleButton(bool settingsTab) => fixture.Run(() =>
    {
        using var scope = new Scope(1180);
        var window = scope.Window;
        if (settingsTab)
        {
            scope.ViewModel.OpenSettingsCommand.Execute(null);
        }
        else
        {
            using var files = new TemporaryStorage();
            var path = Path.Combine(files.Path, "focus.pdf");
            File.WriteAllBytes(path, PdfTextSelectionE2ETests.CreateFixturePdf());
            MainWindowE2ETestHelper.Pump(scope.ViewModel.OpenPathsAsync([path]));
        }

        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Assert.False(scope.ViewModel.IsDocumentSelected);
        var button = window.GetVisualDescendants().OfType<Button>()
            .First(item => item.Classes.Contains("panelswitch"));
        Assert.True(button.Focus(NavigationMethod.Tab));

        window.KeyPress(Key.B, RawInputModifiers.Control | RawInputModifiers.Shift, default, null);
        Dispatcher.UIThread.RunJobs();

        Assert.False(scope.ViewModel.SidePanel.IsOpen);
        Assert.Same(window.FindControl<Button>("SidePanelToggleButton"), window.FocusManager?.GetFocusedElement());
    });

    [Fact]
    public void SidePanelToggleTextAndMacGesturesFollowStateAndPlatform()
    {
        Assert.Equal("サイドパネルを閉じる (Ctrl+Shift+B)", MainWindow.SidePanelToggleTip(true, macOS: false));
        Assert.Equal("サイドパネルを開く (⇧⌘B)", MainWindow.SidePanelToggleTip(false, macOS: true));
        Assert.Equal("⇧⌘B", CommandPaletteEntry.ToMacGesture("Ctrl+Shift+B"));
        Assert.Equal("⌘K, ⌘O", CommandPaletteEntry.ToMacGesture("Ctrl+K, Ctrl+O"));
    }

    [Fact]
    public void SidePanelToggleButtonNameFollowsState() => fixture.Run(() =>
    {
        using var scope = new Scope(1180);
        var toggle = scope.Window.FindControl<Button>("SidePanelToggleButton")!;
        Assert.Equal("サイドパネルを閉じる", AutomationProperties.GetName(toggle));

        scope.ViewModel.SidePanel.ToggleSidePanelCommand.Execute(null);

        Assert.Equal("サイドパネルを開く", AutomationProperties.GetName(toggle));
        Assert.StartsWith("サイドパネルを開く", (string)ToolTip.GetTip(toggle)!);
    });

    [Theory]
    [InlineData("アウトラインを表示", SidePanelKind.Outline)]
    [InlineData("ブックマーク一覧を表示", SidePanelKind.Bookmarks)]
    public void PaletteShowsRequestedSidePanelEvenWhenClosed(string title, SidePanelKind kind) => fixture.Run(() =>
    {
        using var scope = new Scope(1180);
        var viewModel = scope.ViewModel;
        viewModel.IsFolderTreeVisible = true;
        viewModel.SidePanel.IsOpen = false;
        viewModel.OpenCommandPaletteCommand.Execute(null);
        viewModel.SelectedPaletteCommand = viewModel.CommandPaletteResults.Single(entry => entry.Title == title);

        viewModel.RunSelectedPaletteCommandCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();

        Assert.True(viewModel.SidePanel.IsOpen);
        Assert.Equal(kind, viewModel.SidePanel.Kind);
    });

    [Fact]
    public void NarrowWindowCapsSidePanelWithoutRewritingItsWidth() => fixture.Run(() =>
    {
        using var scope = new Scope(1180);
        var column = scope.Window.FindControl<Grid>("WorkspaceGrid")!.ColumnDefinitions[0];
        column.Width = new GridLength(300);
        scope.Window.UpdateLayout();

        scope.Window.Width = 720;
        Dispatcher.UIThread.RunJobs();
        scope.Window.UpdateLayout();
        Assert.Equal(190, column.ActualWidth, precision: 1);

        // 狭いまま閉じて開いても、利用者が決めた幅は失わない。
        scope.ViewModel.SidePanel.IsOpen = false;
        scope.ViewModel.SidePanel.IsOpen = true;
        scope.Window.Width = 1180;
        Dispatcher.UIThread.RunJobs();
        scope.Window.UpdateLayout();
        Assert.Equal(300, column.ActualWidth, precision: 1);

        scope.Window.Width = 720;
        Dispatcher.UIThread.RunJobs();
        scope.Window.Close();
        Assert.Equal(300, SettingsService.Load().SidePanelWidth, precision: 1);
    });

    [Fact]
    public void LongExplorerNamesAreTrimmedWithoutHorizontalScroll() => fixture.Run(() =>
    {
        using var scope = new Scope(1180);
        using var storage = new TemporaryStorage();
        var folder = Directory.CreateDirectory(Path.Combine(storage.Path, new string('w', 80))).FullName;
        var opening = scope.ViewModel.OpenFolderPathAsync(folder);
        MainWindowE2ETestHelper.Pump(opening);
        scope.Window.UpdateLayout();
        var tree = scope.Window.FindControl<TreeView>("FolderTree")!;
        var viewer = tree.GetVisualDescendants().OfType<ScrollViewer>().First();
        var name = tree.GetVisualDescendants().OfType<TextBlock>()
            .Single(text => text.Text == Path.GetFileName(folder));

        Assert.True(viewer.Extent.Width <= viewer.Viewport.Width, $"{viewer.Extent} / {viewer.Viewport}");
        Assert.True(BoundsIn(name, tree).Right <= tree.Bounds.Width, $"{BoundsIn(name, tree)}");
        var path = scope.Window.FindControl<TextBlock>("FolderPathLabel")!;
        Assert.True(path.Bounds.Height < 24, $"{path.Bounds}");
    });

    private static Rect BoundsIn(Control control, Visual root)
        => new(control.TranslatePoint(default, root)!.Value, control.Bounds.Size);

    private sealed class Scope : IDisposable
    {
        private readonly TemporaryStorage _storage = new();

        public Scope(double width)
        {
            Window = new MainWindow(
                new AppSettings { CheckUpdatesOnStartup = false },
                new FakeShellFileService(Path.Combine(Path.GetTempPath(), "unused")));
            ViewModel = (MainWindowViewModel)Window.DataContext!;
            Window.Width = width;
            Window.Show();
            Dispatcher.UIThread.RunJobs();
            ViewModel.Documents.Single().Load(
                @"C:\sample\notes.md",
                new TextDocumentContent("# 表題\n", DocumentEncoding.Utf8, "\r\n"));
            Dispatcher.UIThread.RunJobs();
        }

        public MainWindow Window { get; }
        public MainWindowViewModel ViewModel { get; }

        public void Dispose()
        {
            Window.Close();
            _storage.Dispose();
        }
    }
}
