namespace DevStorage.Core.History;

/// <summary>How a regrowth rate was obtained, which decides how strongly it can be stated.</summary>
public enum RegrowthBasis
{
    /// <summary>Measured after an actual shrink (a cleanup) on this machine.</summary>
    MeasuredAfterCleanup,

    /// <summary>
    /// No cleanup in the history, so only the ordinary growth rate is known. Caches
    /// usually regrow faster straight after a cleanup than they grow normally, so
    /// this understates regrowth and must be presented as an estimate.
    /// </summary>
    SteadyGrowth
}

/// <summary>How fast one location grows back, and what that means for a cleanup now.</summary>
public sealed record RegrowthEstimate
{
    public required string LocationId { get; init; }
    public required double BytesPerDay { get; init; }
    public required RegrowthBasis Basis { get; init; }
    public required int SnapshotsUsed { get; init; }
    public required double ObservedDays { get; init; }

    /// <summary>
    /// Of <paramref name="currentBytes"/> freed now, how much is still free after
    /// <paramref name="days"/>. Never negative and never more than was freed.
    /// </summary>
    public long LastingSaving(long currentBytes, double days = 30)
    {
        if (currentBytes <= 0) return 0;
        var regrown = Math.Max(0, BytesPerDay) * Math.Max(0, days);
        return (long)Math.Max(0, currentBytes - Math.Min(currentBytes, regrown));
    }
}

/// <summary>
/// Estimates how quickly each location grows back after being cleared, from the
/// snapshot history already stored for "what changed?".
///
/// Every cleaner reports what it freed; none says what stays freed. A cache that
/// is back to full size in a week was barely worth clearing, and saying so is the
/// honest answer. Like <see cref="FillForecast"/>, this refuses whenever the
/// history is too thin to support a number.
/// </summary>
public static class RegrowthAnalyzer
{
    /// <summary>A drop this large, both relatively and absolutely, counts as a cleanup.</summary>
    public const double ShrinkFraction = 0.5;
    public const long ShrinkMinimumBytes = 100L * 1024 * 1024;

    /// <summary>After a cleanup: the trough plus at least one later point, a day apart.</summary>
    public static readonly TimeSpan MinimumSpanAfterCleanup = TimeSpan.FromDays(1);

    /// <summary>Without a cleanup: the same bar as the fill forecast.</summary>
    public const int MinimumSteadySnapshots = 3;
    public static readonly TimeSpan MinimumSteadySpan = TimeSpan.FromDays(3);

    public static IReadOnlyDictionary<string, RegrowthEstimate> Analyse(IReadOnlyList<Snapshot> snapshots)
    {
        ArgumentNullException.ThrowIfNull(snapshots);

        var series = snapshots
            .OrderBy(s => s.TakenAtUtc)
            .SelectMany(s => s.Entries.Select(e => (e.LocationId, Point: (s.TakenAtUtc, (double)e.SizeBytes))))
            .GroupBy(x => x.LocationId, x => x.Point);

        var estimates = new Dictionary<string, RegrowthEstimate>();

        foreach (var location in series)
        {
            if (Estimate(location.Key, location.ToList()) is { } estimate)
                estimates[location.Key] = estimate;
        }

        return estimates;
    }

    public static RegrowthEstimate? Estimate(string locationId, IReadOnlyList<(DateTime Time, double Bytes)> points)
    {
        if (points.Count < 2) return null;

        // The most recent cleanup is the one that describes current behaviour.
        var trough = -1;
        for (var i = points.Count - 1; i >= 1; i--)
        {
            var before = points[i - 1].Bytes;
            var after = points[i].Bytes;

            if (before - after >= ShrinkMinimumBytes && after <= before * (1 - ShrinkFraction))
            {
                trough = i;
                break;
            }
        }

        if (trough >= 0)
        {
            var regrowth = points.Skip(trough).ToList();
            var span = regrowth[^1].Time - regrowth[0].Time;

            // A cleanup with nothing measured after it says nothing about regrowth
            // yet, and falling back to the pre-cleanup trend would mix two regimes.
            if (regrowth.Count < 2 || span < MinimumSpanAfterCleanup) return null;

            return new RegrowthEstimate
            {
                LocationId = locationId,
                BytesPerDay = Math.Max(0, Slope(regrowth)),
                Basis = RegrowthBasis.MeasuredAfterCleanup,
                SnapshotsUsed = regrowth.Count,
                ObservedDays = span.TotalDays
            };
        }

        var steadySpan = points[^1].Time - points[0].Time;
        if (points.Count < MinimumSteadySnapshots || steadySpan < MinimumSteadySpan) return null;

        return new RegrowthEstimate
        {
            LocationId = locationId,
            BytesPerDay = Math.Max(0, Slope(points)),
            Basis = RegrowthBasis.SteadyGrowth,
            SnapshotsUsed = points.Count,
            ObservedDays = steadySpan.TotalDays
        };
    }

    /// <summary>Least-squares bytes per day. Two points reduce to the plain difference.</summary>
    private static double Slope(IReadOnlyList<(DateTime Time, double Bytes)> points)
    {
        var origin = points[0].Time;
        var xs = points.Select(p => (p.Time - origin).TotalDays).ToArray();
        var ys = points.Select(p => p.Bytes).ToArray();

        var meanX = xs.Average();
        var meanY = ys.Average();

        double numerator = 0, denominator = 0;
        for (var i = 0; i < xs.Length; i++)
        {
            numerator += (xs[i] - meanX) * (ys[i] - meanY);
            denominator += (xs[i] - meanX) * (xs[i] - meanX);
        }

        return denominator == 0 ? 0 : numerator / denominator;
    }
}
