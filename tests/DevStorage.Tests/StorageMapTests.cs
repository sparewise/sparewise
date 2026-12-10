using DevStorage.Core.Reporting;

namespace DevStorage.Tests;

/// <summary>The storage map layout and the answer card above it.</summary>
public class StorageMapTests
{
    private const double Tolerance = 1e-6;

    private static readonly (string, long)[] Typical =
    [
        ("docker", 77_000), ("ollama", 33_600), ("hf", 30_300), ("npm", 17_000),
        ("wsl", 12_200), ("pip", 3_000), ("gradle", 2_500), ("cargo", 900), ("go", 40), ("tiny", 1)
    ];

    [Fact]
    public void Every_tile_has_the_area_of_its_share_and_the_box_is_filled()
    {
        var tiles = Treemap.Layout(Typical, 800, 300);
        var total = Typical.Sum(t => (double)t.Item2);

        Assert.Equal(Typical.Length, tiles.Count);
        foreach (var tile in tiles)
            Assert.Equal(tile.Weight / total * 800 * 300, tile.Width * tile.Height, 3);

        Assert.Equal(800 * 300, tiles.Sum(t => t.Width * t.Height), 3);
    }

    [Fact]
    public void Tiles_stay_inside_the_box_and_never_overlap()
    {
        var tiles = Treemap.Layout(Typical, 640, 200);

        foreach (var t in tiles)
        {
            Assert.True(t.X >= -Tolerance && t.Y >= -Tolerance, $"{t.Id} starts outside");
            Assert.True(t.X + t.Width <= 640 + Tolerance && t.Y + t.Height <= 200 + Tolerance, $"{t.Id} ends outside");
        }

        for (var i = 0; i < tiles.Count; i++)
        for (var j = i + 1; j < tiles.Count; j++)
        {
            var a = tiles[i]; var b = tiles[j];
            var overlapW = Math.Min(a.X + a.Width, b.X + b.Width) - Math.Max(a.X, b.X);
            var overlapH = Math.Min(a.Y + a.Height, b.Y + b.Height) - Math.Max(a.Y, b.Y);
            Assert.False(overlapW > Tolerance && overlapH > Tolerance, $"{a.Id} overlaps {b.Id}");
        }
    }

    [Fact]
    public void Tiles_are_kept_near_square_rather_than_thin_slices()
    {
        var even = Enumerable.Range(0, 12).Select(i => ($"item{i}", 100L)).ToList();

        var tiles = Treemap.Layout(even, 600, 400);

        foreach (var t in tiles)
            Assert.True(Math.Max(t.Width / t.Height, t.Height / t.Width) < 3, $"{t.Id} is {t.Width:F0}x{t.Height:F0}");
    }

    [Fact]
    public void The_largest_item_is_at_the_top_left()
    {
        var tiles = Treemap.Layout(Typical, 800, 300);

        Assert.Equal("docker", tiles[0].Id);
        Assert.Equal(0, tiles[0].X);
        Assert.Equal(0, tiles[0].Y);
    }

    [Fact]
    public void Empty_zero_and_single_inputs_behave()
    {
        Assert.Empty(Treemap.Layout([], 100, 100));
        Assert.Empty(Treemap.Layout([("a", 10)], 0, 100));

        var one = Assert.Single(Treemap.Layout([("a", 10), ("gone", 0), ("neg", -5)], 100, 50));
        Assert.Equal((0.0, 0.0, 100.0, 50.0), (one.X, one.Y, one.Width, one.Height));
    }

    [Fact]
    public void The_answer_counts_only_what_the_delete_rules_allow()
    {
        var hero = HeroSummary.Build([(10L * 1024 * 1024 * 1024, true), (5L * 1024 * 1024 * 1024, false), (0, true)]);

        Assert.Equal(10L * 1024 * 1024 * 1024, hero.SafeBytes);
        Assert.Equal(1, hero.SafeCount);
        Assert.Equal("You can free 10.0 GB", hero.Headline);
        Assert.Contains("1 cache rebuilds by itself", hero.Detail);
        Assert.Contains("15.0 GB found", hero.Detail);
        Assert.Contains("the space comes back when you empty it", hero.Detail);
        Assert.Equal(2.0 / 3, hero.SafeFraction, 6);
    }

    [Fact]
    public void With_nothing_clearable_the_answer_does_not_promise_space()
    {
        var hero = HeroSummary.Build([(5_000, false)]);

        Assert.Equal(0, hero.SafeBytes);
        Assert.DoesNotContain("can be cleared", hero.Headline);
        Assert.Contains("how to remove it properly", hero.Detail);
    }

    [Fact]
    public void With_nothing_found_it_says_so()
    {
        var hero = HeroSummary.Build([]);

        Assert.Equal("Nothing found", hero.Headline);
        Assert.Equal(0, hero.SafeFraction);
    }
}
