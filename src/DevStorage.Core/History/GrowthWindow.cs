namespace DevStorage.Core.History;

public sealed record GrowthWindowResult(Snapshot Baseline, Snapshot Latest, StorageDelta Delta)
{
    public double ActualDays => (Latest.TakenAtUtc - Baseline.TakenAtUtc).TotalDays;

    /// <summary>Locations that grew, largest growth first. Only comparable locations count.</summary>
    public IReadOnlyList<LocationDelta> Growers =>
        Delta.Locations.Where(l => l.DeltaBytes > 0).OrderByDescending(l => l.DeltaBytes).ToList();
}

/// <summary>
/// "What filled my disk?" over a span of days, from the stored history.
///
/// The baseline is the latest snapshot at least the requested number of days
/// old. If history is shorter, the oldest snapshot is used and the result says
/// how many days it really covers, rather than pretending to a longer span.
/// </summary>
public static class GrowthWindow
{
    public static GrowthWindowResult? Select(IReadOnlyList<Snapshot> snapshots, double days, DateTime? nowUtc = null)
    {
        if (snapshots.Count < 2) return null;

        var ordered = snapshots.OrderBy(s => s.TakenAtUtc).ToList();
        var latest = ordered[^1];
        var cutoff = (nowUtc ?? latest.TakenAtUtc).AddDays(-days);

        var baseline = ordered.LastOrDefault(s => s.TakenAtUtc <= cutoff) ?? ordered[0];
        if (baseline.Id == latest.Id && baseline.TakenAtUtc == latest.TakenAtUtc) return null;

        return new GrowthWindowResult(baseline, latest, SnapshotDiffer.Compare(baseline, latest));
    }
}
