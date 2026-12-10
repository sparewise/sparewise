using DevStorage.Core.Reporting;

namespace DevStorage.Tests;

public sealed class DashboardMathTests
{
    private const long GB = 1024L * 1024 * 1024;

    [Fact]
    public void Ring_arcs_are_in_proportion_and_leave_out_empty_parts()
    {
        var arcs = DriveRing.Layout([("caches", 25 * GB), ("models", 25 * GB), ("none", 0), ("free", 50 * GB)], 100 * GB, 200, 20);

        Assert.Equal(["caches", "models", "free"], arcs.Select(a => a.Key));
        Assert.Equal([0.25, 0.25, 0.5], arcs.Select(a => Math.Round(a.Fraction, 3)));
        Assert.All(arcs, a => Assert.StartsWith("M ", a.PathData));
    }

    [Fact]
    public void A_quarter_arc_from_the_top_ends_at_the_right_side()
    {
        // Centre 100, radius 90: top is (100,10), right side is (190,100).
        Assert.Equal("M 100,10 A 90,90 0 0 1 190,100", DriveRing.Arc(100, 90, 0, 90));
        Assert.Contains(" 0 1 1 ", DriveRing.Arc(100, 90, 0, 270));   // more than half a circle
    }

    [Fact]
    public void Parts_that_add_up_to_more_than_the_drive_never_draw_past_a_full_circle()
    {
        var arcs = DriveRing.Layout([("a", 80 * GB), ("b", 80 * GB)], 100 * GB, 200, 20);

        Assert.Equal(1.0, Math.Round(arcs.Sum(a => a.Fraction), 6));
    }

    [Fact]
    public void Nothing_worth_mentioning_gives_no_recommendations()
    {
        Assert.Empty(Recommendations.Build(new SmartScanFacts { SafeCacheBytes = 100 * 1024 * 1024, StartupOnCount = 2 }));
    }

    [Fact]
    public void A_disk_warning_and_a_drive_filling_up_come_first_then_by_space_freed()
    {
        var list = Recommendations.Build(new SmartScanFacts
        {
            SafeCacheBytes = 28 * GB, SafeCacheCount = 18,
            WindowsFreeableBytes = 13 * GB,
            UnusedAppBytes = 40 * GB, UnusedAppCount = 7,
            AiModelBytes = 64 * GB,
            StartupOnCount = 6,
            DiskNeedsAttention = true,
            DaysUntilFull = 20
        });

        Assert.Equal(
        [
            RecommendationKind.DiskHealth, RecommendationKind.FillingUp,
            RecommendationKind.AiModels, RecommendationKind.UnusedApps, RecommendationKind.SafeCaches,
            RecommendationKind.WindowsExtras, RecommendationKind.Startup
        ], list.Select(r => r.Kind));
    }

    [Fact]
    public void An_update_that_failed_for_space_comes_right_after_a_disk_warning_and_before_caches()
    {
        var need = new DevStorage.Core.Analysis.UpdateRoomNeed(DateTime.UtcNow, "2026-10 Cumulative Update", 10 * GB, 4 * GB);
        var list = Recommendations.Build(new SmartScanFacts { DiskNeedsAttention = true, SafeCacheBytes = 30 * GB, UpdateRoom = need });

        Assert.Equal([RecommendationKind.DiskHealth, RecommendationKind.UpdateRoom, RecommendationKind.SafeCaches], list.Select(r => r.Kind));
        Assert.Equal(4 * GB, list[1].Bytes);   // the room still needed, which the card offers to make
    }

    [Fact]
    public void A_drive_that_fills_up_far_in_the_future_is_not_a_worry()
    {
        Assert.Empty(Recommendations.Build(new SmartScanFacts { DaysUntilFull = 400 }));
    }

