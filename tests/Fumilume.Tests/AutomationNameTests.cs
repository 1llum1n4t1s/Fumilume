using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Fumilume.Services;
using Fumilume.ViewModels;
using Fumilume.Views;

namespace Fumilume.Tests;

[Collection(HeadlessAppCollection.Name)]
public sealed class AutomationNameTests(HeadlessAppFixture fixture)
{
    [Fact]
    public void EveryVisibleControlOnTheMainScreensHasAReadableAutomationName() => fixture.Run(() =>
    {
        using var scope = new MainWindowE2ETestHelper.Scope();
        var window = scope.Window;
        var model = scope.Model;
        window.Width = 1200;
        window.Height = 900;
        var offenders = new SortedSet<string>();

        var nested = Path.Combine(scope.Path, "root", "sub");
        Directory.CreateDirectory(nested);
        var text = Path.Combine(nested, "note.md");
        File.WriteAllText(text, "# 見出し\n本文 needle\n");
        var csv = Path.Combine(scope.Path, "root", "table.csv");
        File.WriteAllText(csv, "a,b\n1,2\n");

        MainWindowE2ETestHelper.Pump(model.OpenPathsAsync([text]));
        model.SelectedDocument!.Bookmarks.Toggle(2);
        Collect(window, offenders, "document");
        foreach (var kind in Enum.GetValues<SidePanelKind>())
        {
            model.SidePanel.SelectSidePanelCommand.Execute(kind);
            Collect(window, offenders, kind.ToString());
        }

        MainWindowE2ETestHelper.Pump(model.OpenFolderPathAsync(Path.Combine(scope.Path, "root")));
        model.SidePanel.SelectSidePanelCommand.Execute(SidePanelKind.Explorer);
        Settle(window);
        model.FolderRoots[0].IsExpanded = true;
        Settle(window);
        Collect(window, offenders, "explorer");

        MainWindowE2ETestHelper.Pump(model.OpenPathsAsync([csv]));
        model.TogglePreviewCommand.Execute(null);
        Collect(window, offenders, "csv");

        using var pdf = new PdfDocumentViewModel(Path.Combine(scope.Path, "guide.pdf"),
            new PdfDocumentViewModelTests.StubPdfRenderer(2), _ => Task.CompletedTask);
        model.Tabs.Add(pdf);
        model.SelectedTab = pdf;
        Collect(window, offenders, "pdf");
        Assert.Equal($"表示倍率 {pdf.ZoomText}（100% に戻す）", NameOf(window, "PdfZoomButton"));
        Assert.Equal("保存", NameOf(window, "SaveToolbarButton"));

        scope.Dialogs.Query = new GrepQuery("needle", Path.Combine(scope.Path, "root"), "*.md", true, false, false);
        MainWindowE2ETestHelper.Pump(model.GrepCommand.ExecuteAsync(null));
        MainWindowE2ETestHelper.Pump(Task.Run(() => SpinWait.SpinUntil(
            () => model.SelectedGrep is { IsSearching: false }, TimeSpan.FromSeconds(20))));
        Assert.NotEmpty(model.SelectedGrep!.Matches);
        Collect(window, offenders, "grep");

        model.OpenCommandPaletteCommand.Execute(null);
        Collect(window, offenders, "palette");
        model.IsCommandPaletteOpen = false;

        model.OpenSettingsCommand.Execute(null);
        Settle(window);
        var settings = window.GetVisualDescendants().OfType<SettingsView>().Single();
        var tabs = settings.FindControl<TabControl>("SettingsTabs")!;
        for (var index = 0; index < tabs.ItemCount; index++)
        {
            tabs.SelectedIndex = index;
            Collect(window, offenders, $"settings{index}");
        }

        var dialogs = new EditorDialogService(window);
        CollectDialog(window, dialogs.PickLineNumberAsync(1, 10), offenders, "line");
        CollectDialog(window, dialogs.PickPageNumberAsync(1, 10), offenders, "page");
        CollectDialog(window, dialogs.PromptTextAsync("名前の変更", "新しい名前", "a.txt"), offenders, "prompt");
        CollectDialog(window, dialogs.PickGrepQueryAsync(new GrepQuery("a", scope.Path, "*.*", true, false, false)), offenders, "grepDialog");
        CollectDialog(window, dialogs.ConfirmUnsavedAsync("a.txt"), offenders, "unsaved");
        CollectDialog(window, dialogs.ConfirmAsync("確認", "よいですか"), offenders, "confirm");
        CollectDialog(window, dialogs.ShowErrorAsync("エラー", "失敗"), offenders, "error");

        Assert.True(offenders.Count == 0, string.Join(Environment.NewLine, offenders));
    });

    [Fact]
    public void TabNamesFollowUnsavedAndPinnedState() => fixture.Run(() =>
    {
        using var scope = new MainWindowE2ETestHelper.Scope();
        var document = scope.Model.SelectedDocument!;
        string Name()
        {
            Settle(scope.Window);
            var container = scope.Window.FindControl<ListBox>("TabList")!.ContainerFromItem(document)!;
            return ControlAutomationPeer.CreatePeerForElement(container).GetName();
        }

        Assert.Equal(document.TabLabel, Name());
        document.EditorDocument.Insert(0, "x");
        Assert.Equal($"{document.TabLabel}、未保存", Name());
        document.IsPinned = true;
        Assert.Equal($"{document.TabLabel}、未保存、固定", Name());
        document.IsPinned = false;
        Assert.Equal($"{document.TabLabel}、未保存", Name());
    });

    private static string NameOf(Window window, string control)
        => ControlAutomationPeer.CreatePeerForElement(window.FindControl<Button>(control)!).GetName();

    private static void Settle(Window window)
    {
        for (var round = 0; round < 4; round++)
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }
    }

    private static void CollectDialog(Window owner, Task task, SortedSet<string> offenders, string screen)
    {
        Dispatcher.UIThread.RunJobs();
        var dialog = Assert.Single(owner.OwnedWindows);
        Collect(dialog, offenders, screen);
        dialog.Close();
        MainWindowE2ETestHelper.Pump(task);
    }

    private static void Collect(Window window, SortedSet<string> offenders, string screen)
    {
        Settle(window);
        var controls = window.GetVisualDescendants().OfType<Control>()
            .Where(control => control is Button or ListBoxItem or TextBox or ComboBox)
            .Where(control => control.IsEffectivelyVisible && control.Name?.StartsWith("PART_", StringComparison.Ordinal) != true);
        foreach (var control in controls)
        {
            var name = ControlAutomationPeer.CreatePeerForElement(control).GetName();
            var isFolderName = control.DataContext is FolderTreeNode node && name == node.Name;
            if (!isFolderName && (string.IsNullOrWhiteSpace(name) || name.StartsWith("Fumilume.", StringComparison.Ordinal)
                || name.StartsWith("Avalonia.", StringComparison.Ordinal)))
            {
                var owner = control.GetVisualAncestors().OfType<Control>().FirstOrDefault(a => !string.IsNullOrEmpty(a.Name));
                offenders.Add($"{screen}: {control.GetType().Name} name={control.Name} in={owner?.GetType().Name}#{owner?.Name} data={control.DataContext?.GetType().Name} -> '{name}'");
            }
        }
    }
}
