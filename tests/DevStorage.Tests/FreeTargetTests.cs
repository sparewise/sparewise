using DevStorage.Core.Engine;

namespace DevStorage.Tests;

public sealed class FreeTargetTests
{
    private const long Gb = 1024L * 1024 * 1024;

    [Fact]
    public void A_small_amount_takes_the_smallest_cache_that_covers_it_not_the_largest()
    {
        var chosen = FreeTarget.Choose([("npm", 17 * Gb), ("pip", 3 * Gb), ("temp", 1 * Gb)], 2 * Gb);

        Assert.Equal(["pip"], chosen);
    }

    [Fact]
    public void A_large_amount_starts_with_the_largest_and_finishes_with_the_smallest_that_covers_the_rest()
    {
        var chosen = FreeTarget.Choose([("npm", 17 * Gb), ("pip", 3 * Gb), ("temp", 1 * Gb), ("uv", 5 * Gb)], 20 * Gb);

        // 17 first; 3 still needed and "pip" covers it exactly.
        Assert.Equal(["npm", "pip"], chosen);
    }

    [Fact]
    public void When_there_is_not_enough_everything_is_offered()
    {
        var chosen = FreeTarget.Choose([("npm", 2 * Gb), ("pip", 1 * Gb)], 50 * Gb);

        Assert.Equal(["npm", "pip"], chosen);
    }

    [Fact]
    public void Nothing_is_chosen_for_nothing_and_empty_caches_are_never_chosen()
    {
        Assert.Empty(FreeTarget.Choose([("npm", 2 * Gb)], 0));
        Assert.Empty(FreeTarget.Choose([("empty", 0)], 1 * Gb));
    }
}
