using DevStorage.Core.Analysis;
using DevStorage.Core.Scanning;

namespace DevStorage.Tests;

public sealed class SpeedStepsTests
{
    private const long G = 1L << 30;

    [Fact]
    public void A_full_drive_asks_for_just_enough_to_reach_85_percent()
    {
        var i = new SlowInputs(new DriveCapacity { Name = @"C:\", TotalBytes = 500 * G, FreeBytes = 30 * G }, MemoryPressure.Plenty, TimeSpan.Zero, []);
        var step = Assert.Single(SpeedSteps.For(i, SlowCheck.Assess(i)));
        Assert.Equal("free_space_goal", step.Tool);
        Assert.Equal("45GB", step.Arguments["size"]);     // 470 used, 425 allowed
        Assert.False(step.PersonDecides);
    }

    [Fact]
    public void Startup_programs_are_never_chosen_by_the_agent()
    {
        var names = Enumerable.Range(0, 9).Select(n => $"App{n}").ToList();
        var i = new SlowInputs(null, MemoryPressure.Plenty, TimeSpan.Zero, names);
        var step = Assert.Single(SpeedSteps.For(i, SlowCheck.Assess(i)));
        Assert.Equal("plan_system_actions", step.Tool);
        Assert.True(step.PersonDecides);
        Assert.Contains("App8", step.Say);
    }

    [Fact]
    public void A_restart_is_left_to_the_person()
    {
        var i = new SlowInputs(null, MemoryPressure.Plenty, TimeSpan.FromDays(10), []);
        var step = Assert.Single(SpeedSteps.For(i, SlowCheck.Assess(i)));
        Assert.Null(step.Tool);
        Assert.True(step.PersonDecides);
    }
}

public sealed class SmallDriveTests
{
    private const long G = 1L << 30;
    private static DriveCapacity Drive(long totalGb, long freeGb) => new() { Name = @"C:\", TotalBytes = totalGb * G, FreeBytes = freeGb * G };

    [Fact]
    public void A_64_GB_school_laptop_is_low_before_10_percent()
    {
        var d = Drive(64, 8);                       // 87.5% full, but under the 10 GB an update needs
        Assert.True(d.Low);
        Assert.False(Drive(1000, 150).Low);         // 15% free on a big drive is fine
        Assert.True(Drive(1000, 90).Low);           // under 10% free
        var f = Assert.Single(SlowCheck.Assess(new SlowInputs(d, MemoryPressure.Plenty, TimeSpan.Zero, [])));
        Assert.Equal(SlowCause.DriveFull, f.Cause);
        Assert.Contains("only 8.0 GB free", f.Text);
    }

    [Fact]
    public void The_agent_is_asked_for_the_room_an_update_needs()
    {
        var i = new SlowInputs(Drive(64, 8), MemoryPressure.Plenty, TimeSpan.Zero, []);
        var step = Assert.Single(SpeedSteps.For(i, SlowCheck.Assess(i)));
        Assert.Equal("2GB", step.Arguments["size"]);   // 85% would allow 9.6 GB free; an update needs 10
    }
}
