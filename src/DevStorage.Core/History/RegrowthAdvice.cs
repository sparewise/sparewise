namespace DevStorage.Core.History;

/// <summary>A cache that was cleared and filled up again quickly, with what lasts better than clearing it again.</summary>
public sealed record GrowsBack(string LocationId, string Name, long SizeBeforeBytes, double DaysToRefill, string Advice);

/// <summary>
/// Clearing a cache that is full again in a few days frees nothing that lasts, and costs a download each time.
/// From the scan history: after the most recent clearing, how fast the cache grew, and so how many days until it
/// is back at 80% of its size before. Within a week, the advice is the tool's own limit or a partial clean instead.
/// Refuses when the history is thin, like the regrowth estimate it builds on.
/// </summary>
public static class RegrowthAdvice
{
    public const double RefillShare = 0.8;
    public const double WithinDays = 7;

    private static readonly Dictionary<string, string> Advice = new(StringComparer.OrdinalIgnoreCase)
    {
        ["gradle-cache"] = "Set a shorter retention instead: sparewise limits gradle --days 14",
        ["docker-wsl"] = "Lower Docker's build cache limit instead (Docker Desktop > Settings > Resources)",
        ["docker-desktop"] = "Lower Docker's build cache limit instead (Docker Desktop > Settings > Resources)",
        ["npm-cache"] = "npm has no size limit; clear only its unused part instead (Reports)",
        ["pip-cache"] = "pip has no size limit; clear only its unused part instead (Reports)",
        ["nuget-http-cache"] = "Clear only its unused part instead (Reports)",
        ["yarn-cache"] = "Clear only its unused part instead (Reports)",
        ["uv-cache"] = "Remove only unused entries instead: uv cache prune",
        ["chrome-cache"] = "Chrome keeps its cache within its own limit; clearing it again only slows browsing",
        ["edge-cache"] = "Edge keeps its cache within its own limit; clearing it again only slows browsing"
    };

    public static IReadOnlyList<GrowsBack> Find(IReadOnlyList<Snapshot> snapshots)
    {
        var found = new List<GrowsBack>();
        foreach (var location in snapshots.OrderBy(s => s.TakenAtUtc)
                     .SelectMany(s => s.Entries.Select(e => (e.LocationId, e.DisplayName, s.TakenAtUtc, e.SizeBytes)))
                     .GroupBy(x => x.LocationId))
        {
            var points = location.Select(x => (x.TakenAtUtc, (double)x.SizeBytes)).ToList();
            var estimate = RegrowthAnalyzer.Estimate(location.Key, points);
            if (estimate is not { Basis: RegrowthBasis.MeasuredAfterCleanup, BytesPerDay: > 0 }) continue;

            // The size just before the most recent clearing: the point before the drop the estimate started from.
            var trough = points.Count - estimate.SnapshotsUsed;
            if (trough < 1) continue;
            var before = points[trough - 1].Item2;
            var days = before * RefillShare / estimate.BytesPerDay;
            if (days > WithinDays) continue;

            found.Add(new GrowsBack(location.Key, location.Last().DisplayName, (long)before, days,
                Advice.GetValueOrDefault(location.Key, "It fills up again within a week; clearing it again frees space only for a few days")));
        }
        return found.OrderByDescending(g => g.SizeBeforeBytes).ToList();
    }
}
