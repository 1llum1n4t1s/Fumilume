using Fumilume.Services;

namespace Fumilume.Tests;

// sakura エディタの「変換系」コマンド相当の変換規則。関数ごとにクラスを分ける。
// 濁点の分解・合成と桁位置を保ったタブ変換は取り違えやすいので、境界を先に固定しておく。
// cccc 基準（max 5 以下）の関数は既存の例だけを残し、新しい例は足していない（ToFullWidthKatakana・TabToSpace・SpaceToTab は基準を超える）。

public sealed class ToHalfWidthAlphanumericTests
{
    [Theory]
    [InlineData("ＡＢＣ１２３", "ABC123")]
    [InlineData("！？＃", "!?#")]
    [InlineData("　", " ")]
    public void FullWidthAlphanumericBecomesHalfWidth(string input, string expected)
        => Assert.Equal(expected, TextTransforms.ToHalfWidthAlphanumeric(input));
}

public sealed class ToFullWidthAlphanumericTests
{
    [Theory]
    [InlineData("ABC123", "ＡＢＣ１２３")]
    [InlineData(" ", "　")]
    public void HalfWidthAlphanumericBecomesFullWidth(string input, string expected)
        => Assert.Equal(expected, TextTransforms.ToFullWidthAlphanumeric(input));
}

public sealed class ToHalfWidthKatakanaTests
{
    [Theory]
    [InlineData("アイウ", "ｱｲｳ")]
    [InlineData("ガギグ", "ｶﾞｷﾞｸﾞ")]
    [InlineData("パピプ", "ﾊﾟﾋﾟﾌﾟ")]
    [InlineData("ヴ", "ｳﾞ")]
    public void FullWidthKatakanaSplitsVoicedMarks(string input, string expected)
        => Assert.Equal(expected, TextTransforms.ToHalfWidthKatakana(input));
}

public sealed class ToFullWidthKatakanaTests
{
    [Theory]
    [InlineData("ｱｲｳ", "アイウ")]
    [InlineData("ｶﾞｷﾞｸﾞ", "ガギグ")]
    [InlineData("ﾊﾟﾋﾟﾌﾟ", "パピプ")]
    [InlineData("｡｢｣､･", "。「」、・")]
    public void HalfWidthKatakanaCombinesVoicedMarks(string input, string expected)
        => Assert.Equal(expected, TextTransforms.ToFullWidthKatakana(input));

    /// <summary>濁点が付かない字の後ろに濁点が来ても、勝手に食べずそのまま残す。</summary>
    [Fact]
    public void AVoicedMarkAfterALetterThatTakesNoMarkSurvives()
        => Assert.Equal("ア゛", TextTransforms.ToFullWidthKatakana("ｱﾞ"));

    [Fact]
    public void ASemiVoicedMarkAfterALetterThatTakesNoMarkSurvives()
        => Assert.Equal("ア゜", TextTransforms.ToFullWidthKatakana("ｱﾟ"));

    [Fact]
    public void AVoicedMarkAloneBecomesTheFullWidthMark()
        => Assert.Equal("゛", TextTransforms.ToFullWidthKatakana("ﾞ"));

    [Fact]
    public void TheVoicedMarkIsConsumedOnlyOnce()
        => Assert.Equal("ガ゛", TextTransforms.ToFullWidthKatakana("ｶﾞﾞ"));

    [Fact]
    public void UVoicedBecomesVu()
        => Assert.Equal("ヴ", TextTransforms.ToFullWidthKatakana("ｳﾞ"));

    [Fact]
    public void ALetterAtTheEndOfTheTextHasNoMarkToCombine()
        => Assert.Equal("カ", TextTransforms.ToFullWidthKatakana("ｶ"));

    [Fact]
    public void CharactersOutsideHalfWidthKatakanaAreKept()
        => Assert.Equal("Aあ漢", TextTransforms.ToFullWidthKatakana("Aあ漢"));

    [Fact]
    public void AnEmptyTextStaysEmpty()
        => Assert.Equal(string.Empty, TextTransforms.ToFullWidthKatakana(string.Empty));
}

public sealed class ToKatakanaTests
{
    [Fact]
    public void HiraganaBecomesKatakana()
        => Assert.Equal("アイウ", TextTransforms.ToKatakana("あいう"));
}

public sealed class ToHiraganaTests
{
    [Fact]
    public void KatakanaBecomesHiragana()
        => Assert.Equal("あいう", TextTransforms.ToHiragana("アイウ"));
}

public sealed class HalfWidthKatakanaToHiraganaTests
{
    [Fact]
    public void HalfWidthKatakanaBecomesHiragana()
        => Assert.Equal("がぎぐ", TextTransforms.HalfWidthKatakanaToHiragana("ｶﾞｷﾞｸﾞ"));
}

public sealed class TabToSpaceTests
{
    /// <summary>タブは「次のタブ位置まで」を埋める。固定幅で置き換えると桁がずれる。</summary>
    [Theory]
    [InlineData("a\tb", "a   b")]
    [InlineData("\tx", "    x")]
    [InlineData("abcd\te", "abcd    e")]
    public void TabExpandsToTheNextTabStop(string input, string expected)
        => Assert.Equal(expected, TextTransforms.TabToSpace(input, 4));

    [Fact]
    public void TheColumnRestartsAfterALineFeed()
        => Assert.Equal("ab\n    x", TextTransforms.TabToSpace("ab\n\tx", 4));

    [Fact]
    public void TheColumnRestartsAfterACarriageReturn()
        => Assert.Equal("ab\r    x", TextTransforms.TabToSpace("ab\r\tx", 4));

