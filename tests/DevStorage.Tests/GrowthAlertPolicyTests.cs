using DevStorage.Core.History;
using DevStorage.Core.Models;
using DevStorage.Core.Scanning;

namespace DevStorage.Tests;

/// <summary>
/// Most of these assert that nothing is said. The feature only pays off if the
/// app is still installed months from now, and notifying too often is how that
/// stops being true.
/// </summary>
public sealed class GrowthAlertPolicyTests
{
    private static readonly DateTime Now = new(2026, 9, 24, 12, 0, 0, DateTimeKind.Utc);
    private const long Gb = 1024L * 1024 * 1024;

    private static StorageDelta Delta(params (string Id, long Was, long Is)[] locations) => new()
    {
        FromUtc = Now.AddDays(-7),
        ToUtc = Now,
        Locations = locations.Select(l => new LocationDelta
        {
            LocationId = l.Id,
            DisplayName = l.Id,
            Category = ArtifactCategory.PackageCache,
            PreviousBytes = l.Was,
            CurrentBytes = l.Is,
            WasTracked = true,
            IsTracked = true
        }).ToList()
    };

    private static DriveCapacity Drive(double freeFraction) => new()
    {
        Name = @"C:\",
        TotalBytes = 1000 * Gb,
        FreeBytes = (long)(1000 * Gb * freeFraction)
    };

