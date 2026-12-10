using System.IO.Enumeration;
using DevStorage.Core.Models;

namespace DevStorage.Core.Scanning;

public interface IDirectorySizer
{
    Task<DirectorySize> MeasureAsync(string path, CancellationToken ct = default);
}

/// <summary>
/// Measures a directory tree.
///
/// Built on <see cref="FileSystemEnumerable{T}"/> rather than DirectoryInfo:
/// the enumerator hands back the length, attributes and write time already
/// present in the OS find data, so sizing a large tree costs one syscall per
/// entry instead of several. On a Docker or model directory with hundreds of
/// thousands of files that is the difference between seconds and a minute.
///
/// Rules that matter for correctness (MILESTONE-1.md §6):
///   * reparse points are skipped, never followed — junctions otherwise cause
///     both double-counting and infinite loops, and this is where size numbers
///     most often silently diverge from other tools
///   * a denied or vanished directory is recorded and the scan continues
///   * cancellation is honoured promptly
/// </summary>
public sealed partial class DirectorySizer : IDirectorySizer
{
    /// <summary>
    /// Files at or above this size get a per-file probe for their true on-disk
    /// size and hard-link identity. Below it the logical length is used as-is:
    /// a probe opens a handle, and doing that a million times would cost more
    /// than the error it removes. Small-file error is accepted on purpose.
    /// </summary>
    public const long ProbeThresholdBytes = 64L * 1024 * 1024;

    /// <summary>Sparse or compressed: the only attributes that make on-disk size
    /// differ from logical length, and they are free to read from find data.</summary>
    private const FileAttributes SizeDistortingAttributes =
        FileAttributes.SparseFile | FileAttributes.Compressed;

    /// <summary>
    /// How many of a location's top-level folders are walked at once. One large
    /// location (a big npm cache, Docker) otherwise sets the whole scan's time on
    /// a single core while the others sit idle. Kept small because locations are
    /// already scanned in parallel with each other.
    /// </summary>
    /// <summary>How far down the tree the split may go looking for enough folders.</summary>
    private const int MaxSplitDepth = 4;

    private static int SubtreeParallelism => Math.Clamp(Environment.ProcessorCount / 2, 2, 4);

    /// <summary>
    /// The path is only built for a file that will be probed: making a string for
    /// every one of a few hundred thousand cache files was a large share of the
    /// cost of walking them.
    /// </summary>
    private readonly record struct Entry(
        string? Path, long Length, DateTime LastWriteUtc, DateTime LastAccessUtc,
        FileAttributes Attributes);

    private readonly bool _probeEveryFile;
    private readonly bool _wholeClusters;

    /// <param name="probeEveryFile">
    /// Ask Windows for the true on-disk size of every file, not only large or
    /// flagged ones. Needed after transparent (WOF) compression, whose files carry
    /// no attribute saying they are compressed. Slower, so used only where a
    /// measured saving is reported.
    /// </param>
    /// <param name="wholeClusters">
    /// Count each file in the whole disk blocks (clusters) it occupies, as Windows does for "size on disk".
    /// Only matters where there are very many small files (node_modules, build output), where it adds a fifth to
    /// a third; files small enough to live inside the file table itself take no block and are counted as they are.
    /// </param>
    public DirectorySizer(bool probeEveryFile = false, bool wholeClusters = false)
    {
        _probeEveryFile = probeEveryFile;
        _wholeClusters = wholeClusters;
    }

    /// <summary>Files up to this size are usually stored inside the NTFS file table record, taking no cluster.</summary>
    internal const long ResidentLimitBytes = 700;

    /// <summary>The bytes a file of this length occupies in whole clusters.</summary>
    internal static long OnClusters(long length, long cluster) =>
        length <= ResidentLimitBytes || cluster <= 0 ? length : (length + cluster - 1) / cluster * cluster;

