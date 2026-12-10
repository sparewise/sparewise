using DevStorage.Core.Analysis;

namespace DevStorage.Tests;

public sealed class MemoryHistoryTests
{
    private const long M = 1L << 20;
    private static readonly DateTime T0 = new(2026, 10, 1, 0, 0, 0, DateTimeKind.Utc);

    private static MemorySample At(double hours, params (string Name, long Mb)[] programs) =>
        new(T0.AddHours(hours), programs.ToDictionary(p => p.Name, p => p.Mb * M, StringComparer.OrdinalIgnoreCase));

    [Fact]
    public void A_program_that_kept_climbing_for_days_is_named()
    {
        var g = Assert.Single(MemoryHistory.Growers([
            At(0, ("Discord", 600), ("Code", 1500)),
            At(24, ("Discord", 1400), ("Code", 1600)),
            At(48, ("Discord", 2600), ("Code", 1500)),
            At(60, ("Discord", 3100), ("Code", 1550))]));
        Assert.Equal("Discord", g.Name);
        Assert.Equal(600 * M, g.FromBytes);
        Assert.Equal(TimeSpan.FromHours(60), g.Over);
    }

    [Fact]
    public void A_restart_resets_the_climb()
    {
        Assert.Empty(MemoryHistory.Growers([
            At(0, ("Discord", 600)),
            At(24, ("Discord", 2000)),
            At(25),                                  // closed
            At(30, ("Discord", 1100)),
            At(36, ("Discord", 1300))]));
    }

    [Fact]
    public void Memory_that_drops_on_the_way_or_is_big_by_design_is_not_a_leak() =>
        Assert.Empty(MemoryHistory.Growers([
            At(0, ("Browser", 500), ("Vm", 4000)),
            At(24, ("Browser", 2500), ("Vm", 4100)),
            At(30, ("Browser", 1200), ("Vm", 4000)),     // freed memory: not a steady climb
            At(48, ("Browser", 2600), ("Vm", 4050))]));

    [Fact]
    public void Samples_are_kept_once_an_hour_for_a_week_with_small_programs_left_out()
    {
        var file = Path.Combine(Path.GetTempPath(), "mh-" + Guid.NewGuid().ToString("N") + ".jsonl");
        try
        {
            Assert.True(MemoryHistory.Record([("a", 200 * M), ("a", 100 * M), ("tiny", 5 * M)], T0, file));
            Assert.False(MemoryHistory.Record([("a", 300 * M)], T0.AddMinutes(20), file));     // within the hour
            Assert.True(MemoryHistory.Record([("a", 300 * M)], T0.AddDays(8), file));           // the first is now too old
            var s = Assert.Single(MemoryHistory.Load(file));
            Assert.Equal(300 * M, s.Programs["A"]);
            Assert.Equal(T0.AddDays(8), s.Utc);
        }
        finally { File.Delete(file); }
    }
}
