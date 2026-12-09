using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Threading;
using Fumilume.Services;
using Fumilume.ViewModels;
using Fumilume.Views;
using static Fumilume.Tests.MainWindowE2ETestHelper;

namespace Fumilume.Tests;

/// <summary>
/// 保存したマクロが実ウィンドウのパレットに表示され再生できること。壊れた保存の読み込みは
/// <see cref="MacroStoreTests"/>・<see cref="MacroPaletteTests"/> へ移した。
/// </summary>
[Collection(HeadlessAppCollection.Name)]
public sealed class GogoMacroE2ETests(HeadlessAppFixture fixture)
{
    [Fact]
    public void ValidLibraryRetainsFilteringAndRunsAfterPaletteReopens() => fixture.Run(() =>
    {
        using var storage = new TemporaryStorage();
        var macros = new List<KeyboardMacro>
        {
            new() { Name = " ", Steps = null! },
            new() { Name = null! },
        };
        for (var index = 0; index < MacroStore.MaximumMacros + 2; index++)
            macros.Add(new KeyboardMacro
            {
                Name = $"保存{index:D2}",
                Steps = index >= MacroStore.MaximumMacros
                    ? null!
                    : [new MacroStep { Kind = MacroStepKind.InsertText, Text = "復元" },
                        new MacroStep { Kind = MacroStepKind.FindNext, Text = null! }],
            });
        Assert.True(MacroStore.Save(new MacroLibrary { Macros = macros }));
        var window = new MainWindow(new AppSettings { CheckUpdatesOnStartup = false, RestoreSession = false });
        var vm = (MainWindowViewModel)window.DataContext!;
        window.Show();
        try
        {
            OpenPalette(window, vm);
            Assert.Equal(MacroStore.MaximumMacros, vm.SavedMacros.Count);
            Assert.Equal("保存00", vm.SavedMacros[0].Name);
            Assert.Equal("保存19", vm.SavedMacros[^1].Name);
            vm.CloseCommandPaletteCommand.Execute(null);
            OpenPalette(window, vm);
            vm.CommandPaletteQuery = "保存00";
            Dispatcher.UIThread.RunJobs();
            vm.SelectedPaletteCommand = Assert.Single(vm.CommandPaletteResults);
            Pump(vm.RunSelectedPaletteCommandCommand.ExecuteAsync(null));
            Assert.Equal("復元", vm.Documents.Single().Text);
            vm.Documents.Single().EditorDocument.UndoStack.Undo();
            Assert.Equal(string.Empty, vm.Documents.Single().Text);
            WriteArtifact("valid-library", new
            {
                Passed = true,
                MacroCount = vm.SavedMacros.Count,
                PlaybackText = "復元",
                UndoText = string.Empty,
                EmptyNameWithNullStepsIgnored = true,
                OverflowWithNullStepsIgnored = true,
                NullSearchTextRemainsNoOp = true,
            });
        }
        finally
        {
            CloseWindow(window, storage.Path);
        }
    });

    private static void OpenPalette(MainWindow window, MainWindowViewModel vm)
    {
        vm.OpenCommandPaletteCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Assert.True(vm.IsCommandPaletteOpen);
        Assert.True(window.FindControl<ListBox>("CommandPaletteList")!.IsEffectivelyVisible);
        Assert.Contains(vm.CommandPaletteResults, entry => entry.Title == "新しい文書");
    }

    private static void CloseWindow(MainWindow? window, string storagePath)
    {
        if (window is null) return;
        if (window.DataContext is MainWindowViewModel vm)
            foreach (var document in vm.Documents)
                document.MarkSaved(Path.Combine(storagePath, "closed.txt"));
        window.Close();
        Dispatcher.UIThread.RunJobs();
    }

    private static void WriteArtifact(string scenario, object value)
    {
        if (Environment.GetEnvironmentVariable("FUMILUME_GOGO_ARTIFACTS") is not { Length: > 0 } directory) return;
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, $"macro-{scenario}.json"),
            JsonSerializer.Serialize(value, new JsonSerializerOptions { WriteIndented = true }));
    }
}
