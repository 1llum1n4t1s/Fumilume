using Fumilume.Services;

namespace Fumilume.Tests;

public sealed class EditorCommandCategoryIconTests
{
    [Fact]
    public void EveryCategoryHasAnIcon()
    {
        Assert.Equal(
            EditorCommandCatalog.Groups.Select(group => group.Category).Order(),
            EditorCommandCatalog.CategoryIcons.Select(icon => icon.Category).Order());
    }
}
