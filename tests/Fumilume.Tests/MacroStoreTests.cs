using Fumilume.Services;

namespace Fumilume.Tests;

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

    [Theory]
    [InlineData("{ これは JSON ではない")]
    [InlineData("null")]
    [InlineData("{\"Macros\":null}")]
    [InlineData("{\"Macros\":[null]}")]
    [InlineData("{\"Macros\":[{\"Name\":\"破損\",\"Steps\":null}]}")]
    [InlineData("{\"Macros\":[{\"Name\":\"破損\",\"Steps\":[null]}]}")]
    [InlineData("{\"Macros\":[{\"Name\":\"破損\",\"Steps\":[{\"Kind\":\"InsertText\",\"Text\":null}]}]}")]
    [InlineData("{\"Macros\":[{\"Name\":\"途中まで有効\",\"Steps\":[{\"Kind\":\"InsertText\",\"Text\":\"混入\"}]},{\"Name\":\"破損\",\"Steps\":[null]}]}")]
    [InlineData("{\"Macros\":[{\"Name\":\"破損\",\"Steps\":[{\"Kind\":99}]}]}")]
    [InlineData("{\"Macros\":[{\"Name\":\"破損\",\"Steps\":[{\"Kind\":\"MoveCaret\",\"Motion\":99}]}]}")]
    [InlineData("{\"Macros\":[{\"Name\":\"破損\",\"Steps\":[{\"Kind\":\"Command\",\"Command\":9999}]}]}")]
    [InlineData("{\"Macros\":{}}")]
    [InlineData("{\"Macros\":[{\"Name\":\"破損\",\"Steps\":{}}]}")]
    public void ABrokenLibraryReadsAsNoMacros(string json)
    {
        using var storage = new TemporaryStorage();
        File.WriteAllText(LibraryFile(storage), json);

        Assert.Empty(MacroStore.Load().Macros);
    }

    private static MacroLibrary LibraryOf(string name)
        => new() { Macros = [new KeyboardMacro { Name = name }] };

    [Fact]
    public void ABrokenLibraryIsRecoveredFromTheBackupAndKeptAside()
    {
        using var storage = new TemporaryStorage();
        Assert.True(MacroStore.Save(LibraryOf("first")));
        Assert.True(MacroStore.Save(LibraryOf("second")));
        File.WriteAllText(LibraryFile(storage), "broken");

        var recovered = MacroStore.Load();

        Assert.Equal("first", Assert.Single(recovered.Macros).Name);
        Assert.True(MacroStore.Save(recovered));
        Assert.Equal("broken", File.ReadAllText(LibraryFile(storage) + ".broken"));
        File.WriteAllText(LibraryFile(storage), "broken again");
        Assert.Equal("first", Assert.Single(MacroStore.Load().Macros).Name);
        Assert.True(MacroStore.Save(LibraryOf("third")));
        Assert.Equal("broken", File.ReadAllText(LibraryFile(storage) + ".broken"));
        Assert.Equal("broken again", File.ReadAllText(LibraryFile(storage) + ".broken2"));
    }

    [Fact]
    public void SavingFailsWhenTheBrokenLibraryCannotBeKeptAside()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "共有違反でコピーを失敗させるのは Windows のみ。");
        using var storage = new TemporaryStorage();
        File.WriteAllText(LibraryFile(storage), "broken");
        using (new FileStream(LibraryFile(storage), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.False(MacroStore.Save(LibraryOf("new")));
        }

        Assert.Equal("broken", File.ReadAllText(LibraryFile(storage)));
    }

    [Fact]
    public void ReadingABrokenLibraryDoesNotRewriteTheFile()
    {
        using var storage = new TemporaryStorage();
        File.WriteAllText(LibraryFile(storage), "{\"Macros\":[null]}");

        MacroStore.Load();

        Assert.Equal("{\"Macros\":[null]}", File.ReadAllText(LibraryFile(storage)));
    }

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

    [Theory]
    [InlineData("none", "none")]
    [InlineData("none", "valid")]
    [InlineData("none", "broken")]
    [InlineData("valid", "none")]
    [InlineData("valid", "valid")]
    [InlineData("valid", "broken")]
    [InlineData("broken", "none")]
    [InlineData("broken", "valid")]
    [InlineData("broken", "broken")]
    [InlineData("empty", "valid")]
    public void EveryLibraryAndBackupCombinationKeepsItsContents(string main, string backup)
    {
        using var storage = new TemporaryStorage();
        var path = LibraryFile(storage);
        Write(path, main, "main");
        Write(path + ".bak", backup, "backup");

        var loaded = MacroStore.Load();

        var expected = main switch
        {
            "valid" => "main",
            "empty" => null,
            _ => backup == "valid" ? "backup" : null,
        };
        Assert.Equal(expected, loaded.Macros.SingleOrDefault()?.Name);
        loaded.Macros.Add(LibraryOf("added").Macros[0]);
        Assert.True(MacroStore.Save(loaded));
        var remaining = string.Concat(Directory.EnumerateFiles(storage.Path).Select(File.ReadAllText));
        Assert.Contains("added", remaining, StringComparison.Ordinal);
        if (expected is not null)
        {
            Assert.Contains(expected, MacroStore.Load().Macros.Select(macro => macro.Name));
        }

        if (main == "broken")
        {
            Assert.Contains("broken-main", remaining, StringComparison.Ordinal);
        }

        if (backup == "broken")
        {
            Assert.Contains("broken-backup", remaining, StringComparison.Ordinal);
        }
    }

    private static void Write(string path, string kind, string name)
    {
        if (kind == "none")
        {
            return;
        }

        if (kind == "broken")
        {
            File.WriteAllText(path, "{ broken-" + name);
            return;
        }

        var directory = Path.GetDirectoryName(path)!;
        var current = LibraryFile(directory);
        var previous = File.Exists(current) ? File.ReadAllBytes(current) : null;
        File.Delete(current);
        Assert.True(MacroStore.Save(kind == "empty" ? new MacroLibrary() : LibraryOf(name)));
        File.Move(current, path, overwrite: true);
        if (previous is not null && path != current)
        {
            File.WriteAllBytes(current, previous);
        }
    }

    private static string LibraryFile(string directory) => Path.Combine(directory, "macros.json");
}
