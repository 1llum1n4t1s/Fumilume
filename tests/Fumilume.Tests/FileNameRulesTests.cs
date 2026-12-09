using Fumilume.Services;

namespace Fumilume.Tests;

/// <summary>
/// 名前の検証（Validate / HasInvalidChar）と file URI への変換（ToFileUri / EscapeNonAscii）。
/// 認知的複雑度が 5 を超える関数だけを対象にする。
/// </summary>
public sealed class FileNameRulesTests
{
    private const string EmptyMessage = "ファイル名またはフォルダ名を入力してください。";

    [Theory]
    [InlineData("memo.txt")]
    [InlineData("日本語 の名前.md")]
    [InlineData("a.b.c")]
    [InlineData(".gitignore")]
    [InlineData("CONSOLE.txt")]
    [InlineData("COM10")]
    [InlineData("  trimmed.txt  ")]
    public void WindowsRulesAcceptOrdinaryNames(string name)
        => Assert.Null(FileNameRules.Validate(name, windowsRules: true));

    [Theory]
    [InlineData("", EmptyMessage)]
    [InlineData("   ", EmptyMessage)]
    public void WindowsRulesAskForAnEmptyName(string name, string expected)
        => Assert.Equal(expected, FileNameRules.Validate(name, windowsRules: true));

    [Theory]
    [InlineData(".", ".")]
    [InlineData("..", "..")]
    [InlineData("a/b", "a/b")]
    [InlineData("a\\b", "a\\b")]
    [InlineData("a:b", "a:b")]
    [InlineData("a*b", "a*b")]
    [InlineData("a?b", "a?b")]
    [InlineData("a\"b", "a\"b")]
    [InlineData("a<b", "a<b")]
    [InlineData("a>b", "a>b")]
    [InlineData("a|b", "a|b")]
    [InlineData("a\tb", "a\tb")]
    [InlineData("a\0b", "a\0b")]
    [InlineData("name.", "name.")]
    [InlineData("name. ", "name.")]
    [InlineData("CON", "CON")]
    [InlineData("con", "con")]
    [InlineData("Nul.txt", "Nul.txt")]
    [InlineData("COM1.log", "COM1.log")]
    [InlineData("LPT9", "LPT9")]
    [InlineData("AUX .txt", "AUX .txt")]
    [InlineData("  CON  ", "CON")]
    public void WindowsRulesRejectInvalidNames(string name, string nameInMessage)
        => Assert.Equal(
            $"「{nameInMessage}」はファイル名またはフォルダ名として使えません。別の名前を指定してください。",
            FileNameRules.Validate(name, windowsRules: true));

    [Theory]
    [InlineData("a*b?.txt")]
    [InlineData("CON")]
    [InlineData("name.")]
    [InlineData("a|b")]
    [InlineData("a\\b")]
    public void MacRulesOnlyRejectWhatTheOsRejects(string name)
        => Assert.Null(FileNameRules.Validate(name, windowsRules: false));

    [Theory]
    [InlineData("", EmptyMessage)]
    [InlineData(".", "「.」はファイル名またはフォルダ名として使えません。別の名前を指定してください。")]
    [InlineData("..", "「..」はファイル名またはフォルダ名として使えません。別の名前を指定してください。")]
    [InlineData("a/b", "「a/b」はファイル名またはフォルダ名として使えません。別の名前を指定してください。")]
    [InlineData("a:b", "「a:b」はファイル名またはフォルダ名として使えません。別の名前を指定してください。")]
    [InlineData("a\0b", "「a\0b」はファイル名またはフォルダ名として使えません。別の名前を指定してください。")]
    public void MacRulesRejectSlashColonControlCharactersAndEmpty(string name, string expected)
        => Assert.Equal(expected, FileNameRules.Validate(name, windowsRules: false));

    [Fact]
    public void TheExistsMessageNamesTheTakenItem()
        => Assert.Equal(
            "「x」というファイルまたはフォルダは、この場所に既にあります。別の名前を指定してください。",
            FileNameRules.ExistsMessage("x"));

    [Fact]
    public void ToFileUriEscapesSpecialCharactersInLocalPaths()
    {
        Assert.Equal("file:///C:/a%20b/%23x%25y.txt", FileNameRules.ToFileUri(@"C:\a b\#x%y.txt"));
    }

    [Fact]
    public void ToFileUriEscapesNonAsciiAsUtf8()
    {
        Assert.Equal("file:///C:/%E6%97%A5%E6%9C%AC/%E3%83%A1%E3%83%A2.txt", FileNameRules.ToFileUri(@"C:\日本\メモ.txt"));
    }

    [Fact]
    public void ToFileUriEscapesACharacterOutsideTheBasicPlaneAsOneFourByteSequence()
    {
        Assert.Equal("file:///C:/%F0%9F%98%80.txt", FileNameRules.ToFileUri("C:\\\U0001F600.txt"));
    }

    [Fact]
    public void ToFileUriKeepsUncHostAndEscapesTheRest()
    {
        Assert.Equal("file://server/share/a%20b/%E3%83%A1%E3%83%A2.txt", FileNameRules.ToFileUri(@"\\server\share\a b\メモ.txt"));
    }

    [Fact]
    public void ToFileUriRejectsRelativePaths()
        => Assert.Null(FileNameRules.ToFileUri(@"a\b.txt"));
}
