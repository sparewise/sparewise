namespace DevStorage.Core.History;

/// <summary>One location growing fast enough to matter, and how fast.</summary>
public sealed record GrowthCause(string LocationId, string DisplayName, long BytesPerWeek);

/// <summary>Why the drive is filling: the fastest growers, and how much of the loss they explain.</summary>
public sealed record FillCauseResult(IReadOnlyList<GrowthCause> Causes, double ObservedDays, long DriveFreeLostBytes, long ExplainedBytes)
{
    /// <summary>
    /// The drive lost space mostly outside what the app tracks (the person's own
    /// files, other programs), so naming a tracked cause alone would mislead.
    /// </summary>
    public bool MostlyElsewhere => DriveFreeLostBytes > 0 && ExplainedBytes * 3 < DriveFreeLostBytes;
}

/// <summary>
/// "Why is my drive filling up?" in one sentence: from the scan history, the
/// locations that grew fastest over the last two weeks, as a weekly rate
/// ("Teams cache, +2.1 GB a week"), next to how much free space the drive lost
/// in the same time. When the tracked growth explains less than a third of
/// that loss, it says so instead of blaming a cache for space that went
/// elsewhere.
///
/// Like the fill forecast, it refuses rather than guesses: under three days of
/// history, or growth below 100 MB a week, says nothing.
/// </summary>
public static class FillCause
{
    public const long MinimumBytesPerWeek = 100L * 1024 * 1024;
    public const double WindowDays = 14;
    public const double MinimumDays = 3;
    public const int MostCauses = 3;

    public static FillCauseResult? Explain(IReadOnlyList<Snapshot> snapshots, DateTime nowUtc)
    {
        if (GrowthWindow.Select(snapshots, WindowDays, nowUtc) is not { } window) return null;
        var days = window.ActualDays;
        if (days < MinimumDays) return null;

        var growers = window.Growers.Where(g => g.WasTracked).ToList();
        var causes = growers
            .Select(g => new GrowthCause(g.LocationId, g.DisplayName, (long)(g.DeltaBytes / days * 7)))
            .Where(c => c.BytesPerWeek >= MinimumBytesPerWeek)
            .Take(MostCauses)
            .ToList();

        var lost = window.Baseline.DriveFreeBytes is { } before && window.Latest.DriveFreeBytes is { } after
            ? Math.Max(0, before - after)
            : 0;

        return new FillCauseResult(causes, days, lost, growers.Sum(g => g.DeltaBytes));
    }
}
