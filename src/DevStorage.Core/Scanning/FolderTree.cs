using System.IO.Enumeration;

namespace DevStorage.Core.Scanning;

/// <summary>One folder in the drive map, with everything beneath it added up.</summary>
public sealed class FolderNode
{
    internal FolderNode(string name, FolderNode? parent)
    {
        Name = name;
        Parent = parent;
    }

    public string Name { get; }
    public FolderNode? Parent { get; }

    /// <summary>Bytes of every file in this folder and all folders beneath it.</summary>
    public long Bytes { get; internal set; }

    /// <summary>Bytes of the files directly in this folder, not in its subfolders.</summary>
    public long OwnFilesBytes { get; internal set; }

    public long FileCount { get; internal set; }

    /// <summary>Windows refused to list this folder (usually system folders without admin).</summary>
    public bool Denied { get; internal set; }

    /// <summary>Subfolders, largest first.</summary>
    public IReadOnlyList<FolderNode> Children => _children;

    internal readonly List<FolderNode> _children = [];

    /// <summary>The root's child this folder sits under (the root itself for the root), for live totals.</summary>
    internal FolderNode? Top;

    /// <summary>Bytes counted so far beneath this top-level folder, while mapping is still going.</summary>
    internal long Running;

    /// <summary>Built on demand, so a million folders do not each hold a path string.</summary>
    public string FullPath => Parent is null ? Name : Path.Combine(Parent.FullPath, Name);
}

/// <summary>
/// What mapping has counted so far: each top-level folder with the bytes found beneath it up to
/// now, largest first, and the files directly in the mapped folder. Sizes only grow.
/// </summary>
public sealed record LiveMap(IReadOnlyList<(string Name, long Bytes)> Folders, long OwnFilesBytes);

/// <summary>Result of mapping a folder or a whole drive.</summary>
public sealed record FolderTree(FolderNode Root, long FolderCount, long DeniedCount, TimeSpan Elapsed);

/// <summary>
/// Maps every folder under a root (a whole drive or any folder) with sizes, the
/// way WizTree or TreeSize do, for the drive map.
///
/// Reads only what Windows returns when listing a folder (names, sizes,
/// attributes). No file is opened, so no file's last-access time changes.
/// Links and junctions are not followed, so nothing is counted twice and loops
/// are impossible. Cloud-only files (OneDrive "online only") count as 0, because
/// they take no space on this disk. Sizes are file lengths, as Explorer's
/// "Size" shows.
/// </summary>
public static class FolderTreeBuilder
{
    private static readonly EnumerationOptions Options = new()
    {
        RecurseSubdirectories = false,
        IgnoreInaccessible = false,
        AttributesToSkip = 0,
        ReturnSpecialDirectories = false
    };

    public static Task<FolderTree> BuildAsync(string root, IProgress<long>? filesSeen = null, CancellationToken ct = default) =>
        Task.Run(() => Build(root, filesSeen, ct), ct);

    /// <summary>As BuildAsync, also reporting the map as it fills in, about twice a second.</summary>
    public static Task<FolderTree> BuildAsync(string root, IProgress<long>? filesSeen, IProgress<LiveMap>? live, CancellationToken ct = default) =>
        Task.Run(() => Build(root, filesSeen, ct, live), ct);

    /// <summary>
    /// A fixed set of worker threads takes folders from one shared queue; each
    /// lists its folder and queues the subfolders it finds. Sizes are added up
    /// in one pass at the end. (Nested parallel loops were slower: every thread
    /// waiting on its subfolders sat blocked, and the pool grew only slowly.)
    /// </summary>
    /// <summary>
    /// As BuildAsync, also keeping every file it lists in <paramref name="files"/> (names, sizes and dates from the
    /// same listings: no extra reads), so the map's search and file types need not list the folder again.
    /// </summary>
    public static Task<FolderTree> BuildAsync(string root, IProgress<long>? filesSeen, IProgress<LiveMap>? live,
        Analysis.FileIndex.Builder? files, CancellationToken ct = default) =>
        Task.Run(() => Build(root, filesSeen, ct, live, files), ct);

