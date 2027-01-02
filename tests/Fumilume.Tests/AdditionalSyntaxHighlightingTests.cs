using System.Diagnostics;
using AvaloniaEdit.Document;
using AvaloniaEdit.Highlighting;
using Fumilume.Services;

namespace Fumilume.Tests;

[Collection(HeadlessAppCollection.Name)]
public sealed class AdditionalSyntaxHighlightingTests(HeadlessAppFixture fixture)
{
    private List<string> PropertyTexts(string line)
    {
        List<string> texts = [];
        fixture.Run(() =>
        {
            var document = new TextDocument(line);
            using var highlighter = new DocumentHighlighter(document, AdditionalSyntaxHighlighting.GetDefinition("YAML")!);
            texts = [.. highlighter.HighlightLine(1).Sections
                .Where(section => section.Color.Name == "Property")
                .Select(section => document.GetText(section.Offset, section.Length))];
        });
        return texts;
    }

    [Theory]
    [InlineData("\"a\\\"b\": 1", "\"a\\\"b\"")]
    [InlineData("\\\"key\": 1", "\"key\"")]
    [InlineData("'it''s': 1", "'it''s'")]
    [InlineData("'''quoted''': 1", "'''quoted'''")]
    public void QuotedYamlKeysKeepTheirExtent(string line, string key)
        => Assert.Equal([key], PropertyTexts(line));

    [Theory]
    [InlineData("\\\"'")]
    [InlineData("'")]
    public void ALongRunOfYamlQuotesIsHighlightedWithoutRescanningEveryQuote(string unit)
    {
        var line = string.Concat(Enumerable.Repeat(unit, 84_000 / unit.Length));
        var stopwatch = Stopwatch.StartNew();

        PropertyTexts(line);

        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(10), $"色分けに {stopwatch.Elapsed} かかりました。");
    }
}
