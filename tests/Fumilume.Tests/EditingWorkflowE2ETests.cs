using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Fumilume.Views;
using static Fumilume.Tests.MainWindowE2ETestHelper;

namespace Fumilume.Tests;

[Collection(HeadlessAppCollection.Name)]
public sealed class EditingWorkflowE2ETests(HeadlessAppFixture fixture)
{
    [Fact]
    public void MarkdownPreviewShowsAFencedBlockAsOneSelectableCodeBlock() => fixture.Run(() =>
    {
        using var scope = new Scope();
        var file = Path.Combine(scope.Path, "preview.md");
        File.WriteAllText(file, "````\n```\n# hidden\n````\n# visible");
        Pump(scope.Model.OpenPathsAsync([file]));
        scope.Model.TogglePreviewCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        var preview = scope.Window.GetVisualDescendants().OfType<MarkdownPreview>().Single();
        var block = Assert.Single(preview.GetVisualDescendants().OfType<Border>(),
            border => border.Classes.Contains("markdowncode"));
        Assert.Equal("```\n# hidden".Replace("\n", Environment.NewLine, StringComparison.Ordinal),
            Assert.IsType<SelectableTextBlock>(block.Child).Text);
        Assert.Contains(preview.GetVisualDescendants().OfType<SelectableTextBlock>(),
            element => element.Text == "visible");
    });
}
