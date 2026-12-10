using DevStorage.Core.Engine;

namespace DevStorage.Tests;

/// <summary>
/// The tray checks the autopilot floor every minute from the free-space figure it already reads. The check must say
/// yes only under the same policy rules as the run, and at most once a day even across restarts of the tray.
/// </summary>
public sealed class AutopilotScheduleTests
{
    private const long Gb = 1L << 30;
    private static readonly DateTime Noon = new(2026, 10, 12, 12, 0, 0, DateTimeKind.Utc);

    private static Policy On => new() { AutopilotFloorBytes = 50 * Gb, AllowUnattendedReversible = true, MaxUnattendedBytes = 20 * Gb };

    [Fact]
    public void Due_when_below_the_floor_and_never_run()
    {
        Assert.True(AutopilotSchedule.IsDue(40 * Gb, On, lastRunUtc: null, Noon));
    }

    [Fact]
    public void Not_due_above_or_at_the_floor()
    {
        Assert.False(AutopilotSchedule.IsDue(60 * Gb, On, null, Noon));
        Assert.False(AutopilotSchedule.IsDue(50 * Gb, On, null, Noon));
    }

    [Fact]
    public void Not_due_when_autopilot_is_off_or_unattended_changes_are_not_allowed()
    {
        Assert.False(AutopilotSchedule.IsDue(40 * Gb, On with { AutopilotFloorBytes = 0 }, null, Noon));
        Assert.False(AutopilotSchedule.IsDue(40 * Gb, On with { AllowUnattendedReversible = false }, null, Noon));
        Assert.False(AutopilotSchedule.IsDue(1 * Gb, Policy.Default, null, Noon));
    }

    [Fact]
    public void At_most_once_a_day()
    {
        Assert.False(AutopilotSchedule.IsDue(40 * Gb, On, Noon.AddHours(-23), Noon));
        Assert.False(AutopilotSchedule.IsDue(40 * Gb, On, Noon.AddMinutes(-1), Noon));
        Assert.True(AutopilotSchedule.IsDue(40 * Gb, On, Noon.AddHours(-24), Noon));
        Assert.True(AutopilotSchedule.IsDue(40 * Gb, On, Noon.AddDays(-3), Noon));
    }

    [Fact]
    public void The_last_run_survives_a_restart_of_the_tray()
    {
        using var s = new SandboxDirectory();
        var path = Path.Combine(s.Root, "autopilot.json");
        Assert.Null(AutopilotSchedule.ReadLastRunUtc(path));

        AutopilotSchedule.MarkRun(Noon, path);

        // A new process reads the file afresh: the same moment, in UTC.
        var read = AutopilotSchedule.ReadLastRunUtc(path);
        Assert.Equal(Noon, read);
        Assert.Equal(DateTimeKind.Utc, read!.Value.Kind);
        Assert.False(AutopilotSchedule.IsDue(40 * Gb, On, read, Noon.AddHours(6)));
        Assert.True(AutopilotSchedule.IsDue(40 * Gb, On, read, Noon.AddHours(25)));
    }

    [Fact]
    public void A_damaged_or_missing_file_reads_as_never_run()
    {
        using var s = new SandboxDirectory();
        var path = Path.Combine(s.Root, "autopilot.json");
        File.WriteAllText(path, "{ not json");
        Assert.Null(AutopilotSchedule.ReadLastRunUtc(path));
        File.WriteAllText(path, "{\"lastRunUtc\":\"yesterday\"}");
        Assert.Null(AutopilotSchedule.ReadLastRunUtc(path));
        Assert.Null(AutopilotSchedule.ReadLastRunUtc(Path.Combine(s.Root, "missing", "autopilot.json")));
    }

    [Fact]
    public void Marking_a_run_creates_the_folder_and_overwrites_the_last()
    {
        using var s = new SandboxDirectory();
        var path = Path.Combine(s.Root, "deeper", "autopilot.json");
        AutopilotSchedule.MarkRun(Noon.AddDays(-2), path);
        AutopilotSchedule.MarkRun(Noon, path);
        Assert.Equal(Noon, AutopilotSchedule.ReadLastRunUtc(path));
        Assert.Single(Directory.GetFiles(Path.GetDirectoryName(path)!));   // no temp file left behind
    }
}
