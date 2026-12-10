using DevStorage.Core.History;
using DevStorage.Core.Models;

namespace DevStorage.Tests;

public sealed class FillCauseTests
{
    private const long Gb = 1024L * 1024 * 1024;
    private static readonly DateTime Start = new(2026, 9, 1, 9, 0, 0, DateTimeKind.Utc);

    private static Snapshot Snap(int day, long free, params (string Id, long Bytes)[] sizes) => new()
    {
        Id = day + 1,
        TakenAtUtc = Start.AddDays(day),
        DriveTotalBytes = 500 * Gb,
        DriveFreeBytes = free,
        Entries = sizes.Select(s => new SnapshotEntry
        {
            LocationId = s.Id, DisplayName = s.Id + " cache", Category = ArtifactCategory.PackageCache, SizeBytes = s.Bytes
        }).ToList()
    };

    [Fact]
    public void The_fastest_growers_are_named_with_a_weekly_rate()
    {
        var history = new[]
        {
            Snap(0, 100 * Gb, ("teams", 1 * Gb), ("npm", 2 * Gb), ("pip", 1 * Gb)),
            Snap(14, 92 * Gb, ("teams", 5 * Gb), ("npm", 4 * Gb), ("pip", 1 * Gb + 10 * 1024 * 1024))
        };

        var result = FillCause.Explain(history, Start.AddDays(14))!;

        Assert.Equal(["teams", "npm"], result.Causes.Select(c => c.LocationId));   // pip grew 10 MB: too little to name
        Assert.Equal(2 * Gb, result.Causes[0].BytesPerWeek);                        // 4 GB over two weeks
        Assert.Equal(8 * Gb, result.DriveFreeLostBytes);
        Assert.False(result.MostlyElsewhere);                                       // 6 GB of the 8 GB explained
    }

    [Fact]
    public void When_tracked_growth_explains_little_it_says_the_space_went_elsewhere()
    {
        var history = new[]
        {
            Snap(0, 100 * Gb, ("teams", 1 * Gb)),
            Snap(10, 70 * Gb, ("teams", 2 * Gb))   // drive lost 30 GB; teams explains 1 GB
        };

        var result = FillCause.Explain(history, Start.AddDays(10))!;

        Assert.True(result.MostlyElsewhere);
        Assert.Single(result.Causes);
    }

    [Fact]
    public void Too_little_history_says_nothing()
    {
        var history = new[] { Snap(0, 100 * Gb, ("teams", 1 * Gb)), Snap(2, 90 * Gb, ("teams", 9 * Gb)) };

        Assert.Null(FillCause.Explain(history, Start.AddDays(2)));
        Assert.Null(FillCause.Explain([history[0]], Start));
    }

    [Fact]
    public void The_baseline_is_about_two_weeks_back_not_the_first_scan_ever()
    {
        var history = new[]
        {
            Snap(0, 200 * Gb, ("teams", 0)),
            Snap(30, 100 * Gb, ("teams", 1 * Gb)),
            Snap(44, 99 * Gb, ("teams", 1 * Gb + 700L * 1024 * 1024))
        };

        var result = FillCause.Explain(history, Start.AddDays(44))!;

        Assert.Equal(14, result.ObservedDays, 3);
        Assert.Equal(350L * 1024 * 1024, result.Causes.Single().BytesPerWeek);
    }
}