    /// <summary>The cluster size of the volume holding <paramref name="path"/>; 0 when Windows does not say.</summary>
    internal static long ClusterSize(string path)
    {
        if (!OperatingSystem.IsWindows()) return 0;
        var root = System.IO.Path.GetPathRoot(System.IO.Path.GetFullPath(path));
        return root is not null && GetDiskFreeSpace(root, out var sectors, out var bytes, out _, out _) ? (long)sectors * bytes : 0;
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, EntryPoint = "GetDiskFreeSpaceW")]
    private static extern bool GetDiskFreeSpace(string root, out uint sectorsPerCluster, out uint bytesPerSector, out uint freeClusters, out uint totalClusters);

    public Task<DirectorySize> MeasureAsync(string path, CancellationToken ct = default) =>
        Task.Run(() => Measure(path, _probeEveryFile, _wholeClusters ? ClusterSize(path) : 0, ct), ct);

    /// <summary>Everything one walk accumulates; walks of separate subtrees are merged.</summary>
    internal sealed class Tally
    {
        public long TotalBytes;
        public long LogicalBytes;
        public int FileCount;
        public int Denied;
        public int DuplicateLinks;
        public DateTime? Newest;
        public DateTime? NewestAccess;

        // The biggest file in the tree and when it was last read. A location's
        // newest access time is a poor signal on its own: one touched manifest
        // makes 33 GB of model weights look freshly used. The bulk of the bytes
        // is what the question "is this still used?" is actually about.
        public long LargestFileBytes;
        public DateTime? LargestFileAccess;

        public void Add(Tally other)
        {
            TotalBytes += other.TotalBytes;
            LogicalBytes += other.LogicalBytes;
            FileCount += other.FileCount;
            Denied += other.Denied;
            DuplicateLinks += other.DuplicateLinks;
            if (other.Newest > Newest || Newest is null) Newest = other.Newest ?? Newest;
            if (other.NewestAccess > NewestAccess || NewestAccess is null) NewestAccess = other.NewestAccess ?? NewestAccess;
            if (other.LargestFileBytes > LargestFileBytes)
            {
                LargestFileBytes = other.LargestFileBytes;
                LargestFileAccess = other.LargestFileAccess;
            }
        }
    }

    private static DirectorySize Measure(string path, bool probeEveryFile, long cluster, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
            return DirectorySize.Empty;

        // Stores that hard-link many small files to each other: their names were
        // counted once each, which put uv's cache a quarter (over 1 GB) above the
        // bytes it holds on this machine. Only these get the per-file probe.
        var byFileIds = IsHardLinkStore(path);
        probeEveryFile |= byFileIds;

        // Identities of large hard-linked files already counted in this tree,
        // shared by every subtree walk so a file linked into two of them is still
        // counted once. Scoped to one location: links spanning two separate
        // locations are still counted twice, which is a known limitation.
        var seenLinks = new System.Collections.Concurrent.ConcurrentDictionary<(uint, ulong), byte>();

        // Split the tree into subtrees to walk in parallel. Real caches are often
        // one folder deep before they fan out (~/.npm/_cacache/content-v2/...),
        // so the split goes down a few levels until there is enough to share.
        // Files in the levels passed through are counted here, not recursed into.
        var total = new Tally();
        var subtrees = new List<string> { path };

        for (var depth = 0; depth < MaxSplitDepth && subtrees.Count < SubtreeParallelism * 4; depth++)
        {
            var next = new List<string>();

            foreach (var folder in subtrees)
            {
                total.Add(Walk(folder, recurse: false, seenLinks, probeEveryFile, cluster, ct, byFileIds));

                try
                {
                    next.AddRange(new DirectoryInfo(folder).EnumerateDirectories()
                        .Where(d => !d.Attributes.HasFlag(FileAttributes.ReparsePoint))
                        .Select(d => d.FullName));
                }
                catch (Exception ex) when (IsExpectedFileSystemFailure(ex))
                {
                    total.Denied++;
                }
            }

            subtrees = next;
            if (subtrees.Count == 0) break;
        }

        var parts = new Tally[subtrees.Count];
        Parallel.For(0, subtrees.Count,
            new ParallelOptions { MaxDegreeOfParallelism = SubtreeParallelism, CancellationToken = ct },
            i => parts[i] = Walk(subtrees[i], recurse: true, seenLinks, probeEveryFile, cluster, ct, byFileIds));

        foreach (var part in parts) total.Add(part);

        // Counting skipped junctions needs a separate pass over the top level only;
        // the enumerator prunes them silently. Cheap, and it keeps the reported
        // number honest rather than always zero.
        var skippedReparse = CountTopLevelReparsePoints(path);

        return new DirectorySize
        {
            SizeBytes = total.TotalBytes,
            LogicalBytes = total.LogicalBytes,
            FileCount = total.FileCount,
            LastWriteUtc = total.Newest,
            LastAccessUtc = total.NewestAccess,
            LargestFileBytes = total.LargestFileBytes,
            LargestFileAccessUtc = total.LargestFileAccess,
            DeniedDirectories = total.Denied,
            SkippedReparsePoints = skippedReparse,
            DeduplicatedLinks = total.DuplicateLinks
        };
    }

    internal static Tally Walk(
        string path, bool recurse,
        System.Collections.Concurrent.ConcurrentDictionary<(uint, ulong), byte> seenLinks,
        bool probeEveryFile,
        long cluster,
        CancellationToken ct,
        bool byFileIds = false)
    {
        // In a hard-link store, the folder listings give each file's identity instead of opening it
        // (DirectorySizer.FileIds.cs). Other callers asking for a probe of every file (the compressor measuring what it
        // saved) keep the per-file probe, which alone sees the real size of a file compressed in place.
        if (byFileIds && WalkByFileIds(path, recurse, seenLinks, cluster, ct) is { } listed) return listed;

        var tally = new Tally();

        var options = new EnumerationOptions
        {
            RecurseSubdirectories = recurse,
            AttributesToSkip = FileAttributes.None, // hidden and system files take up space too
            IgnoreInaccessible = true,
            ReturnSpecialDirectories = false,
            BufferSize = 16 * 1024
        };

        // The constructor opens the directory at once, so a folder deleted between
        // being listed and being walked (a temp folder, another tool's build output)
        // throws here, before the loop's handler. That once crashed a whole scan.
        FileSystemEnumerable<Entry> enumerable;
        try
        {
            enumerable = new FileSystemEnumerable<Entry>(
                path,
                (ref FileSystemEntry entry) => new Entry(
                    // Never opened when cloud-only: opening one can make OneDrive download it.
                    !CloudPlaceholder.IsCloudOnly(entry.Attributes) && (probeEveryFile || NeedsProbe(entry.Length, entry.Attributes)) ? entry.ToFullPath() : null,
                    entry.Length,
                    entry.LastWriteTimeUtc.UtcDateTime, entry.LastAccessTimeUtc.UtcDateTime,
                    entry.Attributes),
                options)
            {
                ShouldIncludePredicate = static (ref FileSystemEntry entry) =>
                    !entry.IsDirectory && !IsReparsePoint(ref entry),
    
                // Returning false here prunes the whole subtree, which is exactly what
                // a junction needs: measured nowhere, walked never.
                ShouldRecursePredicate = static (ref FileSystemEntry entry) => !IsReparsePoint(ref entry)
            };
        }
        catch (Exception ex) when (IsExpectedFileSystemFailure(ex))
        {
            tally.Denied++;
            return tally;
        }

        try
        {
            using var enumerator = enumerable.GetEnumerator();

            while (true)
            {
                ct.ThrowIfCancellationRequested();

                try
                {
                    if (!enumerator.MoveNext()) break;
                }
                catch (Exception ex) when (IsExpectedFileSystemFailure(ex))
                {
                    // A directory that vanished or locked mid-walk. IgnoreInaccessible
                    // handles most of these; this catches the rest.
                    tally.Denied++;
                    continue;
                }

                var entry = enumerator.Current;

                tally.LogicalBytes += entry.Length;
                // A cloud-only file (OneDrive "online only") takes no space on this disk, as in the drive map.
                var countedBytes = CloudPlaceholder.IsCloudOnly(entry.Attributes) ? 0 : OnClusters(entry.Length, cluster);

                // Probing opens a handle, so it is reserved for the two cases
                // where the logical length can actually be wrong: a file big
                // enough for a duplicate link to matter, or one whose attributes
                // say its on-disk size differs. Probing every 4 MB file instead
                // tripled scan time on this machine for no accuracy gain.
                if (entry.Path is not null && FileIdentityProbe.TryProbe(entry.Path, out var probe))
                {
                    // A hard link is one set of bytes on disk however many names
                    // point at it. Counting each name overstates the total.
                    if (probe.LinkCount > 1 && !seenLinks.TryAdd(probe.Identity, 0))
                    {
                        tally.DuplicateLinks++;
                        tally.FileCount++;
                        continue;
                    }

                    // Sparse, compressed and deduplicated files occupy less than
                    // their logical length. Never let a probe inflate a number.
                    if (probe.OnDiskBytes >= 0 && probe.OnDiskBytes < countedBytes)
                        countedBytes = probe.OnDiskBytes;
                }

                tally.TotalBytes += countedBytes;
                tally.FileCount++;

                if (tally.Newest is null || entry.LastWriteUtc > tally.Newest) tally.Newest = entry.LastWriteUtc;

                // Reading a model does not write to it, so access time is the
                // only signal that separates "downloaded long ago" from "unused".
                if (tally.NewestAccess is null || entry.LastAccessUtc > tally.NewestAccess)
                    tally.NewestAccess = entry.LastAccessUtc;

                if (countedBytes > tally.LargestFileBytes)
                {
                    tally.LargestFileBytes = countedBytes;
                    tally.LargestFileAccess = entry.LastAccessUtc;
                }
            }
        }
        catch (Exception ex) when (IsExpectedFileSystemFailure(ex))
        {
            tally.Denied++;
        }

        return tally;
    }

    /// <summary>uv's cache and pnpm's store keep one copy of each file under several names (hard links).</summary>
    internal static bool IsHardLinkStore(string path)
    {
        var p = System.IO.Path.TrimEndingDirectorySeparator(path.Replace('/', '\\'));
        return p.EndsWith(@"\uv\cache", StringComparison.OrdinalIgnoreCase)
            || p.EndsWith(@"\pnpm\store", StringComparison.OrdinalIgnoreCase)
            || p.EndsWith(@"\.pnpm-store", StringComparison.OrdinalIgnoreCase)
            || p.EndsWith(@"\pnpm-store", StringComparison.OrdinalIgnoreCase);
    }

    private static bool NeedsProbe(long length, FileAttributes attributes) =>
        length >= ProbeThresholdBytes || (attributes & SizeDistortingAttributes) != 0;

    private static int CountTopLevelReparsePoints(string path)
    {
        try
        {
            return new DirectoryInfo(path)
                .EnumerateFileSystemInfos()
                .Count(info => info.Attributes.HasFlag(FileAttributes.ReparsePoint));
        }
        catch (Exception ex) when (IsExpectedFileSystemFailure(ex))
        {
            return 0;
        }
    }

    private static bool IsReparsePoint(ref FileSystemEntry entry) =>
        (entry.Attributes & FileAttributes.ReparsePoint) != 0;

    private static bool IsExpectedFileSystemFailure(Exception ex) =>
        ex is UnauthorizedAccessException
           or DirectoryNotFoundException
           or FileNotFoundException
           or PathTooLongException
           or IOException;
}
