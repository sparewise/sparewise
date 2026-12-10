using DevStorage.Core.Reporting;

namespace DevStorage.Tests;

/// <summary>
/// Chocolatey's cache is listed on its own and also lies inside Temp, which is listed too. Each row keeps its full
/// size, but the totals (Home's headline, the overview's parts) once counted those bytes twice.
/// </summary>
public sealed class NestedSizesTests
{
    [Fact]
    public void A_folder_inside_another_is_counted_once_in_a_total()
    {
        var own = NestedSizes.Exclusive([(@"C:\Users\a\AppData\Local\Temp", 1000), (@"C:\Users\a\AppData\Local\Temp\chocolatey", 300)]);
        Assert.Equal([700L, 300L], own);
        Assert.Equal(1000, own.Sum());
    }

    [Fact]
    public void Only_the_nearest_holder_gives_up_the_bytes()
    {
        var own = NestedSizes.Exclusive([(@"C:\a", 1000), (@"C:\a\b", 400), (@"C:\a\b\c", 100)]);
        Assert.Equal([600L, 300L, 100L], own);
        Assert.Equal(1000, own.Sum());
    }

    [Fact]
    public void A_name_that_only_starts_the_same_is_not_inside()
    {
        var own = NestedSizes.Exclusive([(@"C:\cache", 500), (@"C:\cache-old", 200), (@"C:\CACHE\x", 50)]);
        Assert.Equal([450L, 200L, 50L], own);
    }

    [Fact]
    public void A_holder_measured_smaller_than_what_is_inside_never_goes_below_zero()
    {
        var own = NestedSizes.Exclusive([(@"C:\t", 100), (@"C:\t\x", 300)]);
        Assert.Equal([0L, 300L], own);
    }
}