    public static FolderTree Build(string root, IProgress<long>? filesSeen = null, CancellationToken ct = default, IProgress<LiveMap>? live = null,
        Analysis.FileIndex.Builder? files = null)
    {
        var started = System.Diagnostics.Stopwatch.StartNew();
        var full = Path.GetFullPath(root);
        var rootNode = new FolderNode(full, null);
        rootNode.Top = rootNode;
        var counters = new Counters(filesSeen, live, rootNode);
        // Folders Sparewise compressed (Windows' compact leaves no mark on a file): their files are counted at
        // their real size on disk, so the map shows what Shrink saved. Only those folders are asked.
        if (OperatingSystem.IsWindows())
            counters.ExactRoots = Engine.Executor.CompressedFolders(Engine.PlanStore.DefaultAuditPath)
                .Where(r => IsUnder(r, full) || IsUnder(full, r)).ToList();

        if (Directory.Exists(full))
        {
            var queue = new System.Collections.Concurrent.ConcurrentQueue<(FolderNode Node, string Path)>();
            queue.Enqueue((rootNode, full));
            long pending = 1;
            Exception? failure = null;

            // A network share answers each listing slowly but can serve many at once: more workers, mostly waiting.
            var workers = new Thread[IsNetwork(full) ? 32 : Math.Clamp(Environment.ProcessorCount, 2, 16)];
            // Released once per folder queued, and for every worker when the last folder is done: a worker with nothing
            // to do sleeps here instead of spinning. The timeout is only a safety net.
            using var ready = new SemaphoreSlim(0);
            void Finished() { if (Interlocked.Decrement(ref pending) == 0) ready.Release(workers.Length); }
            for (var i = 0; i < workers.Length; i++)
            {
                workers[i] = new Thread(() =>
                {
                    try
                    {
                        while (Interlocked.Read(ref pending) > 0 && !ct.IsCancellationRequested)
                        {
                            if (!queue.TryDequeue(out var work))
                            {
                                ready.Wait(50);
                                continue;
                            }

                            List(work.Node, work.Path, queue, ref pending, counters, files, ready);
                            Finished();
                        }
                    }
                    catch (Exception ex)
                    {
                        failure ??= ex;
                        Interlocked.Exchange(ref pending, 0);
                        ready.Release(workers.Length);
                    }
                }) { IsBackground = true, Name = "Folder map" };
                workers[i].Start();
            }

            foreach (var w in workers) w.Join();
            ct.ThrowIfCancellationRequested();
            if (failure is not null) throw new InvalidOperationException("Mapping failed.", failure);

            Total(rootNode);
            // The last live picture is the finished one, so what was drawn always ends exact.
            live?.Report(new LiveMap(rootNode.Children.Where(c => c.Bytes > 0).Select(c => (c.Name, c.Bytes)).ToList(), rootNode.OwnFilesBytes));
        }

        counters.Report(force: true);
        return new FolderTree(rootNode, counters.Folders, counters.Denied, started.Elapsed);
    }

