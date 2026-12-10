using DevStorage.Core.History;
using DevStorage.Core.Models;

namespace DevStorage.Tests;

public sealed class GrowthWindowTests
{
    private const long GB = 1024L * 1024 * 1024;
    private static readonly DateTime Now = new(2026, 9, 27, 12, 0, 0, DateTimeKind.Utc);

    private static Snapshot At(long id, double daysAgo, params (string Id, long Bytes)[] e) => new()
    {
        Id = id,
        TakenAtUtc = Now.AddDays(-daysAgo),
        Entries = e.Select(x => new SnapshotEntry
        {
            LocationId = x.Id, DisplayName = x.Id, Category = ArtifactCategory.PackageCache, SizeBytes = x.Bytes
        }).ToList()
    };

    [Fact]
    public void The_baseline_is_the_latest_snapshot_old_enough()
    {
        var history = new[]
        {
            At(1, 40, ("npm", 1 * GB), ("pip", 1 * GB)),
            At(2, 31, ("npm", 2 * GB), ("pip", 1 * GB)),
            At(3, 10, ("npm", 3 * GB), ("pip", 1 * GB)),
            At(4, 0, ("npm", 7 * GB), ("pip", 2 * GB))
        };

        var result = GrowthWindow.Select(history, 30, Now)!;

        Assert.Equal(2, result.Baseline.Id);
        Assert.Equal(["npm", "pip"], result.Growers.Select(g => g.LocationId));
        Assert.Equal(5 * GB, result.Growers[0].DeltaBytes);
    }

    [Fact]
    public void Short_history_uses_the_oldest_snapshot_and_says_how_many_days()
    {
        var history = new[] { At(1, 5, ("npm", GB)), At(2, 0, ("npm", 2 * GB)) };

        var result = GrowthWindow.Select(history, 30, Now)!;

        Assert.Equal(1, result.Baseline.Id);
        Assert.Equal(5, result.ActualDays, precision: 3);
    }

    [Fact]
    public void One_snapshot_is_not_a_trend()
    {
        Assert.Null(GrowthWindow.Select([At(1, 0, ("npm", GB))], 30, Now));
    }

    [Fact]
    public void A_location_first_tracked_later_is_not_counted_as_growth()
    {
        var history = new[] { At(1, 30, ("npm", GB)), At(2, 0, ("npm", GB), ("new", 50 * GB)) };

        Assert.Empty(GrowthWindow.Select(history, 30, Now)!.Growers);
    }
}
