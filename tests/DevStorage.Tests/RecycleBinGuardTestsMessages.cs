using DevStorage.Core.Cleanup;

namespace DevStorage.Tests;

/// <summary>What the Recycle Bin guard says when it refuses: the facts and what to change, never a guess.</summary>
public sealed class RecycleBinGuardMessageTests
{
    private const long GB = 1L << 30;

    [Fact]
    public void Too_large_says_the_size_needed_and_where_to_change_it()
    {
        var text = RecycleBinGuard.Describe(new BinRefusal(BinRefusalKind.TooLarge, "C:", 52 * GB + 300L * 1024 * 1024, 47 * GB));

        Assert.Contains("It is 52.3 GB", text);
        Assert.Contains("maximum on C: (47 GB)", text);
        Assert.Contains("at least 54 GB", text);            // item + 1 GB margin, rounded up to a whole GB
        Assert.Contains("Custom size", text);
    }

    [Fact]
    public void The_size_needed_is_always_a_whole_GB_above_the_item()
    {
        Assert.Equal(2 * GB, RecycleBinGuard.NeededBytes(GB));
        Assert.Equal(3 * GB, RecycleBinGuard.NeededBytes(GB + 1));
        Assert.True(RecycleBinGuard.NeededBytes(40 * GB) > 40 * GB);
    }

    [Fact]
    public void A_bin_turned_off_or_missing_is_named_without_size_advice()
    {
        Assert.Contains("turned off for D:", RecycleBinGuard.Describe(new BinRefusal(BinRefusalKind.TurnedOff, "D:", GB, null)));
        Assert.Contains("E: has no Recycle Bin (it is a removable drive)",
            RecycleBinGuard.Describe(new BinRefusal(BinRefusalKind.NoBin, "E:", GB, null) { DriveKind = "removable" }));
    }
}
