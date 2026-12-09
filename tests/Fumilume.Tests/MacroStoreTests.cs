using Fumilume.Services;

namespace Fumilume.Tests;

/// <summary>
/// 保存したマクロの読み書き。読み込みは常に成功し、壊れた保存は「マクロ無し」として扱う。
/// 実ファイルは隔離した保存先（<see cref="TemporaryStorage"/>）の macros.json だけを使う。
/// </summary>
public sealed class MacroStoreTests
{
    private static string LibraryFile(TemporaryStorage storage) => Path.Combine(storage.Path, "macros.json");

    [Fact]
    public void ALibraryThatWasNeverSavedReadsAsNoMacros()
    {
        using var storage = new TemporaryStorage();

        Assert.Empty(MacroStore.Load().Macros);
    }

    [Fact]
    public void AValidLibraryComesBackWithItsStepsInOrder()
    {
        using var storage = new TemporaryStorage();
        var library = new MacroLibrary
        {
            Macros =
            [
                new KeyboardMacro
                {
                    Name = "囲む",
                    Steps =
                    [
                        new MacroStep { Kind = MacroStepKind.InsertText, Text = "「" },
                        new MacroStep { Kind = MacroStepKind.MoveCaret, Motion = MacroMotion.LineEnd },
                    ],
                },
            ],
        };
        Assert.True(MacroStore.Save(library));

        var loaded = Assert.Single(MacroStore.Load().Macros);

        Assert.Equal("囲む", loaded.Name);
        Assert.Equal(
            [(MacroStepKind.InsertText, "「", MacroMotion.CharacterLeft), (MacroStepKind.MoveCaret, string.Empty, MacroMotion.LineEnd)],
            loaded.Steps.Select(step => (step.Kind, step.Text, step.Motion)));
    }

    /// <summary>JSON として読めない・形が違う・null を含む保存は、一部だけ拾わずライブラリ全体を捨てる。</summary>
    [Theory]
    [InlineData("{ これは JSON ではない")]
    [InlineData("null")]
    [InlineData("{\"Macros\":null}")]
    [InlineData("{\"Macros\":[null]}")]
    [InlineData("{\"Macros\":[{\"Name\":\"破損\",\"Steps\":null}]}")]
    [InlineData("{\"Macros\":[{\"Name\":\"破損\",\"Steps\":[null]}]}")]
    [InlineData("{\"Macros\":[{\"Name\":\"破損\",\"Steps\":[{\"Kind\":\"InsertText\",\"Text\":null}]}]}")]
    [InlineData("{\"Macros\":[{\"Name\":\"途中まで有効\",\"Steps\":[{\"Kind\":\"InsertText\",\"Text\":\"混入\"}]},{\"Name\":\"破損\",\"Steps\":[null]}]}")]
    [InlineData("{\"Macros\":{}}")]
    [InlineData("{\"Macros\":[{\"Name\":\"破損\",\"Steps\":{}}]}")]
    public void ABrokenLibraryReadsAsNoMacros(string json)
    {
        using var storage = new TemporaryStorage();
        File.WriteAllText(LibraryFile(storage), json);

        Assert.Empty(MacroStore.Load().Macros);
    }

    [Fact]
    public void ReadingABrokenLibraryDoesNotRewriteTheFile()
    {
        using var storage = new TemporaryStorage();
        File.WriteAllText(LibraryFile(storage), "{\"Macros\":[null]}");

        MacroStore.Load();

        Assert.Equal("{\"Macros\":[null]}", File.ReadAllText(LibraryFile(storage)));
    }

    /// <summary>名前が空のものと上限を超えた分は読んだ時点で落とし、落とした側の壊れた手は検証しない。</summary>
    [Fact]
    public void BlankNamesAndMacrosBeyondTheLimitAreDroppedBeforeTheirStepsAreChecked()
    {
        using var storage = new TemporaryStorage();
        var macros = new List<KeyboardMacro>
        {
            new() { Name = " ", Steps = null! },
            new() { Name = null! },
        };
        for (var index = 0; index < MacroStore.MaximumMacros + 2; index++)
        {
            macros.Add(new KeyboardMacro
            {
                Name = $"保存{index:D2}",
                Steps = index >= MacroStore.MaximumMacros
                    ? null!
                    : [new MacroStep { Kind = MacroStepKind.InsertText, Text = "復元" },
                        new MacroStep { Kind = MacroStepKind.FindNext, Text = null! }],
            });
        }

        Assert.True(MacroStore.Save(new MacroLibrary { Macros = macros }));

        var names = MacroStore.Load().Macros.Select(macro => macro.Name).ToArray();

        Assert.Equal(
            Enumerable.Range(0, MacroStore.MaximumMacros).Select(index => $"保存{index:D2}"),
            names);
    }

    [Fact]
    public void SavingTheSameLibraryTwiceLeavesTheSameFile()
    {
        using var storage = new TemporaryStorage();
        var library = new MacroLibrary
        {
            Macros = [new KeyboardMacro { Name = "同じ", Steps = [new MacroStep { Kind = MacroStepKind.InsertText, Text = "x" }] }],
        };
        Assert.True(MacroStore.Save(library));
        var first = File.ReadAllText(LibraryFile(storage));

        var savedAgain = MacroStore.Save(library);

        Assert.True(savedAgain);
        Assert.Equal(first, File.ReadAllText(LibraryFile(storage)));
    }

    /// <summary>保存先が使えなくても例外にせず、保存できなかったことだけを返す。</summary>
    [Fact]
    public void SavingFailsQuietlyWhenTheStorageFolderIsNotAFolder()
    {
        using var storage = new TemporaryStorage();
        var blocker = Path.Combine(storage.Path, "not-a-folder");
        File.WriteAllText(blocker, "ファイル");
        AppStoragePaths.OverrideDirectory(blocker);

        var saved = MacroStore.Save(new MacroLibrary());

        Assert.False(saved);
    }
}
