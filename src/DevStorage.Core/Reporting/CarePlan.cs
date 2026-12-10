namespace DevStorage.Core.Reporting;

public enum CareKind { Caches, WindowsJunk, StartupLeftovers, AppUpdates, WindowsDiskCleanup }

/// <summary>One line of Smart Care: what it is, how many, how big, and whether it is ticked at first.</summary>
public sealed record CareItem(CareKind Kind, int Count, long Bytes, bool OnByDefault, bool NeedsAdministrator);

/// <summary>
/// Smart Care: the safe things a Smart Scan found, done together after one question. The rules for
/// what is ticked at first live here so every front end offers the same: caches that rebuild by
/// themselves, old Windows junk and sign-in entries of uninstalled apps are ticked; app updates
/// (an app may close) and Windows' own Disk Cleanup (asks for administrator permission) are not.
/// </summary>
public sealed record CarePlan(IReadOnlyList<CareItem> Items)
{
    public static CarePlan Build(int cacheCount, long cacheBytes, int junkCount, long junkBytes,
        int startupLeftovers, int appUpdates, long diskCleanupBytes)
    {
        var items = new List<CareItem>();
        if (cacheCount > 0) items.Add(new(CareKind.Caches, cacheCount, cacheBytes, OnByDefault: true, NeedsAdministrator: false));
        if (junkCount > 0) items.Add(new(CareKind.WindowsJunk, junkCount, junkBytes, OnByDefault: true, NeedsAdministrator: false));
        if (startupLeftovers > 0) items.Add(new(CareKind.StartupLeftovers, startupLeftovers, 0, OnByDefault: true, NeedsAdministrator: false));
        if (appUpdates > 0) items.Add(new(CareKind.AppUpdates, appUpdates, 0, OnByDefault: false, NeedsAdministrator: false));
        if (diskCleanupBytes > 0) items.Add(new(CareKind.WindowsDiskCleanup, 1, diskCleanupBytes, OnByDefault: false, NeedsAdministrator: true));
        return new CarePlan(items);
    }

    public CareItem? Get(CareKind kind) => Items.FirstOrDefault(i => i.Kind == kind);
    public bool Has(CareKind kind) => Get(kind) is not null;
    public bool IsEmpty => Items.Count == 0;

    /// <summary>What the ticked-at-first lines move to the Recycle Bin: the "You can safely free" number.</summary>
    public long SafeBytes => Items.Where(i => i.OnByDefault && i.Kind is CareKind.Caches or CareKind.WindowsJunk).Sum(i => i.Bytes);
}
