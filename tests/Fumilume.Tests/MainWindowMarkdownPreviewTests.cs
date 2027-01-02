using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.TextInput;
using Avalonia.Input.Platform;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using AvaloniaEdit.Indentation.CSharp;
using AvaloniaEdit.Search;
using Fumilume.Models;
using Fumilume.Services;
using Fumilume.ViewModels;
using Fumilume.Views;
using static Fumilume.Tests.MainWindowTestKit;

namespace Fumilume.Tests;

[Collection(HeadlessAppCollection.Name)]
public sealed class MainWindowMarkdownPreviewTests(HeadlessAppFixture fixture)
{
    [Fact]
    public void MarkdownPreviewRendersTheCurrentDocumentAndUsesAnExplicitLabel() => fixture.Run(() =>
    {
        using var scope = new WindowScope();
        var document = scope.ViewModel.Documents.Single();
        document.MarkSaved(@"C:\tmp\readme.md");
        document.Text = "# 見出し\n\n本文\n\n7. 項目";

        scope.ViewModel.TogglePreviewCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();

        var preview = scope.Window.GetVisualDescendants().OfType<MarkdownPreview>().Single();
        var editor = scope.Window.FindControl<TextEditor>("Editor");
        Assert.NotNull(editor);
        Assert.True(preview.IsEffectivelyVisible);
        Assert.False(editor.IsEffectivelyVisible);
        Assert.Equal(3, preview.RenderedBlockCount);
        Assert.All(
            preview.GetVisualDescendants().OfType<SelectableTextBlock>(),
            textBlock => Assert.NotNull(textBlock.Foreground));
        Assert.Equal("編集へ戻る", document.PreviewToggleLabel);
    });

    [Fact]
    public void MarkdownPreviewExposesAScrollableViewportForLongDocuments() => fixture.Run(() =>
    {
        using var scope = new WindowScope(width: 720, height: 460);
        var document = scope.ViewModel.Documents.Single();
        document.MarkSaved(@"C:\tmp\readme.md");
        document.Text = string.Join("\n\n", Enumerable.Range(1, 80).Select(number => $"段落 {number}"));

        scope.ViewModel.TogglePreviewCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        scope.Window.UpdateLayout();

        var preview = scope.Window.GetVisualDescendants().OfType<MarkdownPreview>().Single();
        var scrollViewer = preview.GetVisualDescendants().OfType<ScrollViewer>().Single();
        Assert.True(
            scrollViewer.Extent.Height > scrollViewer.Viewport.Height,
            $"Extent={scrollViewer.Extent.Height}, Viewport={scrollViewer.Viewport.Height}, Bounds={scrollViewer.Bounds.Height}");
        scrollViewer.Offset = new Vector(0, 120);
        scope.Window.UpdateLayout();

        Assert.Equal(120, scrollViewer.Offset.Y);
    });

    [Fact]
    public void MarkdownPreviewKeepsTheWrittenListNumbers() => fixture.Run(() =>
    {
        var preview = new MarkdownPreview { Markdown = "0. a\n1. b" };
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(
            ["0.  a", "1.  b"],
            Avalonia.LogicalTree.LogicalExtensions.GetLogicalDescendants(preview)
                .OfType<SelectableTextBlock>()
                .Select(block => block.Inlines is { Count: > 0 } inlines ? inlines.Text : block.Text));
    });

    [Fact]
    public void MarkdownPreviewRespondsToTheMouseWheel() => fixture.Run(() =>
    {
        var preview = new MarkdownPreview
        {
            Markdown = string.Join("\n\n", Enumerable.Range(1, 80).Select(number => $"段落 {number}")),
        };
        var window = new Window
        {
            Width = 400,
            Height = 300,
            Content = preview,
        };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            var scrollViewer = preview.GetVisualDescendants().OfType<ScrollViewer>().Single();
            Assert.True(scrollViewer.Extent.Height > scrollViewer.Viewport.Height);

            window.MouseWheel(new Point(100, 100), new Vector(0, -3), RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();

            Assert.True(scrollViewer.Offset.Y > 0);
        }
        finally
        {
            window.Close();
        }
    });
}
