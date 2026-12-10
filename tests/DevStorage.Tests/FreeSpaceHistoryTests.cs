using DevStorage.Core.History;
using Xunit;

namespace DevStorage.Tests;

public sealed class FreeSpaceHistoryTests
{
    private static readonly DateTime Now = new(2026, 10, 12, 12, 0, 0, DateTimeKind.Utc);

    private static Snapshot At(DateTime utc, long? free, long? total = 1000) =>
        new() { TakenAtUtc = utc, Entries = [], DriveFreeBytes = free, DriveTotalBytes = total };

    [Fact]
    public void One_point_per_day_from_that_days_last_scan()
    {
        var days = FreeSpaceHistory.Daily([
            At(Now.AddDays(-2), 300),
            At(Now.AddHours(-3), 100),
            At(Now.AddHours(-1), 450),          // after a clean-up the same day: this one counts
        ], Now);

        Assert.Equal(2, days.Count);
        Assert.Equal(300, days[0].FreeBytes);
        Assert.Equal(450, days[^1].FreeBytes);
        Assert.True(days[0].Day < days[1].Day);
    }

    [Fact]
    public void Days_without_a_measured_drive_or_outside_the_window_are_left_out()
    {
        var days = FreeSpaceHistory.Daily([
            At(Now.AddDays(-40), 900),          // older than 30 days
            At(Now.AddDays(-5), null),          // written before the drive was recorded
            At(Now.AddDays(-4), 200, total: null),
            At(Now.AddDays(-3), 250),
            At(Now.AddDays(2), 999),            // a clock in the future is not history
        ], Now);

        Assert.Equal(250, Assert.Single(days).FreeBytes);
    }

    [Fact]
    public void No_history_gives_no_points_not_a_guess() =>
        Assert.Empty(FreeSpaceHistory.Daily([], Now));
}
