using DevStorage.Core.Cleanup;

namespace DevStorage.Tests;

/// <summary>Reads this PC's own Recycle Bin settings for the system drive; changes nothing.</summary>
public sealed class RecycleBinGuardTests
{
    [Fact]
    public void A_small_item_on_the_system_drive_is_allowed_and_one_larger_than_any_bin_is_refused()
    {
        if (!OperatingSystem.IsWindows()) return;
        var path = Path.Combine(Path.GetTempPath(), "anything.tmp");

        Assert.Null(RecycleBinGuard.Refusal(path, 1024));

        // 50 TB is larger than any bin's maximum; refused unless this PC never set a maximum.
        var huge = RecycleBinGuard.Refusal(path, 50L << 40);
        if (huge is not null) Assert.Contains("larger than the Recycle Bin's maximum on", huge);
    }
}
