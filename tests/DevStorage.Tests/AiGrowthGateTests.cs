using DevStorage.Core.Analysis;
using DevStorage.Core.Engine;

namespace DevStorage.Tests;

/// <summary>The "AI tool is using space quickly" alert: measured only after a sharp drop, said once a day per tool.</summary>
public sealed class AiGrowthGateTests
{
    private const long GB = 1L << 30;
    private const long Drive = 1000 * GB;
    private static readonly DateTime T0 = new(2026, 10, 14, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Steady_free_space_measures_nothing()
    {
        var gate = new AiGrowthGate();
        for (var m = 0; m < 30; m++)
            Assert.False(gate.DropWorthLooking(T0.AddMinutes(m), 500 * GB - m * 10_000_000L, Drive));
    }

    [Fact]
    public void A_sharp_drop_measures_then_every_five_minutes_for_an_hour()
    {
        var gate = new AiGrowthGate();
        Assert.False(gate.DropWorthLooking(T0, 500 * GB, Drive));
        Assert.True(gate.DropWorthLooking(T0.AddMinutes(1), 497 * GB, Drive));
        Assert.False(gate.DropWorthLooking(T0.AddMinutes(2), 497 * GB, Drive));
        Assert.True(gate.DropWorthLooking(T0.AddMinutes(6), 497 * GB, Drive));
        Assert.False(gate.DropWorthLooking(T0.AddMinutes(70), 497 * GB, Drive));
    }

    [Fact]
    public void Only_a_running_tool_counts()
    {
        Assert.Empty(AiGrowthGate.RunningTools(["explorer", "python"]));
        Assert.Contains(AiGrowthGate.RunningTools(["claude"]), t => t.Key == "claude");
        Assert.Contains(AiGrowthGate.RunningTools(["Code"]), t => t.Key == "copilot");
    }

    [Fact]
    public void One_sample_never_alerts_and_five_GB_in_an_hour_does_once()
    {
        var gate = new AiGrowthGate();
        gate.Record([new(T0, "ollama", 10 * GB)], T0);
        Assert.Empty(gate.FastGrowers(T0, Drive));
        gate.Record([new(T0.AddMinutes(30), "ollama", 16 * GB)], T0.AddMinutes(30));
        var g = Assert.Single(gate.FastGrowers(T0.AddMinutes(30), Drive));
        Assert.Equal("Ollama", g.Tool.Name);
        Assert.Equal(6 * GB, g.GrownBytes);
        gate.Record([new(T0.AddMinutes(40), "ollama", 30 * GB)], T0.AddMinutes(40));
        Assert.Empty(gate.FastGrowers(T0.AddMinutes(40), Drive));   // once a day
    }

    [Fact]
    public void A_small_drive_uses_five_percent()
    {
        Assert.Equal(3 * GB, AiGrowthGate.GrowthThreshold(60 * GB));
        Assert.Equal(5 * GB, AiGrowthGate.GrowthThreshold(Drive));
        var gate = new AiGrowthGate();
        gate.Record([new(T0, "claude", 1 * GB), new(T0.AddMinutes(20), "claude", 4 * GB)], T0.AddMinutes(20));
        Assert.Single(gate.FastGrowers(T0.AddMinutes(20), 60 * GB));
    }

    [Fact]
    public void Warned_state_survives_a_restart()
    {
        var path = Path.Combine(Path.GetTempPath(), $"aigrowth-{Guid.NewGuid():N}.json");
        try
        {
            var gate = new AiGrowthGate(path);
            gate.Record([new(T0, "codex", 0), new(T0.AddMinutes(10), "codex", 6 * GB)], T0.AddMinutes(10));
            Assert.Single(gate.FastGrowers(T0.AddMinutes(10), Drive));

            var again = new AiGrowthGate(path);
            again.Record([new(T0.AddHours(2), "codex", 0), new(T0.AddHours(2.2), "codex", 6 * GB)], T0.AddHours(2.2));
            Assert.Empty(again.FastGrowers(T0.AddHours(2.2), Drive));
            Assert.Equal(T0.AddMinutes(10), AiGrowthGate.LoadWarned(path)["codex"].ToUniversalTime());
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Watch_reports_a_newly_warned_tool_once()
    {
        WatchObservation Obs(DateTime t, Dictionary<string, DateTime>? warned) => new(t, 100 * GB, 0, null, null, null, warned);
        var first = Obs(T0, new());
        var second = Obs(T0.AddMinutes(1), new() { ["cursor"] = T0 });
        var e = Assert.Single(WatchEvents.Next(first, second));
        Assert.Equal("ai-growth", e.Kind);
        Assert.Equal("cursor", e.Tool);
        Assert.Empty(WatchEvents.Next(second, Obs(T0.AddMinutes(2), new() { ["cursor"] = T0 })));
        Assert.Empty(WatchEvents.Next(null, second));   // what was already warned before watching started is not news
    }
}
