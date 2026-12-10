using DevStorage.Core.Locations;
using DevStorage.Core.Models;

namespace DevStorage.Core.Scanning;

public interface IKnownLocationScanner
{
    Task<IReadOnlyList<ScanResult>> ScanAsync(
        IProgress<ScanProgress>? progress = null,
        CancellationToken ct = default);
}

/// <summary>
/// Sizes every known location. Needs no elevation: everything in the table lives
/// under the user profile (STACK-DECISIONS.md, Finding 4).
/// </summary>
public sealed class KnownLocationScanner : IKnownLocationScanner
{
    private readonly Lazy<IReadOnlyList<ArtifactLocation>> _lazyLocations;
    private IReadOnlyList<ArtifactLocation> _locations => _lazyLocations.Value;
    private readonly IPathResolver _resolver;
    private readonly IDirectorySizer _sizer;

    public KnownLocationScanner(
        IReadOnlyList<ArtifactLocation>? locations = null,
        IPathResolver? resolver = null,
        IDirectorySizer? sizer = null)
        : this(locations is null ? null : () => locations, resolver, sizer)
    {
    }

    /// <summary>
    /// The locations are found the first time a scan needs them, not here: finding them reads the registry and
    /// many folders (over a second), and the window builds its scanner on its own thread before it appears.
    /// </summary>
    public KnownLocationScanner(
        Func<IReadOnlyList<ArtifactLocation>>? locations,
        IPathResolver? resolver = null,
        IDirectorySizer? sizer = null)
    {
        _lazyLocations = new(locations ?? (() => CompositeLocationProvider.Default.GetLocations()));
        _resolver = resolver ?? new PathResolver();
        _sizer = sizer ?? new DirectorySizer();
        // Only the default resolver and sizer give results worth sharing: a caller's own (a test's fake, or a sizer
        // counting whole clusters) measures differently and must neither use nor fill the kept results.
        _shareable = resolver is null && sizer is null;
    }

    private readonly bool _shareable;

    /// <summary>How many locations are sized at once: up to 8 for the window, fewer for the notification area's scans.</summary>
    public int MaxParallel { get; init; } = Math.Min(Environment.ProcessorCount, 8);

    public async Task<IReadOnlyList<ScanResult>> ScanAsync(
        IProgress<ScanProgress>? progress = null,
        CancellationToken ct = default)
    {
        var total = _locations.Count;
        var completed = 0;
        var results = new ScanResult[total];

        // Locations are sized concurrently: the scan is I/O-bound and a single
        // large tree (Docker, WSL) otherwise dominates wall-clock time. Bounded,
        // because unbounded parallelism on a spinning disk is slower, not faster.
        await Parallel.ForEachAsync(
            Enumerable.Range(0, total),
            new ParallelOptions
            {
                MaxDegreeOfParallelism = Math.Max(1, MaxParallel),
                CancellationToken = ct
            },
            async (index, token) =>
            {
                var location = _locations[index];
                var result = await ScanOneAsync(location, token).ConfigureAwait(false);
                results[index] = result;

                var done = Interlocked.Increment(ref completed);
                progress?.Report(new ScanProgress(location.DisplayName, done, total, result));
            }).ConfigureAwait(false);

        return results
            .OrderByDescending(r => r.SizeBytes)
            .ToList();
    }

    /// <summary>
    /// How long a location's measurement may be reused by a later scan in the same process. Zero (the default) measures
    /// every time. The MCP server sets a few minutes: an assistant calls scan, then plan_free_space, then
    /// storage_overview, and each measured the whole drive again for about a minute. Anything that changes the disk
    /// calls <see cref="ForgetRecent"/>.
    /// </summary>
    public static TimeSpan ReuseRecentFor { get; set; } = TimeSpan.Zero;

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (DateTime AtUtc, ScanResult Result)> Recent = new();

    /// <summary>Drops every kept measurement: the next scan measures everything again.</summary>
    public static void ForgetRecent() => Recent.Clear();

    private async Task<ScanResult> ScanOneAsync(ArtifactLocation location, CancellationToken ct)
    {
        var reuse = ReuseRecentFor > TimeSpan.Zero && _shareable;
        if (reuse && Recent.TryGetValue(location.Id, out var kept) && DateTime.UtcNow - kept.AtUtc < ReuseRecentFor)
            return kept.Result;

        var measured = await MeasureOneAsync(location, ct).ConfigureAwait(false);
        if (reuse) Recent[location.Id] = (DateTime.UtcNow, measured);
        return measured;
    }

    private async Task<ScanResult> MeasureOneAsync(ArtifactLocation location, CancellationToken ct)
    {
        var resolved = _resolver.Resolve(location.PathTemplate);

        // An unresolvable template or a missing directory just means the tool is
        // not installed. That is a normal outcome, not an error.
        if (resolved is null || !Directory.Exists(resolved))
        {
            return new ScanResult
            {
                LocationId = location.Id,
                DisplayName = location.DisplayName,
                Category = location.Category,
                ResolvedPath = resolved ?? location.PathTemplate,
                Exists = false
            };
        }

        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        var size = await _sizer.MeasureAsync(resolved, ct).ConfigureAwait(false);
        var elapsed = System.Diagnostics.Stopwatch.GetElapsedTime(started);

        return new ScanResult
        {
            LocationId = location.Id,
            DisplayName = location.DisplayName,
            Category = location.Category,
            ResolvedPath = resolved,
            Exists = true,
            SizeBytes = size.SizeBytes,
            FileCount = size.FileCount,
            LastWriteUtc = size.LastWriteUtc,
            LastAccessUtc = size.LastAccessUtc,
            LargestFileAccessUtc = size.LargestFileAccessUtc,
            LargestFileBytes = size.LargestFileBytes,
            SkippedReparsePoints = size.SkippedReparsePoints,
            DeniedDirectories = size.DeniedDirectories,
            Elapsed = elapsed,
            ErrorNote = size.DeniedDirectories > 0
                ? $"{size.DeniedDirectories} directories could not be read; size is a lower bound."
                : null
        };
    }
}
