using Fumilume.Services;

namespace Fumilume.Tests;

/// <summary>右クリックメニューの区分見出しに付くアイコン。</summary>
public sealed class EditorCommandCategoryIconTests
{
    /// <summary>区分アイコンが 1 つでも欠けると、その区分の見出しからアイコンが消える。</summary>
    [Fact]
    public void EveryCategoryHasAnIcon()
    {
        Assert.Equal(
            EditorCommandCatalog.Groups.Select(group => group.Category).Order(),
            EditorCommandCatalog.CategoryIcons.Select(icon => icon.Category).Order());
    }
}
