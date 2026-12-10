using DevStorage.App;

namespace DevStorage.Tests;

/// <summary>Spot checks against the Unicode CLDR plural rules for whole numbers.</summary>
public sealed class PluralRulesTests
{
    [Theory]
    [InlineData("en", 0, "other")] [InlineData("en", 1, "one")] [InlineData("en", 2, "other")]
    [InlineData("pl", 1, "one")] [InlineData("pl", 2, "few")] [InlineData("pl", 5, "many")] [InlineData("pl", 12, "many")]
    [InlineData("pl", 22, "few")] [InlineData("pl", 21, "many")] [InlineData("pl", 112, "many")] [InlineData("pl", 0, "many")]
    [InlineData("ru", 1, "one")] [InlineData("ru", 21, "one")] [InlineData("ru", 11, "many")] [InlineData("ru", 3, "few")]
    [InlineData("uk", 101, "one")] [InlineData("uk", 14, "many")] [InlineData("uk", 24, "few")]
    [InlineData("cs", 1, "one")] [InlineData("cs", 4, "few")] [InlineData("cs", 5, "other")]
    [InlineData("ar", 0, "zero")] [InlineData("ar", 2, "two")] [InlineData("ar", 7, "few")] [InlineData("ar", 11, "many")]
    [InlineData("ar", 100, "other")] [InlineData("ar", 103, "few")]
    [InlineData("fr", 0, "one")] [InlineData("fr", 1, "one")] [InlineData("fr", 2, "other")]
    [InlineData("he", 1, "one")] [InlineData("he", 2, "two")] [InlineData("he", 3, "other")] [InlineData("he", 20, "other")]
    [InlineData("fa", 0, "one")] [InlineData("fa", 1, "one")] [InlineData("fa", 2, "other")]
    [InlineData("ja", 1, "other")] [InlineData("zh-Hant", 5, "other")]
    public void Counts_take_the_CLDR_form(string language, long n, string expected) =>
        Assert.Equal(expected, PluralRules.Category(language, n));
}
