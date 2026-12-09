using Fumilume.Models;
using Fumilume.Services;
using Fumilume.ViewModels;

namespace Fumilume.Tests;

/// <summary>
/// コマンドパレットからサイドパネルの面を出す。パネルを閉じていても、選んだ面を開いて表示する。
/// 画面の配置を使わないので、ウィンドウを作らずビューモデルで確かめる。
/// </summary>
public sealed class PaletteSidePanelCommandTests : IDisposable
{
    /// <summary>パネルの開閉と面の選択は設定へ保存されるので、実ユーザーの settings.json を守るために隔離する。</summary>
    private readonly TemporaryStorage _storage = new();

    public void Dispose() => _storage.Dispose();

    private static MainWindowViewModel Setup()
    {
        var viewModel = new MainWindowViewModel(
            new EmptyDocumentFileService(), new MainWindowE2ETestHelper.Dialogs(), new AppSettings())
        {
            IsFolderTreeVisible = true,
        };
        viewModel.SidePanel.IsOpen = false;
        viewModel.OpenCommandPaletteCommand.Execute(null);
        return viewModel;
    }

    private static void RunFromPalette(MainWindowViewModel viewModel, string title)
    {
        viewModel.SelectedPaletteCommand = viewModel.CommandPaletteResults.Single(entry => entry.Title == title);
        viewModel.RunSelectedPaletteCommandCommand.Execute(null);
    }

    [Fact]
    public void ShowOutlineWhileThePanelIsClosed()
    {
        var viewModel = Setup();

        RunFromPalette(viewModel, "アウトラインを表示");

        Assert.True(viewModel.SidePanel.IsOpen);
        Assert.Equal(SidePanelKind.Outline, viewModel.SidePanel.Kind);
    }

    [Fact]
    public void ShowBookmarksWhileThePanelIsClosed()
    {
        var viewModel = Setup();

        RunFromPalette(viewModel, "ブックマーク一覧を表示");

        Assert.True(viewModel.SidePanel.IsOpen);
        Assert.Equal(SidePanelKind.Bookmarks, viewModel.SidePanel.Kind);
    }
}
