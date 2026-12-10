using DevStorage.Core.Scanning;

namespace DevStorage.Tests;

public sealed class LastAccessTrackingTests
{
    private static readonly DateTime Now = new(2026, 9, 21, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Detection_returns_a_definite_answer_without_throwing()
    {
        // A registry read on Windows; elsewhere a probe file in the test's own
        // redirected directory (see AssemblyInfo.cs).
        var availability = LastAccessTracking.Detect();

        Assert.True(Enum.IsDefined(availability));
    }

    [UnixFact]
    public void Measuring_gives_a_definite_answer_and_leaves_nothing_behind()
    {
        using var sandbox = new SandboxDirectory();

        var availability = LastAccessTracking.Measure(sandbox.Root);

        Assert.NotEqual(LastAccessAvailability.Unknown, availability);
        Assert.Empty(Directory.GetFileSystemEntries(sandbox.Root));
    }

    [UnixFact]
    public void Measuring_where_nothing_can_be_written_is_unknown_rather_than_a_guess()
    {
        using var sandbox = new SandboxDirectory();
        var notADirectory = sandbox.CreateFile("plain-file", 1);

        Assert.Equal(LastAccessAvailability.Unknown,
            LastAccessTracking.Measure(Path.Combine(notADirectory, "inside")));
    }

    [Fact]
    public void Says_used_when_access_times_are_recorded()
    {
        var label = LastAccessTracking.DescribeUsage(
            lastAccessUtc: Now.AddDays(-60),
            lastWriteUtc: Now.AddDays(-400),
            LastAccessAvailability.Enabled,
            Now);

        Assert.Equal("used 2 months ago", label);
    }

    [Fact]
    public void Says_modified_not_used_when_access_times_are_disabled()
    {
        // The whole point: never claim knowledge of usage the system does not have.
        var label = LastAccessTracking.DescribeUsage(
            lastAccessUtc: Now.AddDays(-1),
            lastWriteUtc: Now.AddDays(-400),
            LastAccessAvailability.Disabled,
            Now);

        Assert.Equal("modified 1 year ago", label);
        Assert.DoesNotContain("used", label);
    }

    [Fact]
    public void Unknown_availability_is_treated_as_disabled()
    {
        var label = LastAccessTracking.DescribeUsage(
            Now.AddDays(-1), Now.AddDays(-100), LastAccessAvailability.Unknown, Now);

        Assert.StartsWith("modified", label);
    }

    [Fact]
    public void Falls_back_to_write_time_when_access_time_is_missing()
    {
        var label = LastAccessTracking.DescribeUsage(
            lastAccessUtc: null,
            lastWriteUtc: Now.AddDays(-3),
            LastAccessAvailability.Enabled,
            Now);

        Assert.Equal("modified 3 days ago", label);
    }

    [Fact]
    public void No_timestamps_produces_no_claim()
    {
        Assert.Equal(string.Empty, LastAccessTracking.DescribeUsage(
            null, null, LastAccessAvailability.Enabled, Now));
    }

    [Fact]
    public void A_future_timestamp_is_not_reported_as_negative_age()
    {
        // Clock skew and files copied from another machine both cause this.
        var label = LastAccessTracking.DescribeUsage(
            Now.AddDays(5), null, LastAccessAvailability.Enabled, Now);

        Assert.Equal("used just now", label);
    }

    [Fact]
    public void The_largest_files_access_time_wins_over_an_incidental_touch()
    {
        // The case this exists for: a manifest read yesterday inside a model
        // directory whose 33 GB of weights have not been loaded since March.
        var label = LastAccessTracking.DescribeUsage(
            lastAccessUtc: Now.AddDays(-1),
            lastWriteUtc: Now.AddDays(-200),
            LastAccessAvailability.Enabled,
            Now,
            largestFileAccessUtc: Now.AddDays(-180));

        Assert.Equal("used 6 months ago", label);
    }

    [Fact]
    public void Falls_back_to_the_newest_access_when_there_is_no_largest_file()
    {
        var label = LastAccessTracking.DescribeUsage(
            Now.AddDays(-10), Now.AddDays(-200), LastAccessAvailability.Enabled, Now,
            largestFileAccessUtc: null);

        Assert.Equal("used 10 days ago", label);
    }

    [Fact]
    public async Task The_sizer_reports_the_largest_file_and_when_it_was_read()
    {
        using var sandbox = new SandboxDirectory();
        var big = sandbox.CreateFile("weights.bin", 200_000);
        sandbox.CreateFile("manifest.json", 200);

        var longAgo = new DateTime(2025, 3, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastAccessTimeUtc(big, longAgo);

        var result = await new DirectorySizer().MeasureAsync(sandbox.Root);

        Assert.Equal(200_000, result.LargestFileBytes);
        Assert.Equal(longAgo, result.LargestFileAccessUtc);

        // The manifest was just created, so the newest access is recent. That is
        // exactly the misleading signal the largest-file figure replaces.
        Assert.True(result.LastAccessUtc > result.LargestFileAccessUtc);
    }

    [Fact]
    public void A_recent_write_counts_as_use_even_when_access_time_is_stale()
    {
        // A mounted Docker or WSL vhdx is written constantly while its access
        // time goes stale. Reporting it as unused could send someone to prune a
        // live environment, so the later of the two timestamps wins.
        var label = LastAccessTracking.DescribeUsage(
            lastAccessUtc: Now.AddDays(-120),
            lastWriteUtc: Now.AddDays(-2),
            LastAccessAvailability.Enabled,
            Now,
            largestFileAccessUtc: Now.AddDays(-120));

        Assert.Equal("used 2 days ago", label);
    }

    [Fact]
    public void A_stale_write_does_not_override_a_recent_read()
    {
        var label = LastAccessTracking.DescribeUsage(
            lastAccessUtc: Now.AddDays(-3),
            lastWriteUtc: Now.AddDays(-400),
            LastAccessAvailability.Enabled,
            Now,
            largestFileAccessUtc: Now.AddDays(-3));

        Assert.Equal("used 3 days ago", label);
    }

    [Fact]
    public void The_caveat_states_what_the_dates_actually_mean()
    {
        Assert.Contains("antivirus", LastAccessTracking.Caveat(LastAccessAvailability.Enabled));
        Assert.Contains("not used", LastAccessTracking.Caveat(LastAccessAvailability.Disabled));
        Assert.Contains("not used", LastAccessTracking.Caveat(LastAccessAvailability.Unknown));
    }

    [Fact]
    public async Task The_sizer_reports_the_newest_access_time_in_a_tree()
    {
        using var sandbox = new SandboxDirectory();
        sandbox.CreateFile("a.bin", 64);
        sandbox.CreateFile(Path.Combine("nested", "b.bin"), 64);

        var result = await new DirectorySizer().MeasureAsync(sandbox.Root);

        Assert.NotNull(result.LastAccessUtc);
        Assert.True(result.LastAccessUtc <= DateTime.UtcNow.AddMinutes(1));
    }
}
