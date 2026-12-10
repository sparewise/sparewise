using DevStorage.Core.History;

namespace DevStorage.Tests;

/// <summary>
/// Most of these assert that no forecast is given. A projection that is
/// confidently wrong about someone's disk is worse than no projection, because
/// it is the point at which the numbers stop being believed.
/// </summary>
public sealed class FillForecastTests
{
    private static readonly DateTime Now = new(2026, 9, 24, 12, 0, 0, DateTimeKind.Utc);
    private const long Gb = 1024L * 1024 * 1024;

    private static Snapshot Point(double daysAgo, long freeGb) => new()
    {
        TakenAtUtc = Now.AddDays(-daysAgo),
        DriveTotalBytes = 1000 * Gb,
        DriveFreeBytes = freeGb * Gb,
        Entries = []
    };

    [Fact]
    public void Projects_a_steady_decline()
    {
        // 10 GB per day, 100 GB left: ten days.
        var estimate = FillForecast.Estimate(
            [Point(10, 200), Point(5, 150), Point(0, 100)], Now);

        Assert.NotNull(estimate);
        Assert.Equal(10, estimate!.DaysUntilFull, 1);
        Assert.Equal(10 * Gb, estimate.BytesPerDay, 1e8);
    }

    [Fact]
    public void Counts_from_today_not_from_the_last_scan()
    {
        // The same decline, last scanned 4 days ago: 10 days then is 6 days now.
        var estimate = FillForecast.Estimate(
            [Point(14, 200), Point(9, 150), Point(4, 100)], Now);

        Assert.Equal(6, estimate!.DaysUntilFull, 1);
    }

    [Fact]
    public void Says_nothing_when_the_last_scan_is_over_a_month_old()
    {
        Assert.Null(FillForecast.Estimate([Point(50, 200), Point(45, 150), Point(40, 100)], Now));
    }

    [Fact]
    public void Says_nothing_from_too_few_snapshots()
    {
        Assert.Null(FillForecast.Estimate([Point(10, 200), Point(0, 100)], Now));
    }

    [Fact]
    public void Says_nothing_from_too_short_a_history()
    {
        // Three scans in an afternoon cannot speak to next month.
        var estimate = FillForecast.Estimate(
            [Point(0.2, 120), Point(0.1, 110), Point(0, 100)], Now);

        Assert.Null(estimate);
    }

    [Fact]
    public void Says_nothing_when_free_space_is_recovering()
    {
        var estimate = FillForecast.Estimate(
            [Point(10, 100), Point(5, 150), Point(0, 200)], Now);

        Assert.Null(estimate);
    }

    [Fact]
    public void Says_nothing_when_the_drive_is_stable()
    {
        var estimate = FillForecast.Estimate(
            [Point(10, 100), Point(5, 100), Point(0, 100)], Now);

        Assert.Null(estimate);
    }

    [Fact]
    public void Says_nothing_when_the_date_is_too_far_out_to_matter()
    {
        // Losing a gigabyte a year is not news.
        var estimate = FillForecast.Estimate(
            [Point(20, 500), Point(10, 500), Point(0, 499)], Now);

        Assert.Null(estimate);
    }

    [Fact]
    public void Ignores_snapshots_taken_before_drive_capacity_was_recorded()
    {
        var old = new Snapshot { TakenAtUtc = Now.AddDays(-30), Entries = [] };

        var estimate = FillForecast.Estimate(
            [old, Point(10, 200), Point(5, 150), Point(0, 100)], Now);

        Assert.NotNull(estimate);
        Assert.Equal(3, estimate!.SnapshotsUsed);
    }

    [Fact]
    public void A_single_large_download_does_not_dominate_the_line()
    {
        // Steady 5 GB per day with one 40 GB day in the middle. Taking the first
        // and last points alone would be badly skewed; a fitted line is not.
        var estimate = FillForecast.Estimate(
        [
            Point(8, 300), Point(7, 295), Point(6, 290), Point(5, 250),
            Point(4, 245), Point(3, 240), Point(2, 235), Point(1, 230), Point(0, 225)
        ], Now);

        Assert.NotNull(estimate);

        // Roughly 9 GB/day fitted, not the 40 GB spike.
        Assert.InRange(estimate!.BytesPerDay / Gb, 5, 15);
    }

    [Fact]
    public void Wording_carries_its_own_uncertainty()
    {
        var soon = FillForecast.Estimate([Point(6, 30), Point(3, 20), Point(0, 10)], Now);
        Assert.Contains("within a week", FillForecast.Describe(soon!));

        var weeks = FillForecast.Estimate([Point(10, 200), Point(5, 150), Point(0, 100)], Now);
        Assert.Contains("weeks", FillForecast.Describe(weeks!));

        // Never a specific date: that invites belief the data does not support.
        Assert.DoesNotContain("2026", FillForecast.Describe(weeks!));
    }

    [Fact]
    public void An_empty_history_is_not_an_error()
    {
        Assert.Null(FillForecast.Estimate([], Now));
    }

    [Fact]
    public void One_big_download_does_not_move_the_date_by_weeks()
    {
        // 2 GB a day for ten days, 100 GB left (50 days), but one scan caught a 40 GB download that was
        // gone again by the next. The median of pairwise slopes keeps the trend near 2 GB a day.
        var history = new List<Snapshot>();
        for (var d = 10; d >= 0; d--)
            history.Add(Point(d, 100 + 2 * d - (d == 3 ? 40 : 0)));
        var estimate = FillForecast.Estimate(history, Now);

        Assert.NotNull(estimate);
        Assert.InRange(estimate!.BytesPerDay / Gb, 1.9, 2.6);
        Assert.True(estimate.EarliestDays <= estimate.DaysUntilFull && estimate.DaysUntilFull <= estimate.LatestDays);
    }

    [Fact]
    public void A_steady_trend_has_a_narrow_range()
    {
        var estimate = FillForecast.Estimate([Point(20, 300), Point(15, 250), Point(10, 200), Point(5, 150), Point(0, 100)], Now);

        Assert.NotNull(estimate);
        Assert.Equal(10, estimate!.EarliestDays, 1);
        Assert.Equal(10, estimate.LatestDays, 1);
    }
}
