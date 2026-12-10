using DevStorage.Core.History;
using DevStorage.Core.Models;

namespace DevStorage.Tests;

public sealed class RegrowthTests
{
    private const long GB = 1024L * 1024 * 1024;
    private static readonly DateTime Start = new(2026, 9, 1, 12, 0, 0, DateTimeKind.Utc);

    private static Snapshot At(double day, params (string Id, long Bytes)[] entries) => new()
    {
        TakenAtUtc = Start.AddDays(day),
        Entries = entries.Select(e => new SnapshotEntry
        {
            LocationId = e.Id,
            DisplayName = e.Id,
            Category = ArtifactCategory.PackageCache,
            SizeBytes = e.Bytes
        }).ToList()
    };

    [Fact]
    public void A_cleanup_then_regrowth_is_measured_from_the_trough_only()
    {
        // Steady at 10 GB, cleared to 0, then back 1 GB a day.
        var history = new[]
        {
            At(0, ("npm", 10 * GB)), At(5, ("npm", 10 * GB)),
            At(6, ("npm", 0)), At(7, ("npm", 1 * GB)), At(8, ("npm", 2 * GB))
        };

        var estimate = RegrowthAnalyzer.Analyse(history)["npm"];

        Assert.Equal(RegrowthBasis.MeasuredAfterCleanup, estimate.Basis);
        Assert.Equal(1.0 * GB, estimate.BytesPerDay, precision: 0);
        Assert.Equal(3, estimate.SnapshotsUsed);

        // 10 GB freed now: 30 days at 1 GB/day regrows all of it.
        Assert.Equal(0, estimate.LastingSaving(10 * GB));
        // 40 GB freed now: 10 GB still free after 30 days.
        Assert.Equal(10 * GB, estimate.LastingSaving(40 * GB));
    }

    [Fact]
    public void A_cleanup_with_nothing_after_it_is_not_an_answer()
    {
        var history = new[] { At(0, ("npm", 10 * GB)), At(1, ("npm", 10 * GB)), At(2, ("npm", 0)) };

        Assert.Empty(RegrowthAnalyzer.Analyse(history));
    }

    [Fact]
    public void Points_after_a_cleanup_less_than_a_day_apart_are_not_enough()
    {
        var history = new[] { At(0, ("npm", 10 * GB)), At(1, ("npm", 0)), At(1.5, ("npm", 3 * GB)) };

        Assert.Empty(RegrowthAnalyzer.Analyse(history));
    }

    [Fact]
    public void Without_a_cleanup_steady_growth_is_reported_as_an_estimate()
    {
        var history = new[]
        {
            At(0, ("pip", 1 * GB)), At(2, ("pip", 2 * GB)), At(4, ("pip", 3 * GB))
        };

        var estimate = RegrowthAnalyzer.Analyse(history)["pip"];

        Assert.Equal(RegrowthBasis.SteadyGrowth, estimate.Basis);
        Assert.Equal(0.5 * GB, estimate.BytesPerDay, precision: 0);
    }

    [Fact]
    public void Too_little_history_gives_no_estimate()
    {
        Assert.Empty(RegrowthAnalyzer.Analyse([At(0, ("pip", GB))]));
        Assert.Empty(RegrowthAnalyzer.Analyse([At(0, ("pip", GB)), At(1, ("pip", 2 * GB)), At(2, ("pip", 3 * GB))]));
    }

    [Fact]
    public void A_small_dip_is_noise_not_a_cleanup()
    {
        // 50 MB drop from 1 GB: under both thresholds, so this is steady data.
        var history = new[]
        {
            At(0, ("pip", 1000L * 1024 * 1024)), At(2, ("pip", 950L * 1024 * 1024)),
            At(4, ("pip", 1000L * 1024 * 1024))
        };

        Assert.Equal(RegrowthBasis.SteadyGrowth, RegrowthAnalyzer.Analyse(history)["pip"].Basis);
    }

    [Fact]
    public void A_shrinking_location_never_reports_negative_regrowth()
    {
        var history = new[]
        {
            At(0, ("pip", 3 * GB)), At(2, ("pip", 2900L * 1024 * 1024)), At(4, ("pip", 2800L * 1024 * 1024))
        };

        var estimate = RegrowthAnalyzer.Analyse(history)["pip"];

        Assert.Equal(0, estimate.BytesPerDay);
        Assert.Equal(3 * GB, estimate.LastingSaving(3 * GB));
    }

    [Fact]
    public void Locations_are_analysed_independently()
    {
        var history = new[]
        {
            At(0, ("a", 10 * GB), ("b", GB)), At(1, ("a", 0), ("b", 2 * GB)),
            At(3, ("a", 4 * GB), ("b", 3 * GB)), At(5, ("a", 8 * GB), ("b", 4 * GB))
        };

        var estimates = RegrowthAnalyzer.Analyse(history);

        Assert.Equal(RegrowthBasis.MeasuredAfterCleanup, estimates["a"].Basis);
        Assert.Equal(2.0 * GB, estimates["a"].BytesPerDay, precision: 0);
        Assert.Equal(RegrowthBasis.SteadyGrowth, estimates["b"].Basis);
    }

    [Fact]
    public void The_most_recent_cleanup_describes_current_behaviour()
    {
        // An old slow regrowth, then a second cleanup with fast regrowth.
        var history = new[]
        {
            At(0, ("npm", 10 * GB)), At(1, ("npm", 0)), At(11, ("npm", GB)),
            At(12, ("npm", 0)), At(13, ("npm", 3 * GB)), At(14, ("npm", 6 * GB))
        };

        var estimate = RegrowthAnalyzer.Analyse(history)["npm"];

        Assert.Equal(3.0 * GB, estimate.BytesPerDay, precision: 0);
    }
}
