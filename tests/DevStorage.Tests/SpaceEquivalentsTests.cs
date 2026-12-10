using DevStorage.Core.Reporting;
using Xunit;

namespace DevStorage.Tests;

public sealed class SpaceEquivalentsTests
{
    [Theory]
    [InlineData(0L, 0L, 0L)]
    [InlineData(-5L, 0L, 0L)]
    [InlineData(15_700_000_000L, 3900L, 44L)]    // 3,925 photos, 44.8 minutes
    [InlineData(400_000_000L, 100L, 1L)]
    [InlineData(40_000_000L, 10L, 0L)]
    public void Freed_space_is_said_in_photos_and_minutes_of_video(long bytes, long photos, long minutes) =>
        Assert.Equal((photos, minutes), SpaceEquivalents.For(bytes));

    [Theory]
    [InlineData(99L, 99L)]
    [InlineData(3925L, 3900L)]
    [InlineData(18_456L, 18_000L)]
    public void Large_counts_are_rounded_down_to_two_figures(long n, long expected) =>
        Assert.Equal(expected, SpaceEquivalents.Friendly(n));
}
