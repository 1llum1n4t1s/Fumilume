using Fumilume.Services;

namespace Fumilume.Tests;

/// <summary>
/// アウトライン解析。拾いすぎると「ここに無いなら本文にも無い」と誤読させるので、
/// 拾えることより「宣言でない行を拾わないこと」を厚く確かめる。
/// </summary>
public sealed class OutlineServiceTests
{
    // ===== Markdown =====

    [Fact]
    public void MarkdownHeadingsKeepTheirLevelAndLine()
    {
        var items = OutlineService.Parse("notes.md", "# 表題\n本文\n\n## 節\n### 小節\n");

        Assert.Equal([new(1, "表題", 1), new(2, "節", 4), new(3, "小節", 5)], items);
    }

    [Fact]
    public void CrOnlyDocumentsKeepOutlineLineNumbers()
    {
        var items = OutlineService.Parse("notes.md", "# 表題\r本文\r## 節");

        Assert.Equal([new(1, "表題", 1), new(2, "節", 3)], items);
    }

    [Fact]
    public void ClosingHashesAreNotPartOfTheTitle()
    {
        var items = OutlineService.Parse("notes.md", "## 節 ##\n");

        Assert.Equal([new(2, "節", 1)], items);
    }

    [Fact]
    public void SixHashesAreTheDeepestHeading()
    {
        var items = OutlineService.Parse("notes.md", "###### 最深\n");

        Assert.Equal([new(6, "最深", 1)], items);
    }

    [Theory]
    [InlineData("####### 七つ\n")]
    [InlineData("#空白がない\n")]
    public void HashLinesThatAreNotHeadingsAreIgnored(string source)
    {
        Assert.Empty(OutlineService.Parse("notes.md", source));
    }

    [Fact]
    public void HeadingsInsideFencedCodeAreIgnored()
    {
        var items = OutlineService.Parse("notes.md", "# 本物\n\n```\n# 見せかけ\n```\n\n# もう 1 つ\n");

        Assert.Equal([new(1, "本物", 1), new(1, "もう 1 つ", 7)], items);
    }

    [Fact]
    public void ADifferentFenceMarkerDoesNotCloseTheBlock()
    {
        var items = OutlineService.Parse("notes.md", "```\n~~~\n# 見せかけ\n~~~\n```\n# 本物\n");

        Assert.Equal([new(1, "本物", 6)], items);
    }

    /// <summary>終端は開始以上の本数が要る。短い柵は閉じず、長い柵は閉じる。</summary>
    [Theory]
    [InlineData("````\n```\n# hidden\n````\n# visible", 5)]
    [InlineData("````\n~~~\n# hidden\n`````\n# visible", 5)]
    [InlineData("~~~\n~~~ info\n# hidden\n~~~\n# visible", 5)]
    [InlineData("```\n```\t \n# visible", 3)]
    [InlineData("```\n``` \n# hidden\n```\n# visible", 5)]
    [InlineData("~~~\n~~~~\n# visible", 3)]
    public void AFenceIsClosedOnlyByTheSameMarkerOfAtLeastTheSameLength(string source, int visibleLine)
    {
        var items = OutlineService.Parse("outline.md", source);

        Assert.Equal([new(1, "visible", visibleLine)], items);
    }

    [Fact]
    public void AnUnclosedFenceHidesTheRestOfTheDocument()
    {
        Assert.Empty(OutlineService.Parse("outline.md", "~~~\n# hidden"));
    }

    [Fact]
    public void SetextHeadingsAreRecognised()
    {
        var items = OutlineService.Parse("notes.md", "表題\n====\n\n節\n----\n");

        Assert.Equal([new(1, "表題", 1), new(2, "節", 4)], items);
    }

    [Theory]
    [InlineData("表題\n=\n")]
    [InlineData("- 項目\n----\n")]
    [InlineData("> 引用\n====\n")]
    public void LinesThatOnlyLookLikeSetextHeadingsAreIgnored(string source)
    {
        Assert.Empty(OutlineService.Parse("notes.md", source));
    }

    [Fact]
    public void FrontMatterIsNotReadAsAHeading()
    {
        var items = OutlineService.Parse("notes.md", "---\ntitle: 見せかけ\n---\n\n# 本物\n");

        Assert.Equal([new(1, "本物", 5)], items);
    }

    [Fact]
    public void FrontMatterMayBeClosedWithThreeDots()
    {
        var items = OutlineService.Parse("notes.md", "---\n# 見せかけ\n...\n# 本物\n");

        Assert.Equal([new(1, "本物", 4)], items);
    }

