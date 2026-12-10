namespace DevStorage.Core.Reporting;

/// <summary>What a recommendation is about; the window gives each its words, icon and action.</summary>
public enum RecommendationKind
{
    DiskHealth,
    SafeCaches,
    UnusedApps,
    WindowsExtras,
    AiModels,
    Leftovers,
    Startup,
    FillingUp,
    /// <summary>The person's own folders hold this much with no backup the app can see.</summary>
    Backup,
    /// <summary>Windows Update could not install an update because the drive was full; Bytes is the room still needed (0: there is room now).</summary>
    UpdateRoom,
    /// <summary>The Recycle Bin holds this much: what was cleared and deleted only frees space once it is emptied.</summary>
    RecycleBin,
    /// <summary>The part of package caches nothing has read for 90 days, which can be cleared on its own.</summary>
    UnusedCacheParts,
    /// <summary>Extension folders VS Code, Cursor, Windsurf or Antigravity no longer use (older versions, unfinished installs).</summary>
    EditorLeftovers,
    /// <summary>Build folders of projects nobody changed for six months (from the remembered projects folder); Count is the projects.</summary>
    IdleProjects
}

public sealed record Recommendation(RecommendationKind Kind, long Bytes, int Count, int Priority);

/// <summary>Everything a Smart Scan learned, as numbers.</summary>
public sealed record SmartScanFacts
{
    public long SafeCacheBytes { get; init; }
    public int SafeCacheCount { get; init; }
    public long UnusedAppBytes { get; init; }
    public int UnusedAppCount { get; init; }
    public long WindowsFreeableBytes { get; init; }
    public long AiModelBytes { get; init; }
    public long LeftoverBytes { get; init; }
    public int LeftoverCount { get; init; }
    public int StartupOnCount { get; init; }
    public bool DiskNeedsAttention { get; init; }
    public int? DaysUntilFull { get; init; }

    /// <summary>Bytes of the person's own folders with no backup the app can see; null until checked.</summary>
    public long? UnbackedBytes { get; init; }

    /// <summary>An update that failed for lack of space, from Windows Update's own log; null when none.</summary>
    public DevStorage.Core.Analysis.UpdateRoomNeed? UpdateRoom { get; init; }

    /// <summary>What the Recycle Bin holds; not counted in WindowsFreeableBytes.</summary>
    public long RecycleBinBytes { get; init; }

    /// <summary>Package cache files nothing has read for 90 days (npm, pip, NuGet, Yarn), which can be cleared alone.</summary>
    public long UnusedCachePartBytes { get; init; }

    /// <summary>Editor extension folders no profile uses.</summary>
    public long EditorLeftoverBytes { get; init; }

    /// <summary>Build folders of projects unchanged for six months, and how many projects hold them.</summary>
    public long IdleProjectBytes { get; init; }
    public int IdleProjectCount { get; init; }
}

/// <summary>
/// Turns a Smart Scan into a short, ordered list of things worth doing, like
/// CleanMyMac's Smart Care. Only what is worth someone's attention is listed:
/// small amounts are left out rather than padding the list, and a disk warning
/// always comes first. Every action still goes through the same confirmations
/// and safety rules as doing it by hand.
/// </summary>
public static class Recommendations
{
    public const long WorthMentioningBytes = 500L * 1024 * 1024;   // 500 MB
    public const int ManyStartupApps = 5;
    public const int SoonFullDays = 60;
    public const long BackupWorthBytes = 1024L * 1024 * 1024;   // 1 GB
    public const long RecycleBinWorthBytes = 1024L * 1024 * 1024;   // 1 GB

    public static IReadOnlyList<Recommendation> Build(SmartScanFacts f)
    {
        var list = new List<Recommendation>();

        if (f.DiskNeedsAttention) list.Add(new(RecommendationKind.DiskHealth, 0, 0, 0));
        // Windows itself could not update: security fixes wait until there is room, so it ranks with the disk warning.
        if (f.UpdateRoom is { } update) list.Add(new(RecommendationKind.UpdateRoom, update.ShortfallBytes, 0, 1));
        if (f.DaysUntilFull is { } days && days <= SoonFullDays) list.Add(new(RecommendationKind.FillingUp, 0, days, 1));
        if (f.SafeCacheBytes >= WorthMentioningBytes) list.Add(new(RecommendationKind.SafeCaches, f.SafeCacheBytes, f.SafeCacheCount, 2));
        if (f.WindowsFreeableBytes >= WorthMentioningBytes) list.Add(new(RecommendationKind.WindowsExtras, f.WindowsFreeableBytes, 0, 3));
        // Old versions in package caches: space that lasts, and the next install downloads nothing it still uses.
        if (f.UnusedCachePartBytes >= WorthMentioningBytes) list.Add(new(RecommendationKind.UnusedCacheParts, f.UnusedCachePartBytes, 0, 2));
        // Space a clean-up already "freed" that is not free yet: the person finishes it by emptying the bin.
        if (f.IdleProjectBytes >= WorthMentioningBytes && f.IdleProjectCount > 0) list.Add(new(RecommendationKind.IdleProjects, f.IdleProjectBytes, f.IdleProjectCount, 4));
        if (f.EditorLeftoverBytes >= WorthMentioningBytes) list.Add(new(RecommendationKind.EditorLeftovers, f.EditorLeftoverBytes, 0, 4));
        if (f.RecycleBinBytes >= RecycleBinWorthBytes) list.Add(new(RecommendationKind.RecycleBin, f.RecycleBinBytes, 0, 3));
        if (f.UnusedAppBytes >= WorthMentioningBytes && f.UnusedAppCount > 0) list.Add(new(RecommendationKind.UnusedApps, f.UnusedAppBytes, f.UnusedAppCount, 4));
        if (f.AiModelBytes >= WorthMentioningBytes) list.Add(new(RecommendationKind.AiModels, f.AiModelBytes, 0, 5));
        if (f.LeftoverCount > 0) list.Add(new(RecommendationKind.Leftovers, f.LeftoverBytes, f.LeftoverCount, 6));
        if (f.StartupOnCount >= ManyStartupApps) list.Add(new(RecommendationKind.Startup, 0, f.StartupOnCount, 7));
        // Files with no copy matter most when the disk itself is failing: then it comes right after the disk warning.
        if (f.UnbackedBytes is { } unbacked && unbacked >= BackupWorthBytes)
            list.Add(new(RecommendationKind.Backup, unbacked, f.DiskNeedsAttention ? 1 : 0, f.DiskNeedsAttention ? 1 : 8));

        // Urgent first, then by how much space each frees.
        return list.OrderBy(r => r.Priority <= 1 ? r.Priority : 2).ThenByDescending(r => r.Bytes).ThenBy(r => r.Priority).ToList();
    }
}
