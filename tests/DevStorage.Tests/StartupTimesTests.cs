using DevStorage.Core.Analysis;

namespace DevStorage.Tests;

/// <summary>Windows' Diagnostics-Performance events, as wevtutil exports them, parsed without guessing.</summary>
public sealed class StartupTimesTests
{
    private static string Event(int id, string time, params (string Name, string Value)[] data) =>
        $"<Event xmlns='http://schemas.microsoft.com/win/2004/08/events/event'><System><EventID>{id}</EventID>"
        + $"<TimeCreated SystemTime='{time}'/></System><EventData>"
        + string.Concat(data.Select(d => $"<Data Name='{d.Name}'>{d.Value}</Data>")) + "</EventData></Event>";

    [Fact]
    public void The_latest_start_and_the_worst_slowers_are_read()
    {
        var xml = string.Concat(
            Event(100, "2026-10-01T08:00:00.000Z", ("BootTime", "61000"), ("MainPathBootTime", "21000"), ("BootPostBootTime", "40000")),
            Event(100, "2026-10-05T08:00:00.000Z", ("BootTime", "45000"), ("MainPathBootTime", "20000"), ("BootPostBootTime", "25000")),
            Event(101, "2026-10-05T08:00:00.000Z", ("Name", "Discord.exe"), ("FriendlyName", "Discord"), ("DegradationTime", "3000")),
            Event(101, "2026-10-01T08:00:00.000Z", ("Name", "Discord.exe"), ("FriendlyName", "Discord"), ("DegradationTime", "2500")),
            Event(103, "2026-10-01T08:00:00.000Z", ("Name", "SomeSvc"), ("FriendlyName", "Some Service"), ("DegradationTime", "4000")),
            Event(101, "2026-10-01T08:00:00.000Z", ("Name", "zero.exe"), ("DegradationTime", "0")));

        var t = StartupTimes.Parse(xml);

        Assert.Equal(45000, t.LastBootMs);
        Assert.Equal(25000, t.AfterSignInMs);
        Assert.Equal(new DateTime(2026, 10, 5, 8, 0, 0, DateTimeKind.Utc), t.LastBootUtc);
        Assert.Equal([new SlowStarter("Discord", SlowStartKind.App, 5500, 2), new SlowStarter("Some Service", SlowStartKind.Service, 4000, 1)], t.Slowest);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not xml <")]
    public void Nothing_recorded_or_unreadable_gives_nothing(string xml)
    {
        var t = StartupTimes.Parse(xml);
        Assert.Null(t.LastBootMs);
        Assert.Empty(t.Slowest);
    }

    [Fact]
    public void The_export_command_names_the_log_and_the_file() =>
        Assert.Contains("Diagnostics-Performance/Operational", StartupTimes.ExportCommand(@"C:\t\b.xml"));
}