    [Fact]
    public void AnUnclosedFrontMatterIsReadAsOrdinaryText()
    {
        var items = OutlineService.Parse("notes.md", "---\ntitle: 閉じない\n# 本物\n");

        Assert.Equal([new(1, "本物", 3)], items);
    }

    [Fact]
    public void ASetextHeadingFollowsFrontMatterAndFenceInTheSameDocument()
    {
        var items = OutlineService.Parse("notes.md", "---\ntitle: metadata\n---\n# visible\nSetext\n===");

        Assert.Equal([new(1, "visible", 4), new(1, "Setext", 5)], items);
    }

    // ===== 波括弧で入れ子を作る言語 =====

    [Fact]
    public void TypesAndMembersNestByBraceDepth()
    {
        const string source = """
            namespace Fumilume.Sample;

            public sealed class Widget
            {
                public string Name { get; set; }

                public void Render(int scale)
                {
                }
            }
            """;

        var items = OutlineService.Parse("Widget.cs", source);

        Assert.Equal(
            [new(1, "Fumilume.Sample", 1), new(1, "Widget", 3), new(2, "Name", 5), new(2, "Render", 7)],
            items);
    }

    [Fact]
    public void BlockScopedNamespacesPushTheirContentsOneLevelDeeper()
    {
        const string source = """
            namespace Sample
            {
                public class Widget
                {
                }
            }
            """;

        var items = OutlineService.Parse("Widget.cs", source);

        Assert.Equal([new(1, "Sample", 1), new(2, "Widget", 3)], items);
    }

    [Theory]
    [InlineData("public interface IWidget", "IWidget")]
    [InlineData("public struct Point", "Point")]
    [InlineData("internal enum Mode", "Mode")]
    [InlineData("public record Person(string Name)", "Person")]
    [InlineData("public sealed record class Person(string Name)", "Person")]
    [InlineData("public class Box<T>", "Box<T>")]
    public void TypeKindsAreReadAsTheirName(string declaration, string expected)
    {
        var items = OutlineService.Parse("Widget.cs", declaration + "\n{\n}\n");

        Assert.Equal([new(1, expected, 1)], items);
    }

    [Theory]
    [InlineData("public int Count => 3;", "Count")]
    [InlineData("public string Name { get; init; }", "Name")]
    [InlineData("public static T Parse<T>(string text)", "Parse<T>")]
    public void MemberKindsAreReadAsTheirName(string declaration, string expected)
    {
        var source = "public class Widget\n{\n    " + declaration + "\n}\n";

        Assert.Equal([new(1, "Widget", 1), new(2, expected, 3)], OutlineService.Parse("Widget.cs", source));
    }

    [Theory]
    [InlineData("if (ready)")]
    [InlineData("} else if (ready) {")]
    [InlineData("foreach (var item in items)")]
    [InlineData("using (var stream = Open())")]
    [InlineData("Console.WriteLine(value);")]
    [InlineData("throw new InvalidOperationException(\"だめ\");")]
    [InlineData("await RunAsync(token);")]
    [InlineData("return Compute(value);")]
    [InlineData("[Theory, InlineData(1)]")]
    [InlineData("var widget = new Widget(scale);")]
    [InlineData(".Where(item => item.Ready)")]
    [InlineData("#region 表示")]
    public void ControlFlowAndCallsAreNotDeclarations(string line)
    {
        var source = "public class Widget\n{\n    " + line + "\n}\n";

        Assert.Equal([new(1, "Widget", 1)], OutlineService.Parse("Widget.cs", source));
    }

    [Fact]
    public void BracesInsideStringsAndCommentsDoNotShiftTheDepth()
    {
        const string source = """
            public class Widget
            {
                public string Pattern => "{{{";

                // } これも数えない
                public void Render()
                {
                }
            }
            """;

        var items = OutlineService.Parse("Widget.cs", source);

        Assert.Equal([new(1, "Widget", 1), new(2, "Pattern", 3), new(2, "Render", 6)], items);
    }

    [Fact]
    public void BracesInsideEscapedStringsAndCharLiteralsDoNotShiftTheDepth()
    {
        const string source = """
            public class Widget
            {
                public char Open => '{';
                public string Quote => "\"{";
                public void Render()
                {
                }
            }
            """;

        var items = OutlineService.Parse("Widget.cs", source);

        Assert.Equal([new(1, "Widget", 1), new(2, "Open", 3), new(2, "Quote", 4), new(2, "Render", 5)], items);
    }

