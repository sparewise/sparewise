using DevStorage.Core.Locations;

namespace DevStorage.Tests;

public sealed class SelfCleaningTests
{
    [Fact]
    public void Every_entry_names_a_real_location()
    {
        // Checked against every system's table: an entry may describe a location
        // that only exists on Windows, and the suite also runs on macOS and Linux.
        var known = KnownLocations.Windows.Concat(KnownLocations.MacOS).Concat(KnownLocations.Linux).Select(l => l.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var id in SelfCleaningTable.Ids)
            Assert.True(known.Contains(id), $"'{id}' is in the self-cleaning table but not a known location.");
    }

    [Fact]
    public void Unknown_locations_get_no_claim_at_all()
    {
        // Absent means "not documented", never a guess in either direction.
        Assert.Null(SelfCleaningTable.For("nuget-packages"));
        Assert.Null(SelfCleaningTable.For("no-such-location"));
    }

    [Fact]
    public void Tools_documented_to_never_clean_are_marked_so()
    {
        Assert.Equal(SelfCleaningStatus.NeverCleans, SelfCleaningTable.For("npm-cache")!.Status);
        Assert.Equal(SelfCleaningStatus.CleansItself, SelfCleaningTable.For("cargo-registry")!.Status);
    }

    [Theory]
    [InlineData("go-build-cache", SelfCleaningStatus.CleansItself)]
    [InlineData("sccache", SelfCleaningStatus.CleansItself)]
    [InlineData("composer-cache", SelfCleaningStatus.CleansItself)]
    [InlineData("gradle-wrapper-dists", SelfCleaningStatus.CleansItself)]
    [InlineData("playwright-browsers", SelfCleaningStatus.Partly)]
    [InlineData("bun-cache", SelfCleaningStatus.NeverCleans)]
    [InlineData("conda-pkgs", SelfCleaningStatus.NeverCleans)]
    [InlineData("poetry-cache", SelfCleaningStatus.NeverCleans)]
    [InlineData("deno-cache", SelfCleaningStatus.NeverCleans)]
    [InlineData("rustup-toolchains", SelfCleaningStatus.NeverCleans)]
    public void Newer_caches_carry_their_documented_default(string id, SelfCleaningStatus expected)
    {
        var entry = SelfCleaningTable.For(id);
        Assert.NotNull(entry);
        Assert.Equal(expected, entry!.Status);
        Assert.False(string.IsNullOrWhiteSpace(entry.Detail));
    }
}
