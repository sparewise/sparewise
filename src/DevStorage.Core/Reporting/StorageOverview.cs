using DevStorage.Core.Cleanup;
using DevStorage.Core.Models;
using DevStorage.Core.Scanning;

namespace DevStorage.Core.Reporting;

/// <summary>The parts the drive is shown in, largest meaning first. Free is always last.</summary>
public enum OverviewPart { SafeToClear, AiModels, Containers, DeveloperTools, OtherCaches, WindowsAppsAndFiles, Free }

public sealed record OverviewSlice(OverviewPart Part, long Bytes);

/// <summary>One named thing on the drive, for "what is the biggest".</summary>
public sealed record OverviewItem(string Id, string Name, long Bytes, bool SafeToClear);

/// <summary>
/// "Why is my drive full?" in one answer that the window, the CLI and agents all share: the drive
/// in parts (what can be cleared, AI models, containers and virtual disks, developer tools,
/// other caches, everything else, free), the biggest named items, and one plain sentence.
/// Built from a scan; safety comes from the same rules as deletion (<see cref="CleanupSafety"/>).
/// </summary>
public sealed record StorageOverview
{
    public required string Drive { get; init; }
    public required long TotalBytes { get; init; }
    public required long FreeBytes { get; init; }
    public long UsedBytes => TotalBytes - FreeBytes;
    public int PercentFull => TotalBytes > 0 ? (int)Math.Round(100.0 * UsedBytes / TotalBytes) : 0;

    /// <summary>Every part, free last; sums to the drive's size.</summary>
    public required IReadOnlyList<OverviewSlice> Slices { get; init; }

    /// <summary>Found locations, largest first.</summary>
    public required IReadOnlyList<OverviewItem> Biggest { get; init; }

    public long SafeToClearBytes => Bytes(OverviewPart.SafeToClear);
    public int SafeToClearCount => Biggest.Count(i => i.SafeToClear);
    public bool HasScan { get; init; }

    public long Bytes(OverviewPart part) => Slices.FirstOrDefault(s => s.Part == part)?.Bytes ?? 0;

    public static StorageOverview Build(DriveCapacity drive, IReadOnlyList<ScanResult> results, IReadOnlyList<ArtifactLocation> locations)
    {
        var byId = locations.ToDictionary(l => l.Id);
        var items = results
            .Where(r => r.Exists && r.SizeBytes > 0 && byId.ContainsKey(r.LocationId))
            .GroupBy(r => r.ResolvedPath, StringComparer.OrdinalIgnoreCase).Select(g => g.First())
            .Select(r => (Result: r, Safe: CleanupSafety.Evaluate(byId[r.LocationId], r.ResolvedPath).CanDelete))
            .ToList();

        // A folder listed inside another (Chocolatey's cache inside Temp) is counted once: the outer one adds only the rest.
        var own = NestedSizes.Exclusive(items.Select(i => (i.Result.ResolvedPath, i.Result.SizeBytes)).ToList());
        var ownOf = items.Select((item, n) => (item, n)).ToDictionary(x => x.item.Result, x => own[x.n]);
        long Sum(Func<(ScanResult Result, bool Safe), bool> f) => items.Where(f).Sum(i => ownOf[i.Result]);
        var found = items.Sum(i => ownOf[i.Result]);
        var safe = Sum(i => i.Safe);
        var models = Sum(i => !i.Safe && i.Result.Category == ArtifactCategory.AiModels);
        var containers = Sum(i => !i.Safe && i.Result.Category == ArtifactCategory.Containers);
        var dev = Sum(i => !i.Safe && i.Result.Category is ArtifactCategory.IdeCache or ArtifactCategory.ProjectArtifact);
        var otherFound = Math.Max(0, found - safe - models - containers - dev);
        var everythingElse = Math.Max(0, drive.UsedBytes - found);

        return new StorageOverview
        {
            Drive = drive.Name,
            TotalBytes = drive.TotalBytes,
            FreeBytes = drive.FreeBytes,
            HasScan = items.Count > 0,
            Slices =
            [
                new(OverviewPart.SafeToClear, safe), new(OverviewPart.AiModels, models), new(OverviewPart.Containers, containers),
                new(OverviewPart.DeveloperTools, dev), new(OverviewPart.OtherCaches, otherFound),
                new(OverviewPart.WindowsAppsAndFiles, everythingElse), new(OverviewPart.Free, drive.FreeBytes)
            ],
            Biggest = items.OrderByDescending(i => i.Result.SizeBytes)
                .Select(i => new OverviewItem(i.Result.LocationId,
                    Locations.ChromiumAppCacheProvider.Describe(i.Result.LocationId, i.Result.DisplayName), i.Result.SizeBytes, i.Safe)).ToList()
        };
    }

    /// <summary>The plain English sentence for the CLI and agents (the window words it in the reader's language).</summary>
    public string Describe()
    {
        var head = $"{Drive} is {PercentFull}% full ({Size(FreeBytes)} free of {Size(TotalBytes)}).";
        if (!HasScan) return head + " Scan to see what is using it.";
        var named = Slices.Where(s => s.Part is not (OverviewPart.Free or OverviewPart.SafeToClear) && s.Bytes > 0)
            .OrderByDescending(s => s.Bytes).Take(4)
            .Select(s => $"{Label(s.Part)} {Size(s.Bytes)}");
        var safe = SafeToClearBytes > 0
            ? $" {Size(SafeToClearBytes)} can be freed: caches that rebuild by themselves."
            : " Nothing found rebuilds by itself right now.";
        return $"{head} Biggest: {string.Join(", ", named)}.{safe}";
    }

    public static string Label(OverviewPart part) => part switch
    {
        OverviewPart.SafeToClear => "rebuilds by itself",
        OverviewPart.AiModels => "AI models",
        OverviewPart.Containers => "containers and virtual disks",
        OverviewPart.DeveloperTools => "editors and project files",
        OverviewPart.OtherCaches => "other caches and tools",
        OverviewPart.WindowsAppsAndFiles => "Windows, apps and your files",
        _ => "free"
    };

    public static string Size(long bytes)
    {
        double b = bytes;
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        var u = 0;
        while (b >= 1024 && u < units.Length - 1) { b /= 1024; u++; }
        return u == 0 ? $"{b:0} B" : $"{b:0.0} {units[u]}";
    }
}
