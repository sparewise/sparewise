using DevStorage.Core.History;

namespace DevStorage.Tests;

/// <summary>Most of these assert silence: a nudge that comes too often gets the app uninstalled.</summary>
public sealed class CareReminderTests
{
    private static readonly DateTime Now = new(2026, 10, 2, 12, 0, 0, DateTimeKind.Utc);
    private const long Gb = 1024L * 1024 * 1024;

    [Fact]
    public void Reminds_when_there_is_enough_and_the_app_has_been_left_alone_for_a_month() =>
        Assert.True(CareReminder.ShouldRemind(30 * Gb, Now.AddDays(-45), Now.AddDays(-60), Now));

    [Fact]
    public void Says_nothing_when_little_is_found_or_the_window_was_opened_recently_or_it_reminded_recently()
    {
        Assert.False(CareReminder.ShouldRemind(500L * 1024 * 1024, null, null, Now));
        Assert.False(CareReminder.ShouldRemind(30 * Gb, Now.AddDays(-3), null, Now));
        Assert.False(CareReminder.ShouldRemind(30 * Gb, null, Now.AddDays(-10), Now));
    }

    [Fact]
    public void Its_state_is_kept_and_a_broken_file_reads_as_never()
    {
        using var s = new SandboxDirectory();
        var path = Path.Combine(s.Root, "care-reminder.json");

        CareReminder.MarkOpened(Now, path);
        CareReminder.MarkReminded(Now.AddDays(1), path);
        Assert.Equal(new CareReminder.State(Now, Now.AddDays(1)), CareReminder.Read(path));

        File.WriteAllText(path, "not json");
        Assert.Equal(new CareReminder.State(null, null), CareReminder.Read(path));
    }
}