    [Fact]
    public void On_a_small_drive_smaller_growth_and_the_update_room_count()
    {
        var small = new DriveCapacity { Name = @"C:\", TotalBytes = 64 * Gb, FreeBytes = 30 * Gb };
        // 4 GB of growth is over 5% of a 64 GB drive: worth saying there, not on a 1 TB drive.
        Assert.NotNull(GrowthAlertPolicy.Evaluate(Delta(("docker", 0, 4 * Gb)), small, Now));
        Assert.Null(GrowthAlertPolicy.Evaluate(Delta(("docker", 0, 4 * Gb)), Drive(0.5), Now));

        var tight = new DriveCapacity { Name = @"C:\", TotalBytes = 64 * Gb, FreeBytes = 8 * Gb };   // 12.5% free
        Assert.Equal(AlertKind.LowSpace, GrowthAlertPolicy.Evaluate(Delta(("docker", 0, 0)), tight, Now)!.Kind);
    }

    [Fact]
    public void Says_nothing_when_growth_is_below_the_threshold()
    {
        var alert = GrowthAlertPolicy.Evaluate(
            Delta(("docker", 10 * Gb, 12 * Gb)), Drive(0.5), Now);

        Assert.Null(alert);
    }

    [Fact]
    public void Reports_growth_above_the_threshold_with_its_biggest_causes()
    {
        var alert = GrowthAlertPolicy.Evaluate(
            Delta(("docker", 10 * Gb, 25 * Gb), ("ollama", 5 * Gb, 8 * Gb)),
            Drive(0.5), Now);

        Assert.NotNull(alert);
        Assert.Equal(AlertKind.Growth, alert!.Kind);
        Assert.Contains("18.0 GB", alert.Headline);
        Assert.Equal("docker  +15.0 GB", alert.Details[0]);
    }

    [Fact]
    public void Says_nothing_twice_in_the_same_day()
    {
        // Nagging is the failure mode that loses the install.
        var alert = GrowthAlertPolicy.Evaluate(
            Delta(("docker", 0, 50 * Gb)), Drive(0.5), Now,
            lastAlertUtc: Now.AddHours(-2));

        Assert.Null(alert);
    }

    [Fact]
    public void Speaks_again_once_the_interval_has_passed()
    {
        var alert = GrowthAlertPolicy.Evaluate(
            Delta(("docker", 0, 50 * Gb)), Drive(0.5), Now,
            lastAlertUtc: Now.AddDays(-2));

        Assert.NotNull(alert);
    }

    [Fact]
    public void A_nearly_full_drive_is_worth_saying_even_in_a_quiet_week()
    {
        var alert = GrowthAlertPolicy.Evaluate(
            Delta(("docker", 10 * Gb, 10 * Gb)), Drive(0.04), Now);

        Assert.NotNull(alert);
        Assert.Equal(AlertKind.LowSpace, alert!.Kind);
        Assert.Contains("96% full", alert.Headline);
    }

    [Fact]
    public void The_interval_silences_a_low_space_warning_too()
    {
        // Even urgency does not earn the right to repeat every hour.
        var alert = GrowthAlertPolicy.Evaluate(
            Delta(("docker", 10 * Gb, 10 * Gb)), Drive(0.02), Now,
            lastAlertUtc: Now.AddHours(-3));

        Assert.Null(alert);
    }

    [Fact]
    public void Shrinking_storage_is_never_an_alert()
    {
        var alert = GrowthAlertPolicy.Evaluate(
            Delta(("docker", 50 * Gb, 10 * Gb)), Drive(0.5), Now);

        Assert.Null(alert);
    }

    [Fact]
    public void Lists_at_most_three_causes()
    {
        var alert = GrowthAlertPolicy.Evaluate(
            Delta(
                ("a", 0, 5 * Gb), ("b", 0, 4 * Gb), ("c", 0, 3 * Gb),
                ("d", 0, 2 * Gb), ("e", 0, 1 * Gb)),
            Drive(0.5), Now);

        Assert.NotNull(alert);
        Assert.Equal(3, alert!.Details.Count);
        Assert.Equal("a  +5.0 GB", alert.Details[0]);
    }

    [Fact]
    public void Locations_that_shrank_are_not_listed_as_causes()
    {
        var alert = GrowthAlertPolicy.Evaluate(
            Delta(("grew", 0, 20 * Gb), ("shrank", 5 * Gb, 1 * Gb)),
            Drive(0.5), Now);

        Assert.NotNull(alert);
        Assert.Single(alert!.Details);
        Assert.DoesNotContain(alert.Details, d => d.Contains("shrank", StringComparison.Ordinal));
    }

    [Fact]
    public void Works_without_drive_information()
    {
        var alert = GrowthAlertPolicy.Evaluate(
            Delta(("docker", 0, 20 * Gb)), drive: null, Now);

        Assert.NotNull(alert);
        Assert.Equal(AlertKind.Growth, alert!.Kind);
    }

    [Fact]
    public void An_unreadable_drive_size_cannot_trigger_a_low_space_alert()
    {
        var unknown = new DriveCapacity { Name = @"Z:\", TotalBytes = 0, FreeBytes = 0 };

        var alert = GrowthAlertPolicy.Evaluate(Delta(("a", 0, 1)), unknown, Now);

        Assert.Null(alert);
    }

    private static FillEstimate Forecast(double days) => new() { DaysUntilFull = days, BytesPerDay = 1, SnapshotsUsed = 5, ObservedDays = 10 };

    [Fact]
    public void Warns_ahead_of_time_when_the_drive_will_fill_within_two_weeks()
    {
        var alert = GrowthAlertPolicy.Evaluate(
            Delta(("docker", 10 * Gb, 12 * Gb)), Drive(0.3), Now, forecast: Forecast(9.4));

        Assert.NotNull(alert);
        Assert.Equal(AlertKind.FillingSoon, alert!.Kind);
        Assert.Equal(@"C:\ may be full in about 9 days", alert.Headline);
        Assert.Equal("docker  +2.0 GB", alert.Details[0]);
    }

    [Fact]
    public void Says_nothing_ahead_of_time_when_full_is_further_off_or_was_said_today()
    {
        Assert.Null(GrowthAlertPolicy.Evaluate(Delta(("docker", 10 * Gb, 12 * Gb)), Drive(0.3), Now, forecast: Forecast(40)));
        Assert.Null(GrowthAlertPolicy.Evaluate(Delta(("docker", 10 * Gb, 12 * Gb)), Drive(0.3), Now,
            lastAlertUtc: Now.AddHours(-3), forecast: Forecast(2)));
    }

    [Fact]
    public void A_nearly_full_drive_still_says_so_first_and_a_day_is_said_as_a_day()
    {
        Assert.Equal(AlertKind.LowSpace,
            GrowthAlertPolicy.Evaluate(Delta(("docker", 10 * Gb, 12 * Gb)), Drive(0.05), Now, forecast: Forecast(3))!.Kind);
        Assert.Equal(@"C:\ may be full in about a day",
            GrowthAlertPolicy.Evaluate(Delta(("docker", 10 * Gb, 12 * Gb)), Drive(0.3), Now, forecast: Forecast(0.6))!.Headline);
    }
}
