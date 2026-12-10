namespace DevStorage.Core.History;

/// <summary>Free space on the drive as the last scan of one day recorded it.</summary>
public sealed record FreeSpaceDay(DateOnly Day, long FreeBytes, long TotalBytes);

/// <summary>
/// Free space over time, one point per day, from the scans already stored. It answers "did that clean-up
/// really give space back, and did it stay?" with the drive's own numbers, before and after, and is what a
/// chart or an agent reads. Days without a scan are left out rather than filled in: a guessed point would be
/// a number the drive never reported.
/// </summary>
public static class FreeSpaceHistory
{
    public const int DefaultDays = 30;

    public static IReadOnlyList<FreeSpaceDay> Daily(IReadOnlyList<Snapshot> snapshots, DateTime nowUtc, int days = DefaultDays)
    {
        ArgumentNullException.ThrowIfNull(snapshots);
        if (days <= 0) return [];
        var from = DateOnly.FromDateTime(nowUtc.ToLocalTime()).AddDays(-(days - 1));
        return snapshots
            .Where(s => s.DriveFreeBytes is not null && s.DriveTotalBytes is > 0 && s.TakenAtUtc <= nowUtc)
            .GroupBy(s => DateOnly.FromDateTime(s.TakenAtUtc.ToLocalTime()))
            .Where(g => g.Key >= from)
            .OrderBy(g => g.Key)
            .Select(g => g.MaxBy(s => s.TakenAtUtc)!)
            .Select(s => new FreeSpaceDay(DateOnly.FromDateTime(s.TakenAtUtc.ToLocalTime()), s.DriveFreeBytes!.Value, s.DriveTotalBytes!.Value))
            .ToList();
    }
}