    /// <summary>True when <paramref name="path"/> is <paramref name="folder"/> or inside it.</summary>
    private static bool IsUnder(string path, string folder)
    {
        var p = path.TrimEnd('\\', '/') + '\\';
        var f = folder.TrimEnd('\\', '/') + '\\';
        return p.StartsWith(f, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>A \\server\share path, or a drive letter Windows maps to one.</summary>
    internal static bool IsNetwork(string path)
    {
        if (path.StartsWith(@"\\", StringComparison.Ordinal)) return true;
        try { return Path.GetPathRoot(path) is { Length: > 0 } root && new DriveInfo(root).DriveType == DriveType.Network; }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException) { return false; }
    }

    private readonly record struct Found(string Name, long Length, bool IsDirectory, bool CloudOnly = false, long Written = 0, long Accessed = 0);

    private static void List(
        FolderNode node, string path,
        System.Collections.Concurrent.ConcurrentQueue<(FolderNode, string)> queue, ref long pending, Counters counters,
        Analysis.FileIndex.Builder? files = null, SemaphoreSlim? ready = null)
    {
        Interlocked.Increment(ref counters.Folders);
        long ownBytes = 0, ownFiles = 0;
        List<Analysis.FileIndex.Builder.Entry>? kept = files is null || files.Overflowed ? null : [];
        var exact = counters.ExactRoots.Count > 0 && counters.ExactRoots.Any(r => IsUnder(path, r));

        try
        {
            var collect = kept is not null;
            var entries = new FileSystemEnumerable<Found>(path,
                (ref FileSystemEntry e) => e.IsDirectory || !collect
                    ? new Found(
                        // Large files keep their name too: they are checked for hard links below (and every file in a compressed folder).
                        e.IsDirectory || exact || e.Length >= DirectorySizer.ProbeThresholdBytes ? e.FileName.ToString() : "",
                        e.IsDirectory || CloudPlaceholder.IsCloudOnly(e.Attributes) ? 0 : e.Length,
                        e.IsDirectory)
                    : new Found(e.FileName.ToString(), CloudPlaceholder.IsCloudOnly(e.Attributes) ? 0 : e.Length, false,
                        // The file index follows FileTypes.Walk, which leaves cloud placeholders out altogether.
                        (e.Attributes & CloudPlaceholder.Attributes) != 0,
                        e.LastWriteTimeUtc.UtcTicks, e.LastAccessTimeUtc.UtcTicks),
                Options)
            {
                // Links and junctions are skipped entirely: following them double
                // counts and can loop forever.
                ShouldIncludePredicate = (ref FileSystemEntry e) => (e.Attributes & FileAttributes.ReparsePoint) == 0
            };

            foreach (var entry in entries)
            {
                if (entry.IsDirectory)
                {
                    // A Store app's data appears twice: in its package's LocalCache and in AppData,
                    // where Windows shows the same folder. Counted once, at its AppData place.
                    if (StoreAppMirror.IsMirror(path, entry.Name)) continue;
                    // Only this thread touches this node's children while listing it.
                    var child = new FolderNode(entry.Name, node);
                    child.Top = node.Parent is null ? child : node.Top;
                    node._children.Add(child);
                    Interlocked.Increment(ref pending);
                    queue.Enqueue((child, Path.Combine(path, entry.Name)));
                    ready?.Release();
                }
                else
                {
                    // A large file with more than one name (pnpm, uv, Docker layers) is counted once, at the first name
                    // found, as the scan and the file-table map do. The probe opens no file data, so no date changes.
                    var probed = (exact || entry.Length >= DirectorySizer.ProbeThresholdBytes) && !entry.CloudOnly && entry.Length > 0 &&
                        FileIdentityProbe.TryProbe(Path.Combine(path, entry.Name), out var id) ? id : (FileIdentity?)null;
                    var again = probed is { LinkCount: > 1 } p && !counters.SeenLinks.TryAdd(p.Identity, 0);
                    // In a compressed folder the size on disk is what the file really uses (never more than its length).
                    // A size Windows could not give (-1) counts the file's length, as DirectorySizer does.
                    if (!again) ownBytes += exact && probed is { OnDiskBytes: >= 0 } q ? Math.Min(entry.Length, q.OnDiskBytes) : entry.Length;
                    ownFiles++;
                    if (kept is not null && !entry.CloudOnly)
                        kept.Add(new Analysis.FileIndex.Builder.Entry(entry.Name, entry.Length, entry.Written, entry.Accessed));
                }
            }
            if (kept is not null) files!.AddFolder(path, kept);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            node.Denied = true;
            Interlocked.Increment(ref counters.Denied);
        }

        node.OwnFilesBytes = ownBytes;
        node.FileCount = ownFiles;
        Interlocked.Add(ref (node.Top ?? node).Running, ownBytes);
        if (node.Parent is null) Volatile.Write(ref counters.RootListed, true);
        counters.AddFiles(ownFiles);
    }

    /// <summary>Adds sizes up from the leaves and sorts each folder's children, largest first.
    /// Iterative, so a very deep tree cannot overflow the stack.</summary>
    internal static void Total(FolderNode root)
    {
        var order = new List<FolderNode>();
        var stack = new Stack<FolderNode>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var n = stack.Pop();
            order.Add(n);
            foreach (var c in n._children) stack.Push(c);
        }

        for (var i = order.Count - 1; i >= 0; i--)
        {
            var n = order[i];
            long bytes = n.OwnFilesBytes, files = n.FileCount;
            foreach (var c in n._children)
            {
                bytes += c.Bytes;
                files += c.FileCount;
            }
            n.Bytes = bytes;
            n.FileCount = files;
            n._children.Sort((a, b) => b.Bytes.CompareTo(a.Bytes));
            n._children.TrimExcess();
        }
    }

