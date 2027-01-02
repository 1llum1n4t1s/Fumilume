using Fumilume.Services;

namespace Fumilume.Tests;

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
}

public sealed class SpaceToTabTests
{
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
    public void TabsAndSpacesRoundTripOnTheTabStops()
    {
        const string source = "if\tx:\n\t\treturn";
        var expanded = TextTransforms.TabToSpace(source, 4);

        Assert.Equal(source, TextTransforms.SpaceToTab(expanded, 4));
    }
}

public sealed class Base64Tests
{
    [Fact]
    public void EncodedTextDecodesBackToTheOriginal()
        => Assert.Equal("こんにちは", TextTransforms.Base64Decode(TextTransforms.Base64Encode("こんにちは")));
}

public sealed class UrlEncodingTests
{
    [Fact]
    public void EncodedTextDecodesBackToTheOriginal()
        => Assert.Equal("a b&c=日本語", TextTransforms.UrlDecode(TextTransforms.UrlEncode("a b&c=日本語")));
}
