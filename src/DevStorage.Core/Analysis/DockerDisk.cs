using System.Diagnostics;

namespace DevStorage.Core.Analysis;

/// <summary>One of Docker Desktop's virtual disk files.</summary>
public sealed record DockerDiskFile(string Path, long Bytes);

/// <summary>What Docker itself said it uses ("docker system df"), and when: kept, because it can only be read while
/// Docker runs and compacting needs Docker stopped.</summary>
/// <param name="ReclaimableReliable">False when Docker reported more reclaimable than a kind's own size (its newer
/// image store counts shared layers more than once): then no reclaimable figure is shown at all.</param>
public sealed record DockerUsageSnapshot(DateTime Utc, long UsedBytes, long ReclaimableBytes, bool ReclaimableReliable = true);

/// <summary>
/// How much compacting can give back. The file minus what Docker uses is empty space inside it; pruning first adds
/// what Docker calls reclaimable. Unknown until Docker has been seen running once.
/// </summary>
public sealed record DockerDiskEstimate(long FileBytes, DockerUsageSnapshot? Usage)
{
    public bool Known => Usage is not null;
    public long EmptyBytes => Usage is { } u ? Math.Max(0, FileBytes - u.UsedBytes) : 0;
    /// <summary>What docker system prune could add, never more than the file itself holds; 0 when Docker's figure is unreliable.</summary>
    public long ReclaimableBytes => Usage is { ReclaimableReliable: true } u ? Math.Min(u.ReclaimableBytes, FileBytes) : 0;

    /// <summary>Docker gave a reclaimable figure that cannot be true; prune may still help, but no number is claimed.</summary>
    public bool ReclaimableUnclear => Usage is { ReclaimableReliable: false };

    /// <summary>Worth a compaction now: at least this much empty space, or not known yet (then it is the person's choice).</summary>
    public bool WorthCompacting(long minimumBytes) => !Known || EmptyBytes >= minimumBytes;
}

/// <summary>
/// Docker Desktop keeps images, containers, build cache and volumes in one virtual disk
/// (%LocalAppData%\Docker\wsl\disk\docker_data.vhdx; data\ext4.vhdx in older versions). It grows and
/// never shrinks, even after docker system prune, and it is not a WSL distribution of its own, so
/// "wsl --manage --set-sparse" cannot reach it. The documented way back is to compact the file with
/// Windows' diskpart while Docker and WSL are stopped: that gives back only the empty space inside it
/// and changes no data. diskpart needs an administrator, so it runs behind one Windows prompt.
/// </summary>
public static class DockerDisk
{
    /// <summary>The disk files under Docker's folder, largest first; none when Docker Desktop is not installed.</summary>
    public static IReadOnlyList<DockerDiskFile> Find(string? dockerWslRoot = null)
    {
        var root = dockerWslRoot ?? DefaultRoot();
        if (!Directory.Exists(root)) return [];
        try
        {
            return Directory.EnumerateFiles(root, "*.vhdx", new EnumerationOptions
                {
                    RecurseSubdirectories = true, IgnoreInaccessible = true, MaxRecursionDepth = 2,
                    AttributesToSkip = FileAttributes.ReparsePoint
                })
                .Select(p => new FileInfo(p))
                .Select(f => new DockerDiskFile(f.FullName, f.Length))
                .OrderByDescending(f => f.Bytes)
                .ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    public static string DefaultRoot() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Docker", "wsl");

    /// <summary>
    /// Only a .vhdx directly in Docker's own folder (or one level down) may be compacted: the path goes into
    /// a diskpart script that runs as administrator, so nothing else, and nothing with a quote, ever gets there.
    /// </summary>
    public static bool IsSafeToCompact(string path, string? dockerWslRoot = null)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Contains('"') || path.IndexOfAny(['\r', '\n']) >= 0) return false;
        string full, root;
        try
        {
            full = System.IO.Path.GetFullPath(path);
            root = System.IO.Path.GetFullPath(dockerWslRoot ?? DefaultRoot()).TrimEnd('\\') + "\\";
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return false; }
        if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase) || !full.EndsWith(".vhdx", StringComparison.OrdinalIgnoreCase))
            return false;
        var depth = full[root.Length..].Count(c => c == '\\');
        return depth <= 1 && File.Exists(full);
    }

    /// <summary>The diskpart script: attach read-only, compact, detach. Null for a path that is not Docker's disk.</summary>
    public static string? CompactScript(string vhdx, string? dockerWslRoot = null) =>
        IsSafeToCompact(vhdx, dockerWslRoot)
            ? $"select vdisk file=\"{System.IO.Path.GetFullPath(vhdx)}\"\r\nattach vdisk readonly\r\ncompact vdisk\r\ndetach vdisk\r\nexit\r\n"
            : null;

    /// <summary>Docker's own figures, saved as JSON in the app's data folder. Older than this, they are not trusted.</summary>
    public static readonly TimeSpan UsageKeptFor = TimeSpan.FromDays(7);

    public static void SaveUsage(string file, DockerUsageSnapshot usage)
    {
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file)!);
            File.WriteAllText(file, System.Text.Json.JsonSerializer.Serialize(usage));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    public static DockerUsageSnapshot? LoadUsage(string file, DateTime nowUtc)
    {
        try
        {
            if (!File.Exists(file)) return null;
            var usage = System.Text.Json.JsonSerializer.Deserialize<DockerUsageSnapshot>(OwnDataFile.ReadText(file));
            return usage is not null && nowUtc - usage.Utc <= UsageKeptFor && usage.UsedBytes >= 0 ? usage : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { return null; }
    }

    /// <summary>Docker's figures now, when it runs: what it uses in all (images, containers, volumes, build cache) and what it can reclaim.</summary>
    public static DockerUsageSnapshot? Measure(DockerReport report, DateTime nowUtc) =>
        report.Running && report.Usage.Count > 0
            ? new DockerUsageSnapshot(nowUtc, report.Usage.Sum(u => u.SizeBytes),
                report.Usage.Sum(u => Math.Min(u.ReclaimableBytes, u.SizeBytes)),
                report.Usage.All(u => u.ReclaimableBytes <= u.SizeBytes))
            : null;

    /// <summary>Docker Desktop's own processes; compacting while any runs could damage the disk, so it is refused.</summary>
    public static readonly IReadOnlyList<string> DockerProcesses = ["Docker Desktop", "com.docker.backend", "com.docker.build", "com.docker.dev-envs"];

    public static IReadOnlyList<string> RunningDockerProcesses() =>
        DockerProcesses.Where(name =>
        {
            try
            {
                var found = Process.GetProcessesByName(name);
                foreach (var p in found) p.Dispose();
                return found.Length > 0;
            }
            catch (InvalidOperationException) { return false; }
        }).ToList();
}