    private sealed class Counters(IProgress<long>? progress, IProgress<LiveMap>? live, FolderNode root)
    {
        public long Folders;
        public long Denied;

        /// <summary>Large files with several names already counted, by volume and file id.</summary>
        public readonly System.Collections.Concurrent.ConcurrentDictionary<(uint Volume, ulong Index), byte> SeenLinks = new();

        /// <summary>Folders whose files are counted at their size on disk (compressed by Sparewise).</summary>
        public IReadOnlyList<string> ExactRoots = [];
        public bool RootListed;
        private long _files;
        private long _lastReportTicks;
        private long _lastLiveTicks;

        /// <summary>The top-level folders' running totals. Read only once the root has been listed,
        /// so its list of children no longer changes.</summary>
        private void ReportLive()
        {
            if (live is null || !Volatile.Read(ref RootListed)) return;
            var now = Environment.TickCount64;
            var last = Interlocked.Read(ref _lastLiveTicks);
            if (now - last < 500 || Interlocked.CompareExchange(ref _lastLiveTicks, now, last) != last) return;
            var folders = root._children.Select(c => (c.Name, Interlocked.Read(ref c.Running))).Where(c => c.Item2 > 0)
                .OrderByDescending(c => c.Item2).ToList();
            live.Report(new LiveMap(folders, Interlocked.Read(ref root.Running)));
        }

        public void AddFiles(long count)
        {
            Interlocked.Add(ref _files, count);
            Report(force: false);
            ReportLive();
        }

        public void Report(bool force)
        {
            if (progress is null) return;
            var now = Environment.TickCount64;
            var last = Interlocked.Read(ref _lastReportTicks);
            if (!force && now - last < 100) return;
            if (!force && Interlocked.CompareExchange(ref _lastReportTicks, now, last) != last) return;
            progress.Report(Interlocked.Read(ref _files));
        }
    }
}

/// <summary>
/// Microsoft Store (MSIX) apps keep their AppData in their package folder
/// (Packages\&lt;app&gt;\LocalCache\Roaming\X), and Windows shows that same folder at %AppData%\X.
/// A walk sees it at both places; this says when a LocalCache folder is the AppData one, by comparing
/// the two folders' file IDs. Only folders directly in LocalCache\Roaming or LocalCache\Local are
/// checked, so the cost is a handful of lookups. Opening a folder for its ID reads no file.
/// </summary>
internal static class StoreAppMirror
{
    public static bool IsMirror(string parent, string name)
    {
        if (!OperatingSystem.IsWindows()) return false;
        var trimmed = parent.TrimEnd('\\');
        string? other = null;
        if (trimmed.EndsWith(@"\LocalCache\Roaming", StringComparison.OrdinalIgnoreCase))
            other = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), name);
        else if (trimmed.EndsWith(@"\LocalCache\Local", StringComparison.OrdinalIgnoreCase))
            other = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), name);
        if (other is null || !Directory.Exists(other)) return false;
        return DirectoryId(Path.Combine(trimmed, name)) is { } a && DirectoryId(other) is { } b && a == b;
    }

    internal static (uint Volume, ulong Index)? DirectoryId(string path)
    {
        const uint shareAll = 7, openExisting = 3, backupSemantics = 0x02000000;
        using var handle = CreateFileW(path, 0, shareAll, IntPtr.Zero, openExisting, backupSemantics, IntPtr.Zero);
        if (handle.IsInvalid || !GetFileInformationByHandle(handle, out var info)) return null;
        return (info.VolumeSerialNumber, ((ulong)info.FileIndexHigh << 32) | info.FileIndexLow);
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct ByHandleFileInformation
    {
        public uint FileAttributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME CreationTime, LastAccessTime, LastWriteTime;
        public uint VolumeSerialNumber, FileSizeHigh, FileSizeLow, NumberOfLinks, FileIndexHigh, FileIndexLow;
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
    private static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandle(Microsoft.Win32.SafeHandles.SafeFileHandle handle, out ByHandleFileInformation info);
}
