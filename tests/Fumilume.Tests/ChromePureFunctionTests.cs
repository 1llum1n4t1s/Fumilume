using Fumilume.ViewModels;
using Fumilume.Views;

namespace Fumilume.Tests;

/// <summary>サイドパネルの開閉ボタンのヒント。状態とプラットフォームで文面が変わる。</summary>
public sealed class SidePanelToggleTipTests
{
    [Fact]
    public void AnOpenPanelOnWindows()
    {
        Assert.Equal("サイドパネルを閉じる (Ctrl+Shift+B)", MainWindow.SidePanelToggleTip(true, macOS: false));
    }

    [Fact]
    public void AClosedPanelOnMac()
    {
        Assert.Equal("サイドパネルを開く (⇧⌘B)", MainWindow.SidePanelToggleTip(false, macOS: true));
    }
}

/// <summary>Windows 表記のショートカットを Mac の表記へ直す。</summary>
public sealed class ToMacGestureTests
{
    [Fact]
    public void ASingleChord()
    {
        Assert.Equal("⇧⌘B", CommandPaletteEntry.ToMacGesture("Ctrl+Shift+B"));
    }

    [Fact]
    public void ATwoChordSequence()
    {
        Assert.Equal("⌘K, ⌘O", CommandPaletteEntry.ToMacGesture("Ctrl+K, Ctrl+O"));
    }
}
