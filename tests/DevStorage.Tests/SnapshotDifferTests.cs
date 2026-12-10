using DevStorage.Core.History;
using DevStorage.Core.Models;

namespace DevStorage.Tests;

public sealed class SnapshotDifferTests
{
    private static Snapshot SnapshotOf(DateTime takenAt, params (string Id, long Size)[] entries) =>
        new()
        {
            TakenAtUtc = takenAt,
            Entries = entries.Select(e => new SnapshotEntry
            {
                LocationId = e.Id,
                DisplayName = e.Id,
                Category = ArtifactCategory.PackageCache,
                SizeBytes = e.Size
            }).ToList()
        };

    private static readonly DateTime LastWeek = new(2026, 9, 14, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Today = new(2026, 9, 21, 0, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Detects_growth()
    {
        var delta = SnapshotDiffer.Compare(
            SnapshotOf(LastWeek, ("docker", 10_000)),
            SnapshotOf(Today, ("docker", 25_000)));

        var docker = delta.Locations.Single();
        Assert.Equal(DeltaKind.Grew, docker.Kind);
        Assert.Equal(15_000, docker.DeltaBytes);
    }

    [Fact]
    public void Detects_shrinkage_as_a_negative_delta()
    {
        var delta = SnapshotDiffer.Compare(
            SnapshotOf(LastWeek, ("npm", 9_000)),
            SnapshotOf(Today, ("npm", 1_000)));

        Assert.Equal(DeltaKind.Shrank, delta.Locations.Single().Kind);
        Assert.Equal(-8_000, delta.TotalDeltaBytes);
    }

    [Fact]
    public void Reports_a_location_that_appeared_on_disk()
    {
        // It was being watched last week and was empty; now it has content.
        var delta = SnapshotDiffer.Compare(
            SnapshotOf(LastWeek, ("ollama", 0)),
            SnapshotOf(Today, ("ollama", 31_000)));

        var ollama = delta.Locations.Single();
        Assert.Equal(DeltaKind.Appeared, ollama.Kind);
        Assert.Equal(31_000, ollama.DeltaBytes);
    }

    [Fact]
    public void A_location_the_previous_scan_never_watched_is_not_called_new()
    {
        // This is what happens when the known-location table gains a row. The
        // data may be months old, so claiming it as this period's growth lies.
        var delta = SnapshotDiffer.Compare(
            SnapshotOf(LastWeek, ("npm", 1_000)),
            SnapshotOf(Today, ("npm", 1_000), ("uv", 4_900_000)));

        var uv = delta.Locations.Single(l => l.LocationId == "uv");

        Assert.Equal(DeltaKind.NotPreviouslyTracked, uv.Kind);
        Assert.Equal(0, uv.DeltaBytes);
        Assert.DoesNotContain(delta.Changed, l => l.LocationId == "uv");
        Assert.Contains(delta.NewlyTracked, l => l.LocationId == "uv");
    }

    [Fact]
    public void Untracked_locations_do_not_inflate_the_total()
    {
        var delta = SnapshotDiffer.Compare(
            SnapshotOf(LastWeek, ("npm", 1_000)),
            SnapshotOf(Today, ("npm", 3_000), ("uv", 9_000_000)));

        Assert.Equal(2_000, delta.TotalDeltaBytes);
    }

    [Fact]
    public void Reports_a_location_that_was_emptied()
    {
        // Still watched, just empty now. Dropping this would understate change.
        var delta = SnapshotDiffer.Compare(
            SnapshotOf(LastWeek, ("gradle", 6_000)),
            SnapshotOf(Today, ("gradle", 0)));

        var gradle = delta.Locations.Single();
        Assert.Equal(DeltaKind.Disappeared, gradle.Kind);
        Assert.Equal(-6_000, gradle.DeltaBytes);
    }

    [Fact]
    public void A_location_dropped_from_the_table_is_not_reported_as_freed_space()
    {
        // The mirror of the newly-tracked case: crediting the user with a
        // cleanup they never performed is the same lie in reverse.
        var delta = SnapshotDiffer.Compare(
            SnapshotOf(LastWeek, ("npm", 1_000), ("retired", 8_000)),
            SnapshotOf(Today, ("npm", 1_000)));

        var retired = delta.Locations.Single(l => l.LocationId == "retired");

        Assert.Equal(DeltaKind.NoLongerTracked, retired.Kind);
        Assert.Equal(0, retired.DeltaBytes);
        Assert.Equal(0, delta.TotalDeltaBytes);
        Assert.DoesNotContain(delta.Changed, l => l.LocationId == "retired");
        Assert.Contains(delta.NoLongerTracked, l => l.LocationId == "retired");
    }

    [Fact]
    public void Only_locations_measured_twice_are_comparable()
    {
        var delta = SnapshotDiffer.Compare(
            SnapshotOf(LastWeek, ("both", 100), ("gone", 200)),
            SnapshotOf(Today, ("both", 300), ("added", 400)));

        Assert.True(delta.Locations.Single(l => l.LocationId == "both").IsComparable);
        Assert.False(delta.Locations.Single(l => l.LocationId == "gone").IsComparable);
        Assert.False(delta.Locations.Single(l => l.LocationId == "added").IsComparable);
        Assert.Equal(200, delta.TotalDeltaBytes);
    }

    [Fact]
    public void Unchanged_locations_are_kept_but_excluded_from_Changed()
    {
        var delta = SnapshotDiffer.Compare(
            SnapshotOf(LastWeek, ("pip", 500), ("npm", 100)),
            SnapshotOf(Today, ("pip", 500), ("npm", 900)));

        Assert.Equal(2, delta.Locations.Count);
        Assert.Equal("npm", delta.Changed.Single().LocationId);
    }

    [Fact]
    public void Orders_by_magnitude_of_change_not_by_direction()
    {
        var delta = SnapshotDiffer.Compare(
            SnapshotOf(LastWeek, ("a", 1_000), ("b", 50_000)),
            SnapshotOf(Today, ("a", 6_000), ("b", 10_000)));

        // b shrank by 40k, a grew by 5k: b is the bigger story.
        Assert.Equal("b", delta.Locations[0].LocationId);
    }

    [Fact]
    public void Total_delta_sums_every_location()
    {
        var delta = SnapshotDiffer.Compare(
            SnapshotOf(LastWeek, ("a", 1_000), ("b", 2_000)),
            SnapshotOf(Today, ("a", 3_000), ("b", 2_500)));

        Assert.Equal(2_500, delta.TotalDeltaBytes);
    }

    [Fact]
    public void Comparing_a_snapshot_with_itself_reports_no_change()
    {
        var snapshot = SnapshotOf(Today, ("a", 1_000), ("b", 2_000));

        var delta = SnapshotDiffer.Compare(snapshot, snapshot);

        Assert.Empty(delta.Changed);
        Assert.Equal(0, delta.TotalDeltaBytes);
    }
}
