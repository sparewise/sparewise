using DevStorage.Core.Analysis;

namespace DevStorage.Core.History;

/// <summary>One thing that grew over the week: what, and by how much.</summary>
public sealed record WeeklyGrower(string LocationId, string DisplayName, long Bytes);

/// <summary>
/// The week in a few facts, from what the app already measured: how free space changed, what grew most,
/// AI models nobody has loaded for a long time, and whether there is room for the next Windows update.
/// Facts only; the window and the CLI word them. Nothing is suggested for removal here.
/// </summary>
public sealed record WeeklySummary
{
    /// <summary>Days the comparison really covers: less than 7 when history is younger than a week.</summary>
    public double Days { get; init; }

    /// <summary>Change in free space on the drive over that span; negative when the drive filled up. Null when not recorded.</summary>
    public long? FreeChangeBytes { get; init; }

    public IReadOnlyList<WeeklyGrower> Growers { get; init; } = [];

    public int UnusedModels { get; init; }
    public long UnusedModelBytes { get; init; }

    /// <summary>Free space now is below what the next monthly Windows update needs.</summary>
    public bool LowForUpdates { get; init; }

    public long FreeBytes { get; init; }

    public bool HasAnything => Growers.Count > 0 || FreeChangeBytes is not null || UnusedModels > 0 || LowForUpdates;
}

public static class WeeklySummaries
{
    public const double Week = 7;

    /// <summary>A model counts as unused after this many days without being loaded.</summary>
    public const int UnusedModelDays = 90;

    /// <summary>Growth smaller than this in a week is noise, not news.</summary>
    public const long WorthMentioningBytes = 200L * 1024 * 1024;

    /// <summary>The week from stored scans. Null when there is no history at all; with one scan only, growth is unknown but the rest still counts.</summary>
    public static WeeklySummary? Build(IReadOnlyList<Snapshot> history, long freeBytes, IReadOnlyList<LocalModel> models, DateTime nowUtc)
    {
        if (history.Count == 0) return null;

        var window = GrowthWindow.Select(history, Week, nowUtc);
        var growers = window is null
            ? []
            : window.Growers.Where(g => g.DeltaBytes >= WorthMentioningBytes).Take(3)
                .Select(g => new WeeklyGrower(g.LocationId, g.DisplayName, g.DeltaBytes)).ToList();

        long? freeChange = window is { } w && w.Baseline.DriveFreeBytes is { } before && w.Baseline.Id != w.Latest.Id
            ? freeBytes - before
            : null;

        var unused = models.Where(m => m.LastUsedUtc is { } used && nowUtc - used > TimeSpan.FromDays(UnusedModelDays)).ToList();

        return new WeeklySummary
        {
            Days = window?.ActualDays ?? 0,
            FreeChangeBytes = freeChange,
            Growers = growers,
            UnusedModels = unused.Count,
            UnusedModelBytes = unused.Sum(m => m.Bytes),
            LowForUpdates = freeBytes < UpdateRoom.MonthlyUpdateBytes,
            FreeBytes = freeBytes
        };
    }
}
