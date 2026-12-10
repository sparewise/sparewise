using DevStorage.Core.Scanning;

namespace DevStorage.Core.Analysis;

/// <summary>A virtual disk backing a WSL distribution or Docker Desktop.</summary>
public sealed record VirtualDisk
{
    public required string Path { get; init; }
    public required long LogicalBytes { get; init; }
    public required long OnDiskBytes { get; init; }
    public required bool IsSparse { get; init; }

    /// <summary>A Hyper-V checkpoint (.avhdx): the changes since a snapshot, kept beside the disk until the checkpoint is deleted.</summary>
    public bool IsCheckpoint => Path.EndsWith(".avhdx", StringComparison.OrdinalIgnoreCase);

    /// <summary>What a sparse disk has already given back.</summary>
    public long ReclaimedBytes => Math.Max(0, LogicalBytes - OnDiskBytes);
}

/// <summary>Advice for one virtual disk. Commands are for the user to run.</summary>
public sealed record VirtualDiskAdvice
{
    public required VirtualDisk Disk { get; init; }
    public required string Explanation { get; init; }

    /// <summary>Empty when there is nothing safe or useful to run.</summary>
    public required IReadOnlyList<string> Steps { get; init; }
}

/// <summary>
/// Explains virtual disks that grow and never shrink.
///
/// This is the most-complained-about storage problem on Windows for developers:
/// delete 50 GB inside WSL or Docker, run a prune, and the C: drive gives back
/// nothing, because the vhdx only ever grows. The WSL issue about it has been
/// open since 2019.
///
/// The correct advice depends on whether the disk is sparse, and most published
/// guidance ignores that:
///
///   sparse      reclaims space by itself, and compaction tools refuse to touch
///               it -- Optimize-VHD errors that the disk "must not be sparse".
///               Telling someone to compact it wastes their time.
///   not sparse  can be compacted, but only after WSL is shut down and the file
///               is unlocked.
///
/// No size is promised. How much a compaction returns depends on free space
/// inside the disk, which cannot be seen from outside without mounting it, and
/// inventing a figure here would be the kind of confident guess this tool exists
/// to avoid.
/// </summary>
public static class VirtualDiskAdvisor
{
    private static readonly string[] Extensions = [".vhdx", ".vhd", ".avhdx"];

    public static IReadOnlyList<VirtualDisk> Find(IReadOnlyList<string> roots, CancellationToken ct = default)
    {
        var disks = new List<VirtualDisk>();

        foreach (var root in roots.Where(Directory.Exists))
        {
            ct.ThrowIfCancellationRequested();

            var options = new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint,
                MaxRecursionDepth = 6
            };

            IEnumerable<FileInfo> files;

            try
            {
                files = new DirectoryInfo(root).EnumerateFiles("*", options);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (var file in files)
            {
                ct.ThrowIfCancellationRequested();

                if (!Extensions.Contains(file.Extension, StringComparer.OrdinalIgnoreCase)) continue;

                var onDisk = file.Length;
                var sparse = false;

                try
                {
                    sparse = (file.Attributes & FileAttributes.SparseFile) != 0;

                    if (FileIdentityProbe.TryProbe(file.FullName, out var probe) && probe.OnDiskBytes >= 0)
                        onDisk = probe.OnDiskBytes;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Report it at its logical size rather than not at all.
                }

                disks.Add(new VirtualDisk
                {
                    Path = file.FullName,
                    LogicalBytes = file.Length,
                    OnDiskBytes = onDisk,
                    IsSparse = sparse
                });
            }
        }

        return disks.OrderByDescending(d => d.OnDiskBytes).ToList();
    }

    public static VirtualDiskAdvice Advise(VirtualDisk disk)
    {
        ArgumentNullException.ThrowIfNull(disk);

        // A checkpoint is not a disk to compact: it holds every change since the snapshot was taken, and a
        // chain of them is slower than the disk alone. Deleting a checkpoint in Hyper-V Manager merges its
        // changes into the disk (or the next checkpoint) and frees its space; nothing is lost.
        if (disk.IsCheckpoint)
        {
            return new VirtualDiskAdvice
            {
                Disk = disk,
                Explanation =
                    "This is a Hyper-V checkpoint: the changes made since a snapshot of the machine was taken. " +
                    "Checkpoints grow until they are deleted, and a long chain slows the machine. Deleting a " +
                    "checkpoint merges its changes into the disk and gives its space back; the machine keeps " +
                    "everything. Compaction tools do not apply to checkpoints.",
                Steps =
                [
                    "Hyper-V Manager > select the machine > Checkpoints > right-click an old checkpoint > Delete Checkpoint   " +
                    "(or Delete Checkpoint Subtree for it and everything after it; the merge runs while the machine is off or paused)"
                ]
            };
        }

        if (disk.IsSparse)
        {
            return new VirtualDiskAdvice
            {
                Disk = disk,
                Explanation =
                    "This is a sparse virtual disk, so it returns space to Windows as files are " +
                    "deleted inside it. Compaction tools refuse sparse disks, so there is nothing " +
                    "to run here.",
                Steps = []
            };
        }

        // Two steps, in this order, and the order is the whole point. Freeing
        // space inside the disk returns none of it to Windows; compacting
        // returns only what is already free inside. Doing either alone is why
        // people conclude none of this works.
        var isDocker = disk.Path.Contains(@"\Docker\", StringComparison.OrdinalIgnoreCase);

        // No --volumes: anonymous volumes can hold database data, and saying
        // nothing about that would be advice that loses someone's work.
        var freeSpaceInside = isDocker
            ? "docker system prune -a"
            : "wsl -d <distribution> -- sudo fstrim -av";

        return new VirtualDiskAdvice
        {
            Disk = disk,
            Explanation =
                "This virtual disk grows but never shrinks on its own. It takes two steps in order: " +
                "first free space inside the disk, which returns nothing to Windows on its own, then " +
                "compact the disk, which returns to Windows whatever is free inside it. Running only " +
                "one of the two is the usual reason people conclude that nothing was recovered. " +
                "How much comes back depends on how much is free inside, which cannot be measured " +
                "from outside.",
            Steps =
            [
                $"{freeSpaceInside}   (step 1: free space inside the disk)",
                "wsl --shutdown   (step 2: release the file so it can be compacted)",

                // Both compaction routes need an administrator prompt. Saying
                // so up front beats an "access denied" halfway through.
                $"Optimize-VHD -Path \"{disk.Path}\" -Mode Full   " +
                "(step 3, in an administrator PowerShell; needs Hyper-V, so Windows Pro or Enterprise)",

                // Written out in full rather than pointing at a script file the
                // user was never given, which is what this step used to do.
                "Without Hyper-V, run diskpart as administrator and type: " +
                $"select vdisk file=\"{disk.Path}\"  then  attach vdisk readonly  then  " +
                "compact vdisk  then  detach vdisk  then  exit"
            ]
        };
    }

    /// <summary>
    /// The diskpart script, since diskpart cannot take these on the command line.
    /// Written out rather than run: this tool executes nothing.
    /// </summary>
    public static string DiskpartScript(VirtualDisk disk) =>
        $"select vdisk file=\"{disk.Path}\"{Environment.NewLine}" +
        $"attach vdisk readonly{Environment.NewLine}" +
        $"compact vdisk{Environment.NewLine}" +
        $"detach vdisk{Environment.NewLine}" +
        "exit";
}
