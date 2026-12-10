using DevStorage.Core.Engine;

namespace DevStorage.Tests;

public sealed class WatchEventsTests
{
    private static readonly DateTime T = new(2026, 10, 3, 0, 0, 0, DateTimeKind.Utc);
    private static WatchObservation At(long free, double? days = null, string? run = null) => new(T, free, 100, days, run, run is null ? null : "Claude Code");

    [Fact]
    public void Low_space_is_reported_once_when_it_starts_and_again_when_it_recovers()
    {
        Assert.Equal(["drive-low"], WatchEvents.Next(null, At(50)).Select(e => e.Kind));
        Assert.Empty(WatchEvents.Next(At(50), At(40)));
        Assert.Equal(["drive-ok"], WatchEvents.Next(At(40), At(150)).Select(e => e.Kind));
        Assert.Empty(WatchEvents.Next(At(150), At(160)));
    }

    [Fact]
    public void No_floor_means_no_low_space_events()
    {
        Assert.Empty(WatchEvents.Next(null, new WatchObservation(T, 1, 0, null, null, null)));
    }

    [Fact]
    public void A_fill_forecast_under_two_weeks_is_reported_once()
    {
        Assert.Empty(WatchEvents.Next(null, At(500, days: 30)));
        Assert.Equal(["fill-soon"], WatchEvents.Next(At(500, days: 30), At(500, days: 10)).Select(e => e.Kind));
        Assert.Empty(WatchEvents.Next(At(500, days: 10), At(500, days: 9)));
    }

    [Fact]
    public void A_new_agent_change_is_reported_with_who_made_it_but_not_the_one_already_there()
    {
        Assert.Empty(WatchEvents.Next(null, At(500, run: "a")));
        var e = Assert.Single(WatchEvents.Next(At(500, run: "a"), At(500, run: "b")));
        Assert.Equal("agent-change", e.Kind);
        Assert.Equal("b", e.RunId);
        Assert.Contains("Claude Code", e.Message);
    }
}