    [Fact]
    public void ATabWidthBelowOneIsTreatedAsOne()
        => Assert.Equal("a b", TextTransforms.TabToSpace("a\tb", 0));

    [Fact]
    public void AnEmptyTextStaysEmpty()
        => Assert.Equal(string.Empty, TextTransforms.TabToSpace(string.Empty, 4));

    [Fact]
    public void ATextWithoutTabsStaysAsItIs()
        => Assert.Equal("a b", TextTransforms.TabToSpace("a b", 4));
}

public sealed class SpaceToTabTests
{
    [Theory]
    [InlineData("a   b", "a\tb")]
    [InlineData("a b", "a b")] // 語間の 1 個は畳まない
    public void SpacesCollapseOnlyOnTabStops(string input, string expected)
        => Assert.Equal(expected, TextTransforms.SpaceToTab(input, 4));

    [Fact]
    public void FullTabWidthOfLeadingSpacesBecomesOneTab()
        => Assert.Equal("\tx", TextTransforms.SpaceToTab("    x", 4));

    [Fact]
    public void TwoSpacesThatReachATabStopBecomeOneTab()
        => Assert.Equal("ab\tc", TextTransforms.SpaceToTab("ab  c", 4));

    [Fact]
    public void SpacesThatDoNotReachATabStopStay()
        => Assert.Equal("a  b", TextTransforms.SpaceToTab("a  b", 4));

    [Fact]
    public void ASingleSpaceThatLandsOnATabStopStays()
        => Assert.Equal("abc d", TextTransforms.SpaceToTab("abc d", 4));

    [Fact]
    public void TrailingSpacesBeforeTheNextTabStopStay()
        => Assert.Equal("a  ", TextTransforms.SpaceToTab("a  ", 4));

    [Fact]
    public void TrailingSpacesReachingATabStopBecomeATab()
        => Assert.Equal("ab\t", TextTransforms.SpaceToTab("ab  ", 4));

    [Fact]
    public void TheColumnRestartsAfterALineBreak()
        => Assert.Equal("ab\r\n\tx", TextTransforms.SpaceToTab("ab\r\n    x", 4));

    [Fact]
    public void AnExistingTabAdvancesTheColumnToTheNextTabStop()
        => Assert.Equal("\t\tx", TextTransforms.SpaceToTab("\t    x", 4));

    [Fact]
    public void SpacesAfterATabThatDoNotReachTheNextStopStay()
        => Assert.Equal("\t   x", TextTransforms.SpaceToTab("\t   x", 4));

    [Fact]
    public void ATabWidthOfTwoCollapsesPairsOfSpaces()
        => Assert.Equal("ab\tc", TextTransforms.SpaceToTab("ab  c", 2));

    [Fact]
    public void ATabWidthBelowOneIsTreatedAsOne()
        => Assert.Equal("a  b", TextTransforms.SpaceToTab("a  b", 0));

    [Fact]
    public void AnEmptyTextStaysEmpty()
        => Assert.Equal(string.Empty, TextTransforms.SpaceToTab(string.Empty, 4));

    [Fact]
    public void TabsAndSpacesRoundTripOnTheTabStops()
    {
        const string source = "if\tx:\n\t\treturn";
        var expanded = TextTransforms.TabToSpace(source, 4);

        Assert.Equal(source, TextTransforms.SpaceToTab(expanded, 4));
    }
}

public sealed class TrimLineStartsTests
{
    [Fact]
    public void LeadingBlanksOfEveryLineAreRemoved()
        => Assert.Equal("a\nb", TextTransforms.TrimLineStarts("  a\n\tb"));
}

public sealed class TrimLineEndsTests
{
    [Fact]
    public void TrailingBlanksOfEveryLineAreRemoved()
        => Assert.Equal("a\nb", TextTransforms.TrimLineEnds("a  \nb\t"));
}

public sealed class SortLinesTests
{
    [Fact]
    public void LinesAreOrderedAscending()
        => Assert.Equal("a\nb\nc", TextTransforms.SortLines("c\na\nb", descending: false));

    [Fact]
    public void LinesAreOrderedDescending()
        => Assert.Equal("c\nb\na", TextTransforms.SortLines("c\na\nb", descending: true));

    [Fact]
    public void TheTrailingNewLineIsKept()
        => Assert.Equal("a\nb\n", TextTransforms.SortLines("b\na\n", descending: false));

    [Fact]
    public void ACrLfDocumentKeepsItsNewLine()
        => Assert.Equal("a\r\nb", TextTransforms.SortLines("b\r\na", descending: false));
}

public sealed class MergeLinesTests
{
    /// <summary>sakura の F_MERGE と同じく、直前の行と同じ行だけを落とす（全体の重複ではない）。</summary>
    [Fact]
    public void OnlyConsecutiveDuplicatesAreDropped()
        => Assert.Equal("a\nb\na", TextTransforms.MergeLines("a\na\nb\na"));

    [Fact]
    public void TheTrailingNewLineIsKept()
        => Assert.Equal("a\nb\n", TextTransforms.MergeLines("a\na\nb\n"));
}

public sealed class Base64Tests
{
    [Fact]
    public void EncodedTextDecodesBackToTheOriginal()
        => Assert.Equal("こんにちは", TextTransforms.Base64Decode(TextTransforms.Base64Encode("こんにちは")));

    [Fact]
    public void TextThatIsNotBase64DecodesToNull()
        => Assert.Null(TextTransforms.Base64Decode("!!!not base64!!!"));
}

public sealed class UrlEncodingTests
{
    [Fact]
    public void EncodedTextDecodesBackToTheOriginal()
        => Assert.Equal("a b&c=日本語", TextTransforms.UrlDecode(TextTransforms.UrlEncode("a b&c=日本語")));
}
