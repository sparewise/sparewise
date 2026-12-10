using DevStorage.Core.Locations;

namespace DevStorage.Tests;

/// <summary>
/// The explanations are what a non-technical user trusts, so they are held to
/// the same rules as the delete engine rather than reviewed by eye.
/// </summary>
public sealed class PlainLanguageTests
{
    [Fact]
    public void Every_location_on_every_system_is_explained()
    {
        var missing = EveryTable.Rows.Where(l => PlainLanguage.For(l.Id) is null).Select(l => l.Id).Distinct().ToList();

        Assert.True(missing.Count == 0, $"No plain explanation for: {string.Join(", ", missing)}");
    }

    [Fact]
    public void Only_what_rebuilds_by_itself_is_called_safe_to_clear()
    {
        // The words must never promise more than the delete rules allow, nor
        // hide a genuinely safe win.
        foreach (var location in EveryTable.Rows)
        {
            var saysSafe = PlainLanguage.For(location.Id)!.StartsWith(PlainLanguage.SafePrefix, StringComparison.Ordinal);
            Assert.True(saysSafe == location.RegeneratesAutomatically,
                $"{location.Id}: says safe = {saysSafe}, rebuilds by itself = {location.RegeneratesAutomatically}");
        }
    }

    [Fact]
    public void No_explanation_names_a_location_that_does_not_exist()
    {
        var known = EveryTable.Rows.Select(l => l.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);

        var orphans = PlainLanguage.Ids.Where(id => !known.Contains(id)).ToList();

        Assert.True(orphans.Count == 0, $"Explained but not in any table: {string.Join(", ", orphans)}");
    }

    [Fact]
    public void Explanations_stay_short_and_free_of_jargon()
    {
        // One or two sentences a non-developer can read at a glance.
        string[] jargon = ["rm -rf", "rmdir", "regenerat", "artifact", "reparse", "%"];

        foreach (var id in PlainLanguage.Ids)
        {
            var text = PlainLanguage.For(id)!;
            Assert.True(text.Length <= 140, $"{id} is {text.Length} characters.");
            foreach (var word in jargon)
                Assert.DoesNotContain(word, text, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void Runtime_wsl_distributions_are_explained_and_never_called_safe()
    {
        var text = PlainLanguage.For("wsl-ubuntu");

        Assert.NotNull(text);
        Assert.False(text!.StartsWith(PlainLanguage.SafePrefix, StringComparison.Ordinal));
    }
}