    [Fact]
    public void Files_with_no_backup_are_recommended_and_come_first_when_a_disk_is_failing()
    {
        const long gb = 1024L * 1024 * 1024;
        var calm = DevStorage.Core.Reporting.Recommendations.Build(new() { UnbackedBytes = 20 * gb, SafeCacheBytes = 30 * gb, SafeCacheCount = 3 });
        Assert.Equal([DevStorage.Core.Reporting.RecommendationKind.SafeCaches, DevStorage.Core.Reporting.RecommendationKind.Backup], calm.Select(r => r.Kind));
        Assert.Equal(0, calm[1].Count);

        var failing = DevStorage.Core.Reporting.Recommendations.Build(new() { UnbackedBytes = 20 * gb, SafeCacheBytes = 30 * gb, SafeCacheCount = 3, DiskNeedsAttention = true });
        Assert.Equal([DevStorage.Core.Reporting.RecommendationKind.DiskHealth, DevStorage.Core.Reporting.RecommendationKind.Backup, DevStorage.Core.Reporting.RecommendationKind.SafeCaches], failing.Select(r => r.Kind));
        Assert.Equal(1, failing[1].Count);   // the urgent wording

        Assert.DoesNotContain(DevStorage.Core.Reporting.Recommendations.Build(new() { UnbackedBytes = 100 * 1024 * 1024 }), r => r.Kind == DevStorage.Core.Reporting.RecommendationKind.Backup);
        Assert.DoesNotContain(DevStorage.Core.Reporting.Recommendations.Build(new()), r => r.Kind == DevStorage.Core.Reporting.RecommendationKind.Backup);
    }
}

public sealed class RecycleBinRecommendationTests
{
    [Fact]
    public void A_full_Recycle_Bin_gets_its_own_card_and_is_not_counted_twice()
    {
        var list = DevStorage.Core.Reporting.Recommendations.Build(new DevStorage.Core.Reporting.SmartScanFacts { RecycleBinBytes = 18L << 30 });
        var card = Assert.Single(list);
        Assert.Equal(DevStorage.Core.Reporting.RecommendationKind.RecycleBin, card.Kind);
        Assert.Equal(18L << 30, card.Bytes);
    }

    [Fact]
    public void A_nearly_empty_bin_is_not_worth_a_card() =>
        Assert.Empty(DevStorage.Core.Reporting.Recommendations.Build(new DevStorage.Core.Reporting.SmartScanFacts { RecycleBinBytes = 100L << 20 }));
}

public sealed class UnusedCachePartRecommendationTests
{
    [Fact]
    public void A_large_unused_part_of_package_caches_is_recommended_and_a_small_one_is_not()
    {
        var big = DevStorage.Core.Reporting.Recommendations.Build(new DevStorage.Core.Reporting.SmartScanFacts { UnusedCachePartBytes = 3L << 30 });
        Assert.Contains(big, r => r.Kind == DevStorage.Core.Reporting.RecommendationKind.UnusedCacheParts && r.Bytes == 3L << 30);

        var small = DevStorage.Core.Reporting.Recommendations.Build(new DevStorage.Core.Reporting.SmartScanFacts { UnusedCachePartBytes = 100L << 20 });
        Assert.DoesNotContain(small, r => r.Kind == DevStorage.Core.Reporting.RecommendationKind.UnusedCacheParts);
    }
}

public sealed class EditorLeftoverRecommendationTests
{
    [Fact]
    public void Old_editor_extensions_are_recommended_from_500_MB()
    {
        var big = DevStorage.Core.Reporting.Recommendations.Build(new DevStorage.Core.Reporting.SmartScanFacts { EditorLeftoverBytes = 1L << 30 });
        Assert.Contains(big, r => r.Kind == DevStorage.Core.Reporting.RecommendationKind.EditorLeftovers && r.Bytes == 1L << 30);

        var small = DevStorage.Core.Reporting.Recommendations.Build(new DevStorage.Core.Reporting.SmartScanFacts { EditorLeftoverBytes = 100L << 20 });
        Assert.DoesNotContain(small, r => r.Kind == DevStorage.Core.Reporting.RecommendationKind.EditorLeftovers);
    }
}

public sealed class IdleProjectRecommendationTests
{
    [Fact]
    public void Idle_projects_are_recommended_from_500_MB()
    {
        var big = DevStorage.Core.Reporting.Recommendations.Build(new DevStorage.Core.Reporting.SmartScanFacts { IdleProjectBytes = 2L << 30, IdleProjectCount = 5 });
        Assert.Contains(big, r => r.Kind == DevStorage.Core.Reporting.RecommendationKind.IdleProjects && r.Count == 5);
        var small = DevStorage.Core.Reporting.Recommendations.Build(new DevStorage.Core.Reporting.SmartScanFacts { IdleProjectBytes = 100L << 20, IdleProjectCount = 1 });
        Assert.DoesNotContain(small, r => r.Kind == DevStorage.Core.Reporting.RecommendationKind.IdleProjects);
    }
}
