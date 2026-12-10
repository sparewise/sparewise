using DevStorage.Core.Analysis;
using DevStorage.Core.Scanning;

namespace DevStorage.Tests;

public sealed class SlowCheckTests
{
    private const long G = 1L << 30;

    private static DriveCapacity Drive(long total, long free) => new() { Name = @"C:\", TotalBytes = total * G, FreeBytes = free * G };

    [Fact]
    public void A_healthy_pc_gets_no_findings() =>
        Assert.Empty(SlowCheck.Assess(new SlowInputs(Drive(500, 200), MemoryPressure.Plenty, TimeSpan.FromDays(1), ["OneDrive"])));

    [Fact]
    public void Every_cause_is_found_most_serious_first()
    {
        var startup = Enumerable.Range(0, 9).Select(i => $"App{i}").ToList();
        var found = SlowCheck.Assess(new SlowInputs(Drive(500, 20), MemoryPressure.Short, TimeSpan.FromDays(12), startup));
        Assert.Equal([SlowCause.DriveFull, SlowCause.MemoryShort, SlowCause.LongUptime, SlowCause.ManyStartupApps], found.Select(f => f.Cause));
        Assert.Contains("96%", found[0].Text);
        Assert.Contains("12 days", found[2].Text);
        Assert.Contains("9 programs", found[3].Text);
    }

    [Fact]
    public void Tight_memory_is_mentioned_but_never_as_short()
    {
        var found = Assert.Single(SlowCheck.Assess(new SlowInputs(Drive(500, 200), MemoryPressure.Tight, TimeSpan.Zero, [])));
        Assert.Equal(SlowCause.MemoryTight, found.Cause);
    }

    [Fact]
    public void An_unknown_drive_is_not_called_full() =>
        Assert.Empty(SlowCheck.Assess(new SlowInputs(null, MemoryPressure.Plenty, TimeSpan.Zero, [])));
}

public sealed class PowerPlanTests
{
    [Theory]
    [InlineData(true, true, false, true)]
    [InlineData(true, false, true, true)]
    [InlineData(false, true, true, false)]   // on battery, saving power is right
    [InlineData(true, false, false, false)]
    public void Saving_power_is_only_flagged_while_plugged_in(bool plugged, bool saverPlan, bool batterySaver, bool flagged) =>
        Assert.Equal(flagged, PowerPlan.SlowsPluggedIn(new PowerState(plugged, saverPlan, batterySaver)));

    [Fact]
    public void Power_saving_while_plugged_in_comes_right_after_memory() =>
        Assert.Equal(SlowCause.PowerSaving, Assert.Single(SlowCheck.Assess(new SlowInputs(null, MemoryPressure.Plenty, TimeSpan.Zero, [], PowerSavingPluggedIn: true))).Cause);
}

public sealed class BrowserMemoryTests
{
    private static readonly MemoryUser Edge = new("msedge", 3L << 30, 40, false);

    [Fact]
    public void A_big_browser_is_named_only_when_memory_is_tight()
    {
        Assert.Empty(SlowCheck.Assess(new SlowInputs(null, MemoryPressure.Plenty, TimeSpan.Zero, [], BigBrowsers: [Edge])));
        var found = SlowCheck.Assess(new SlowInputs(null, MemoryPressure.Tight, TimeSpan.Zero, [], BigBrowsers: [Edge]));
        Assert.Equal([SlowCause.BrowserMemory, SlowCause.MemoryTight], found.Select(f => f.Cause));
        Assert.Contains("Microsoft Edge uses 3.0 GB", found[0].Text);
        Assert.Contains("edge://settings/system", found[0].Fix);
    }
}

public sealed class HardDiskTests
{
    [Fact]
    public void Windows_on_a_hard_disk_is_named_right_after_a_full_drive() =>
        Assert.Equal(SlowCause.HardDisk, Assert.Single(SlowCheck.Assess(new SlowInputs(null, MemoryPressure.Plenty, TimeSpan.Zero, [], SystemOnHardDisk: true))).Cause);
}
