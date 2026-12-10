using System.IO.Enumeration;
using DevStorage.Core.Scanning;

namespace DevStorage.Core.Analysis;

/// <summary>How much of one cache has not been read for a while.</summary>
public sealed record CacheAge(string LocationId, string Name, string Path, long TotalBytes, long StaleBytes, int StaleFiles, int Days)
{
    public double StaleShare => TotalBytes > 0 ? (double)StaleBytes / TotalBytes : 0;
}

/// <summary>
/// Clearing a whole package cache makes the next build download everything again, even the packages used
/// yesterday. Most of a big cache is usually old versions nothing reads any more. Windows records when each
/// file was last read, so the part unused for N days can be measured exactly, file by file, from the folder
/// listing alone (no file is opened, so no date is disturbed).
///
/// Only measured where Windows keeps last-read dates on this drive: without them a download date says nothing
/// about use, and a guess here would be presented as a fact. Nothing is removed here.
/// </summary>
public static class CacheStaleness
{
    public const int DefaultDays = 90;

    /// <summary>Package caches whose files are read in place when used, so a last-read date means "last used".</summary>
    public static readonly string[] CacheIds = ["npm-cache", "pip-cache", "uv-cache", "yarn-cache", "nuget-http-cache", "gradle-cache", "maven-repo", "cargo-registry", "go-modcache"];

    /// <summary>Null when last-read dates are not kept, or the folder is missing.</summary>
    public static CacheAge? Measure(string locationId, string name, string path, LastAccessAvailability availability,
        DateTime nowUtc, int days = DefaultDays)
    {
        if (availability != LastAccessAvailability.Enabled || !Directory.Exists(path)) return null;
        var cutoff = nowUtc - TimeSpan.FromDays(days);
        long total = 0, stale = 0;
        var staleFiles = 0;
        // Big caches fan out into many folders: each top-level folder is walked on its own, side by side.
        List<string> folders;
        try { folders = [.. Directory.EnumerateDirectories(path)]; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
        var loose = new List<string> { path };
        // One folder often holds nearly everything (uv puts it all under archive-v0): go a level or two deeper.
        for (var depth = 0; depth < 2 && folders.Count < 16; depth++)
        {
            var next = new List<string>();
            foreach (var folder in folders)
            {
                try { next.AddRange(Directory.EnumerateDirectories(folder)); loose.Add(folder); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { next.Add(folder); }
            }
            folders = next;
        }
        var parts = new (long Total, long Stale, int Files)[folders.Count + loose.Count];
        for (var i = 0; i < loose.Count; i++) parts[folders.Count + i] = Walk(loose[i], cutoff, recurse: false);
        Parallel.For(0, folders.Count, new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount / 2, 2, 6) },
            i => parts[i] = Walk(folders[i], cutoff, recurse: true));
        foreach (var p in parts) { total += p.Total; stale += p.Stale; staleFiles += p.Files; }
        return new CacheAge(locationId, name, path, total, stale, staleFiles, days);
    }

    /// <summary>
    /// Caches where each file stands alone, so a missing one is simply fetched again on the next install
    /// (npm checks every package against its hash; pip and NuGet treat a missing entry as not cached).
    /// Only these offer "clear the unused part". Caches with linked internals (uv, Cargo, Go, Maven,
    /// Gradle) are cleaned by their own tool instead, which knows what still refers to what.
    /// </summary>
    public static readonly string[] PartlyClearable = ["npm-cache", "pip-cache", "nuget-http-cache", "yarn-cache"];

    /// <summary>The tool's own command for clearing only unused entries, where it has one.</summary>
    public static string? ToolCommandFor(string locationId) => locationId switch
    {
        "uv-cache" => "uv cache prune",
        "cargo-registry" => "cargo cache --autoclean",
        "gradle-cache" => "Gradle removes entries unused for 30 days by itself",
        _ => null
    };

    /// <summary>The files nobody has read for the period, for setting aside. Same rules as <see cref="Measure"/>.</summary>
    public static IReadOnlyList<string> StaleFiles(string path, LastAccessAvailability availability, DateTime nowUtc, int days = DefaultDays)
    {
        if (availability != LastAccessAvailability.Enabled || !Directory.Exists(path)) return [];
        var cutoff = nowUtc - TimeSpan.FromDays(days);
        try
        {
            return new FileSystemEnumerable<string>(path, (ref FileSystemEntry e) => e.ToFullPath(),
                new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint })
            {
                ShouldIncludePredicate = (ref FileSystemEntry e) => !e.IsDirectory && e.LastAccessTimeUtc.UtcDateTime < cutoff
            }.ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>
    /// Sets aside the unused part of one cache in the undo window (put back with sparewise undo). Refuses caches
    /// that are not <see cref="PartlyClearable"/>. Returns the hold, or why nothing was done.
    /// </summary>
    public static (Cleanup.HeldItem? Held, string? Problem) ClearUnusedPart(CacheAge age, Cleanup.UndoWindow undo,
        LastAccessAvailability availability, DateTime nowUtc, string? runId = null)
    {
        if (!PartlyClearable.Contains(age.LocationId)) return (null, "this cache is cleaned by its own tool");
        var files = StaleFiles(age.Path, availability, nowUtc, age.Days);
        if (files.Count == 0) return (null, "nothing in it is unused");
        var result = undo.HoldFiles(age.Path, files, age.Name + " (unused part)", runId: runId, nowUtc: nowUtc);
        return result.Held ? (result.Item, null) : (null, result.Error);
    }

    private static (long Total, long Stale, int Files) Walk(string folder, DateTime cutoff, bool recurse)
    {
        long total = 0, stale = 0;
        var files = 0;
        try
        {
            foreach (var (length, read) in new FileSystemEnumerable<(long Length, DateTime Read)>(folder,
                (ref FileSystemEntry e) => (e.Length, e.LastAccessTimeUtc.UtcDateTime),
                new EnumerationOptions { RecurseSubdirectories = recurse, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint })
            { ShouldIncludePredicate = (ref FileSystemEntry e) => !e.IsDirectory })
            {
                total += length;
                if (read < cutoff) { stale += length; files++; }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return (total, stale, files);
    }

    /// <summary>The known package caches on this PC that exist, measured. Empty without last-read dates.</summary>
    public static IReadOnlyList<CacheAge> MeasureKnown(LastAccessAvailability availability, DateTime nowUtc, int days = DefaultDays) =>
        Locations.KnownLocations.All.Where(l => CacheIds.Contains(l.Id)).AsParallel()
            .Select(l => Measure(l.Id, l.DisplayName, Environment.ExpandEnvironmentVariables(l.PathTemplate), availability, nowUtc, days))
            .OfType<CacheAge>().Where(a => a.StaleBytes > 0).OrderByDescending(a => a.StaleBytes).ToList();
}
