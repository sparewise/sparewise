using DevStorage.Core.History;
using DevStorage.Core.Models;

namespace DevStorage.Tests;

public sealed class RegrowthAdviceTests
{
    private const long GB = 1024L * 1024 * 1024;
    private static readonly DateTime Start = new(2026, 9, 1, 12, 0, 0, DateTimeKind.Utc);

    private static Snapshot At(double day, params (string Id, long Bytes)[] entries) => new()
    {
        TakenAtUtc = Start.AddDays(day),
        Entries = entries.Select(e => new SnapshotEntry { LocationId = e.Id, DisplayName = e.Id, Category = ArtifactCategory.PackageCache, SizeBytes = e.Bytes }).ToList()
    };

    [Fact]
    public void A_cache_full_again_within_a_week_gets_a_lasting_suggestion()
    {
        // 6 GB, cleared, back 2 GB a day: 80% of 6 GB again in 2.4 days.
        var advice = Assert.Single(RegrowthAdvice.Find([At(0, ("gradle-cache", 6 * GB)), At(1, ("gradle-cache", 0)), At(2, ("gradle-cache", 2 * GB)), At(3, ("gradle-cache", 4 * GB))]));
        Assert.Equal(6 * GB, advice.SizeBeforeBytes);
        Assert.InRange(advice.DaysToRefill, 2, 3);
        Assert.Contains("sparewise limits gradle", advice.Advice);
    }

    [Fact]
    public void A_cache_that_stays_small_or_was_never_cleared_gets_nothing()
    {
        Assert.Empty(RegrowthAdvice.Find([At(0, ("npm-cache", 10 * GB)), At(1, ("npm-cache", 0)), At(5, ("npm-cache", GB / 10)), At(9, ("npm-cache", GB / 5))]));
        Assert.Empty(RegrowthAdvice.Find([At(0, ("pip-cache", GB)), At(3, ("pip-cache", 2 * GB)), At(6, ("pip-cache", 3 * GB))]));
    }
}
