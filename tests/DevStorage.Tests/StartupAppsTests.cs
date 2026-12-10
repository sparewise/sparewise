using DevStorage.Core.Analysis;

namespace DevStorage.Tests;

public sealed class StartupAppsTests
{
    [Theory]
    [InlineData(new byte[] { 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, StartupState.On)]
    [InlineData(new byte[] { 3, 0, 0, 0, 1, 2, 3, 4, 5, 6, 7, 8 }, StartupState.Off)]
    [InlineData(new byte[] { 6, 0, 0, 0 }, StartupState.Off)]
    [InlineData(new byte[] { 7, 0, 0, 0 }, StartupState.Off)]
    [InlineData(new byte[] { 1, 0, 0, 0 }, StartupState.Unknown)]
    [InlineData(new byte[] { 9 }, StartupState.Unknown)]
    public void Windows_on_off_record_is_read_and_unknown_values_are_not_guessed(byte[] record, StartupState expected)
    {
        Assert.Equal(expected, StartupApps.StateFrom(record));
    }

    [Fact]
    public void An_entry_without_a_record_is_on()
    {
        Assert.Equal(StartupState.On, StartupApps.StateFrom(null));
        Assert.Equal(StartupState.On, StartupApps.StateFrom([]));
    }

    [Fact]
    public async Task Reading_this_machine_changes_nothing_and_returns_entries_with_sources()
    {
        if (!OperatingSystem.IsWindows()) return;

        var apps = await StartupApps.ReadAsync();

        Assert.All(apps, a => Assert.False(string.IsNullOrWhiteSpace(a.Name)));
        string[] sources = ["Run", "Run (all users)", "Startup folder", "Startup folder (all users)", "Scheduled task", "Scheduled task (when Windows starts)"];
        Assert.All(apps, a => Assert.Contains(a.Source, sources));
    }

    [Fact]
    public void The_record_written_is_the_one_Task_Manager_writes()
    {
        var when = new DateTime(2026, 10, 2, 12, 0, 0, DateTimeKind.Utc);

        var off = StartupApps.RecordFor(on: false, when);
        var on = StartupApps.RecordFor(on: true, when);

        Assert.Equal(12, off.Length);
        Assert.Equal(3, off[0]);
        Assert.Equal(when.ToFileTimeUtc(), BitConverter.ToInt64(off, 4));
        Assert.Equal([2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0], on);
        Assert.Equal(StartupState.Off, StartupApps.StateFrom(off));
        Assert.Equal(StartupState.On, StartupApps.StateFrom(on));
    }

    [Fact]
    public void All_users_entries_and_unreadable_ones_are_never_switched()
    {
        var never = new ThrowingSwitch();
        Assert.False(StartupApps.Switch(new StartupApp("U", "x", "Run (all users)", true, StartupState.On) { ApprovedList = "Run", ApprovedName = "U" }, false, never));
        Assert.False(StartupApps.Switch(new StartupApp("O", "x", "Run", false, StartupState.Unknown) { ApprovedList = "Run", ApprovedName = "O" }, false, never));
        Assert.False(StartupApps.Switch(new StartupApp("N", "x", "Run", false, StartupState.On), false, never));
    }

    private sealed class ThrowingSwitch : IStartupSwitch
    {
        public void Write(string list, string name, byte[] record) => throw new InvalidOperationException("must not be called");
    }
}
