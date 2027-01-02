using Fumilume.ViewModels;

namespace Fumilume.Tests;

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
