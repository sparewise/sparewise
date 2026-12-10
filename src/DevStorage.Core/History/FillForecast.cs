namespace DevStorage.Core.History;

/// <summary>When the drive runs out, if nothing changes.</summary>
public sealed record FillEstimate
{
    public required double DaysUntilFull { get; init; }

    /// <summary>Negative when free space is recovering.</summary>
    public required double BytesPerDay { get; init; }

    /// <summary>
    /// The plausible range around <see cref="DaysUntilFull"/>: from the steeper and gentler pairwise trends
    /// (the 25th and 75th percentile of the pairwise slopes). Equal to DaysUntilFull when there are too few pairs.
    /// </summary>
    public double EarliestDays { get; init; }
    public double LatestDays { get; init; }

    public required int SnapshotsUsed { get; init; }
    public required double ObservedDays { get; init; }

    public DateTime FullOnUtc(DateTime nowUtc) => nowUtc.AddDays(DaysUntilFull);
}

/// <summary>
/// Projects when a drive fills, from recorded free space over time.
///
/// This is the one thing storage history can say that a point-in-time scanner
/// structurally cannot, and it is the argument for keeping the app installed.
///
/// It refuses far more often than it answers. A projection from two scans an
/// hour apart, or from a week where a large download happened to land, is worse
/// than no projection: it is confidently wrong, and being confidently wrong
/// about someone's disk is how a tool stops being believed.
/// </summary>
public static class FillForecast
{
    /// <summary>Fewer points than this is an anecdote, not a trend.</summary>
    public const int MinimumSnapshots = 3;

    /// <summary>A day of history cannot speak to a month of behaviour.</summary>
    public static readonly TimeSpan MinimumSpan = TimeSpan.FromDays(3);

    /// <summary>Beyond this the answer is "not soon", which needs no number.</summary>
    public const double MaximumUsefulDays = 365;

    /// <summary>A newest scan older than this is too old to forecast from.</summary>
    public const double MaximumStaleDays = 30;

    public static FillEstimate? Estimate(IReadOnlyList<Snapshot> snapshots, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(snapshots);

        // Only snapshots that recorded the drive can speak about the drive.
        // Older ones predate the column and are silently unusable rather than
        // quietly wrong.
        var points = snapshots
            .Where(s => s.DriveFreeBytes is not null && s.DriveTotalBytes > 0)
            .OrderBy(s => s.TakenAtUtc)
            .Select(s => (Time: s.TakenAtUtc, Free: (double)s.DriveFreeBytes!.Value))
            .ToList();

        if (points.Count < MinimumSnapshots) return null;

        var span = points[^1].Time - points[0].Time;
        if (span < MinimumSpan) return null;

        // Theil-Sen: the median of the slopes between every pair of scans. A least-squares line is pulled
        // hard by one large download or one clean-up; the median of pairwise slopes ignores up to about
        // 29 % of wild points, so one model pull no longer moves the date by weeks. Pairs closer than an
        // hour say nothing about a trend and are skipped.
        var slopes = new List<double>();
        for (var i = 0; i < points.Count; i++)
            for (var j = i + 1; j < points.Count; j++)
            {
                var days = (points[j].Time - points[i].Time).TotalDays;
                if (days >= 1.0 / 24) slopes.Add((points[j].Free - points[i].Free) / days);
            }
        if (slopes.Count == 0) return null;
        slopes.Sort();

        var slope = Percentile(slopes, 0.5); // bytes of free space gained per day

        // Free space flat or growing: the drive is not filling, so say nothing
        // rather than project a date centuries out.
        if (slope >= 0) return null;

        // Counted from now, not from the last scan: "full in 20 days" measured two weeks ago is
        // full in 6 days today. History older than a month cannot speak for today at all.
        var sinceLast = (nowUtc - points[^1].Time).TotalDays;
        if (sinceLast > MaximumStaleDays) return null;

        var currentFree = points[^1].Free;
        var daysUntilFull = currentFree / -slope - Math.Max(0, sinceLast);
        if (daysUntilFull <= 0) return null;   // the line says full already, and the drive is not: the trend broke

        if (double.IsNaN(daysUntilFull) || double.IsInfinity(daysUntilFull)) return null;
        if (daysUntilFull > MaximumUsefulDays) return null;

        // The range: the steeper quarter of trends fills it sooner, the gentler quarter later (a gentle or
        // rising trend means "not within a year", capped there rather than shown as never).
        double DaysAt(double s) => s < 0 ? Math.Min(MaximumUsefulDays, Math.Max(0, currentFree / -s - Math.Max(0, sinceLast))) : MaximumUsefulDays;
        var earliest = Math.Min(daysUntilFull, DaysAt(Percentile(slopes, 0.25)));
        var latest = Math.Max(daysUntilFull, DaysAt(Percentile(slopes, 0.75)));

        return new FillEstimate
        {
            DaysUntilFull = daysUntilFull,
            EarliestDays = earliest,
            LatestDays = latest,
            BytesPerDay = -slope,
            SnapshotsUsed = points.Count,
            ObservedDays = span.TotalDays
        };
    }

    /// <summary>Linear interpolation between the closest ranks of a sorted list.</summary>
    internal static double Percentile(IReadOnlyList<double> sorted, double p)
    {
        var rank = p * (sorted.Count - 1);
        var lo = (int)Math.Floor(rank);
        var hi = (int)Math.Ceiling(rank);
        return sorted[lo] + (sorted[hi] - sorted[lo]) * (rank - lo);
    }

    /// <summary>
    /// Phrased to carry its own uncertainty. "In about five weeks" invites a
    /// decision; "on 29 October" invites belief the data does not support.
    /// </summary>
    public static string Describe(FillEstimate estimate) => estimate.DaysUntilFull switch
    {
        < 7 => $"At this rate the drive is full within a week (about {estimate.DaysUntilFull:F0} days)",
        < 60 => $"At this rate the drive is full in about {estimate.DaysUntilFull / 7:F0} weeks",
        _ => $"At this rate the drive is full in about {estimate.DaysUntilFull / 30:F0} months"
    };
}
