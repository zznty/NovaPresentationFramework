namespace Nova.Hunspell.Tests;

public sealed class HunspellSpellCheckerTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("nova-hunspell-").FullName;

    public void Dispose()
    {
        Directory.Delete(_dir, recursive: true);
    }

    [Fact]
    public void Load_SpellAndSuggest_WithFixtureDictionary()
    {
        WriteDictionary(out string affix, out string dic);

        using HunspellSpellChecker? dictionary = HunspellSpellChecker.TryLoad(affix, dic);
        Assert.NotNull(dictionary);
        if (dictionary is null)
        {
            return;
        }

        Assert.True(dictionary.Spell("hello"));
        Assert.True(dictionary.Spell("Hello")); // case-insensitive check
        Assert.False(dictionary.Spell("helo"));
        Assert.False(dictionary.Spell("zzzz"));

        IReadOnlyList<string> suggestions = dictionary.Suggest("helo");
        Assert.Contains("hello", suggestions);
    }

    [Fact]
    public void TryLoad_MissingFiles_ReturnsNull()
    {
        using HunspellSpellChecker? dictionary = HunspellSpellChecker.TryLoad(
            Path.Combine(_dir, "missing.aff"),
            Path.Combine(_dir, "missing.dic"));
        Assert.Null(dictionary);
    }

    [Fact]
    public void Suggest_MisspelledWord_ReturnsCorrectionsWithoutCrash()
    {
        WriteDictionary(out string affix, out string dic);
        using HunspellSpellChecker? dictionary = HunspellSpellChecker.TryLoad(affix, dic);
        Assert.NotNull(dictionary);

        IReadOnlyList<string> suggestions = dictionary!.Suggest("wrold");
        Assert.Contains("world", suggestions);
    }

    [Fact]
    public void AddAndRemove_UpdatesRuntimeDictionary()
    {
        WriteDictionary(out string affix, out string dic);
        using HunspellSpellChecker? dictionary = HunspellSpellChecker.TryLoad(affix, dic);
        Assert.NotNull(dictionary);

        Assert.False(dictionary!.Spell("novawpf"));
        Assert.True(dictionary.Add("novawpf"));
        Assert.True(dictionary.Spell("novawpf"));
        Assert.True(dictionary.Remove("novawpf"));
        Assert.False(dictionary.Spell("novawpf"));
    }

    [Fact]
    public void TryLocate_FindsDictionaryUnderXdgDataHome()
    {
        string xdgRoot = Path.Combine(_dir, "xdg");
        string hunspellDir = Path.Combine(xdgRoot, "hunspell");
        Directory.CreateDirectory(hunspellDir);
        File.WriteAllText(Path.Combine(hunspellDir, "xx_ZZ.aff"), "SET UTF-8\n");
        File.WriteAllText(Path.Combine(hunspellDir, "xx_ZZ.dic"), "1\nhello\n");

        string? prev = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
        Environment.SetEnvironmentVariable("XDG_DATA_HOME", xdgRoot);
        try
        {
            Assert.True(HunspellDictionaryLocator.TryLocate("xx-ZZ", out string? aff, out string? dic));
            Assert.EndsWith("xx_ZZ.aff", aff, StringComparison.Ordinal);
            Assert.EndsWith("xx_ZZ.dic", dic, StringComparison.Ordinal);
        }
        finally
        {
            Environment.SetEnvironmentVariable("XDG_DATA_HOME", prev);
        }
    }

    private void WriteDictionary(out string affixPath, out string dictionaryPath)
    {
        affixPath = Path.Combine(_dir, "test.aff");
        dictionaryPath = Path.Combine(_dir, "test.dic");
        File.WriteAllText(affixPath, "SET UTF-8\nTRY abcdefghijklmnopqrstuvwxyz\n");
        File.WriteAllText(dictionaryPath, "3\nhello\nworld\ntest\n");
    }
}
