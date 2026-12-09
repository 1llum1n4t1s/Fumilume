using Fumilume.Services;

namespace Fumilume.Tests;

public sealed class EditorFontFamilyTests
{
    [Theory]
    [InlineData("'Cascadia Code', Consolas, monospace", "Cascadia Code, Consolas, monospace")]
    [InlineData("\"Fira Code\", 'MS Gothic'", "Fira Code, MS Gothic, Cascadia Mono, Consolas, monospace")]
    [InlineData("Consolas", "Consolas, Cascadia Mono, monospace")]
    [InlineData("UDEV Gothic JPDOC", "fonts:Fumilume#UDEV Gothic JPDOC, Cascadia Mono, Consolas, monospace")]
    [InlineData("  ", "Cascadia Mono, Consolas, monospace")]
    public void VsCodeFontListsAreConvertedToAvaloniaFallbacks(string input, string expected)
        => Assert.Equal(expected, EditorFontFamily.ToAvalonia(input));

    [Theory]
    [InlineData(null, new string[0])]
    [InlineData("", new string[0])]
    [InlineData("A,,B, ,C", new[] { "A", "B", "C" })]
    [InlineData("'A, B', C", new[] { "A, B", "C" })]
    [InlineData("\"it's\", C", new[] { "it's", "C" })]
    [InlineData("'A", new[] { "A" })]
    public void ParseSplitsOnCommasOutsideQuotes(string? input, string[] expected)
        => Assert.Equal(expected, EditorFontFamily.Parse(input));

    [Fact]
    public void DuplicateFamiliesAreRemovedIgnoringCase()
        => Assert.Equal(
            "Consolas, Cascadia Mono, monospace",
            EditorFontFamily.ToAvalonia("Consolas, consolas"));
}