    [Fact]
    public void BracesInsideABlockCommentThatSpansLinesDoNotShiftTheDepth()
    {
        const string source = """
            public class Widget
            {
                /* ここから
                   } 数えない {
                   ここまで */
                public void Render()
                {
                }
            }
            """;

        var items = OutlineService.Parse("Widget.cs", source);

        Assert.Equal([new(1, "Widget", 1), new(2, "Render", 6)], items);
    }

    [Fact]
    public void DeeplyNestedDeclarationsStopAtLevelSix()
    {
        var source = string.Concat(Enumerable.Range(0, 8).Select(index => $"class C{index}\n{{\n"));

        var items = OutlineService.Parse("Deep.cs", source);

        Assert.Equal([1, 2, 3, 4, 5, 6, 6, 6], items.Select(item => item.Level));
    }

    [Fact]
    public void AnUnmatchedClosingBraceDoesNotMakeTheDepthNegative()
    {
        var items = OutlineService.Parse("Widget.cs", "}\nclass Widget\n{\n}\n");

        Assert.Equal([new(1, "Widget", 2)], items);
    }

    [Fact]
    public void ScriptLanguagesReadFunctionsAsMembers()
    {
        var items = OutlineService.Parse("render.ts", "export function render(scale) {\n}\n");

        Assert.Equal([new(1, "render", 1)], items);
    }

    // ===== 対応しない入力 =====

    [Fact]
    public void UnsupportedExtensionsReturnNothing()
    {
        Assert.False(OutlineService.IsSupported("readme.txt"));
        Assert.Empty(OutlineService.Parse("readme.txt", "# これは見出しではない\n"));
    }

    [Fact]
    public void UntitledDocumentsAreUnsupported()
    {
        Assert.False(OutlineService.IsSupported(null));
        Assert.Empty(OutlineService.Parse(null, "# 見出し\n"));
    }

    [Fact]
    public void EmptyTextReturnsNothing()
    {
        Assert.Empty(OutlineService.Parse("notes.md", string.Empty));
        Assert.Empty(OutlineService.Parse("notes.md", null));
    }

    // ===== 上限 =====

    [Fact]
    public void TooManyHeadingsAreCutOffAtTheLimit()
    {
        var source = string.Join('\n', Enumerable.Range(0, OutlineService.MaximumItems + 50).Select(i => $"# 見出し {i}"));

        Assert.Equal(OutlineService.MaximumItems, OutlineService.Parse("notes.md", source).Count);
    }

    /// <summary>前書き・コードの柵・Setext を飛ばしたうえで、先頭から 2000 件を残す。</summary>
    [Fact]
    public void MarkdownKeepsTheFirstTwoThousandHeadingsAfterFrontMatterAndFences()
    {
        var text = "---\r\ntitle: front matter\r\n---\r\n```\r\n# ignored\r\n```\r\nsetext\r\n======\r\n"
            + string.Concat(Enumerable.Range(0, 50_000).Select(index => $"# Item{index}\r\n"));

        var items = OutlineService.Parse("outline.md", text);

        Assert.Equal(
            (OutlineService.MaximumItems, new OutlineItem(1, "setext", 7), new OutlineItem(1, "Item1998", 2007)),
            (items.Count, items[0], items[^1]));
    }

    [Fact]
    public void BraceLanguagesKeepTheFirstTwoThousandDeclarationsAfterABlockComment()
    {
        var text = "/* class Ignored {} */\r\n"
            + string.Concat(Enumerable.Range(0, 50_000).Select(index => $"class Item{index} {{}}\r\n"));

        var items = OutlineService.Parse("outline.cs", text);

        Assert.Equal(
            (OutlineService.MaximumItems, new OutlineItem(1, "Item0", 2), new OutlineItem(1, "Item1999", 2001)),
            (items.Count, items[0], items[^1]));
    }

    [Fact]
    public void AnUnclosedFrontMatterDoesNotHideTheHeadingsThatFollow()
    {
        var text = "---\r\ntitle: unclosed\r\n"
            + string.Concat(Enumerable.Range(0, 50_000).Select(index => $"# Item{index}\r\n"));

        var items = OutlineService.Parse("outline.md", text);

        Assert.Equal(
            (OutlineService.MaximumItems, new OutlineItem(1, "Item0", 3), new OutlineItem(1, "Item1999", 2002)),
            (items.Count, items[0], items[^1]));
    }
}
