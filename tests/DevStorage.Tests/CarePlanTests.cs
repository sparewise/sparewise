using DevStorage.Core.Reporting;
using Xunit;

namespace DevStorage.Tests;

public sealed class CarePlanTests
{
    [Fact]
    public void Safe_things_are_ticked_at_first_and_updates_and_disk_cleanup_are_not()
    {
        var plan = CarePlan.Build(cacheCount: 3, cacheBytes: 500, junkCount: 2, junkBytes: 70, startupLeftovers: 1, appUpdates: 4, diskCleanupBytes: 900);

        Assert.True(plan.Get(CareKind.Caches)!.OnByDefault);
        Assert.True(plan.Get(CareKind.WindowsJunk)!.OnByDefault);
        Assert.True(plan.Get(CareKind.StartupLeftovers)!.OnByDefault);
        Assert.False(plan.Get(CareKind.AppUpdates)!.OnByDefault);
        Assert.False(plan.Get(CareKind.WindowsDiskCleanup)!.OnByDefault);
        Assert.True(plan.Get(CareKind.WindowsDiskCleanup)!.NeedsAdministrator);
        Assert.Equal(570, plan.SafeBytes);   // caches + junk only: what goes to the Recycle Bin with the default ticks
    }

    [Fact]
    public void Nothing_found_means_nothing_offered()
    {
        var plan = CarePlan.Build(0, 0, 0, 0, 0, 0, 0);
        Assert.True(plan.IsEmpty);
        Assert.Equal(0, plan.SafeBytes);
    }
}
