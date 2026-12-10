using System.Runtime.InteropServices;
using DevStorage.Core.Cleanup;
using DevStorage.Core.Engine;
using Xunit;

namespace DevStorage.Tests;

/// <summary>
/// Before against after: the number a run reports must be the real change on the drive. These use real
/// folders in a temporary directory and read the drive's free space themselves, with a tolerance for
/// other programs writing at the same time.
/// </summary>
public sealed class SavingsVerificationTests
{
    private const long MB = 1L << 20;
    private static readonly CleanupVerdict Allowed = new() { Eligibility = CleanupEligibility.Eligible, Reason = "ok" };

    /// <summary>Deletes for real: stands for an emptied Recycle Bin, so the drive gains the space now.</summary>
    private sealed class DeletingBin : IRecycler
    {
        public bool TryRecycle(string path) { Directory.Delete(path, recursive: true); return true; }
    }

    /// <summary>Takes the item but keeps it on the same drive, as the real Recycle Bin does.</summary>
    private sealed class KeepingBin(string binRoot) : IRecycler
    {
        public bool TryRecycle(string path)
        {
            Directory.CreateDirectory(binRoot);
            Directory.Move(path, Path.Combine(binRoot, Guid.NewGuid().ToString("N")));
            return true;
        }
    }

    private static string Folder(SandboxDirectory box, string name, long bytes)
    {
        var dir = box.CreateDirectory(name);
        using var f = new FileStream(Path.Combine(dir, "data.bin"), FileMode.CreateNew);
        f.SetLength(bytes);   // allocated on NTFS, so it really uses the drive
        return dir;
    }

    private static Plan PlanOf(ActionKind action, long target, params (string Path, long Bytes, long FreesNow, bool Spare)[] steps)
    {
        var now = DateTime.UtcNow;
        return new Plan
        {
            Id = Guid.NewGuid().ToString("N"), CreatedUtc = now, ExpiresUtc = now.AddHours(1), TargetBytes = target,
            Steps = steps.Select(s => new PlanStep
            {
                ItemId = Path.GetFileName(s.Path), Name = Path.GetFileName(s.Path), Path = s.Path, Bytes = s.Bytes,
                Action = action, Reason = "test", FreesNowBytes = s.FreesNow, OnlyIfShort = s.Spare
            }).ToList()
        };
    }

    private static long FreeOn(string path) => new DriveInfo(Path.GetPathRoot(path)!).AvailableFreeSpace;

    [WindowsFact("Measures a real NTFS drive.")]
    public void Space_really_freed_is_what_the_run_reports()
    {
        using var box = new SandboxDirectory();
        var dir = Folder(box, "cache", 256 * MB);
        var executor = new Executor(new UndoWindow(Path.Combine(box.Root, "undo"), new DeletingBin()), (_, _) => Allowed,
            Path.Combine(box.Root, "audit.jsonl"), new DeletingBin());

        var before = FreeOn(dir);
        var outcome = executor.Apply(PlanOf(ActionKind.Recycle, 0, (dir, 256 * MB, 0, false)), Policy.Default, confirmedByPerson: true);
        var realGain = FreeOn(box.Root) - before;

        Assert.False(Directory.Exists(dir));
        Assert.NotNull(outcome.FreedNowBytes);
        Assert.InRange(outcome.FreedNowBytes!.Value, 256 * MB - Verification.Noise, 256 * MB + Verification.Noise);
        Assert.InRange(realGain - outcome.FreedNowBytes.Value, -Verification.Noise, Verification.Noise);
    }

    [WindowsFact("Measures a real NTFS drive.")]
    public void Moving_to_the_Recycle_Bin_frees_nothing_yet_and_says_so()
    {
        using var box = new SandboxDirectory();
        var dir = Folder(box, "cache", 256 * MB);
        var bin = new KeepingBin(Path.Combine(box.Root, "bin"));
        var executor = new Executor(new UndoWindow(Path.Combine(box.Root, "undo"), bin), (_, _) => Allowed,
            Path.Combine(box.Root, "audit.jsonl"), bin);

        var outcome = executor.Apply(PlanOf(ActionKind.Recycle, 0, (dir, 256 * MB, 0, false)), Policy.Default, confirmedByPerson: true);

        Assert.InRange(outcome.FreedNowBytes!.Value, -Verification.Noise, Verification.Noise);   // still on the drive
        Assert.Equal(256 * MB, outcome.PendingBytes);
        Assert.Equal(0, outcome.ExpectedFreedNowBytes);
        Assert.Contains("until the bin is emptied", Verification.Describe(outcome));
    }

    [WindowsFact("Measures a real NTFS drive.")]
    public void Setting_aside_in_the_undo_window_frees_nothing_yet_and_says_so()
    {
        using var box = new SandboxDirectory();
        var dir = Folder(box, "cache", 256 * MB);
        var executor = new Executor(new UndoWindow(Path.Combine(box.Root, "undo"), new DeletingBin()), (_, _) => Allowed,
            Path.Combine(box.Root, "audit.jsonl"), new DeletingBin());

        var outcome = executor.Apply(PlanOf(ActionKind.Hold, 0, (dir, 256 * MB, 0, false)), Policy.Default, confirmedByPerson: true);

        Assert.Equal(StepStatus.Done, Assert.Single(outcome.Steps).Status);
        Assert.InRange(outcome.FreedNowBytes!.Value, -Verification.Noise, Verification.Noise);
        Assert.Equal(256 * MB, outcome.PendingBytes);
        Assert.Contains("set aside in the undo window", Verification.Describe(outcome));
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetCompressedFileSizeW(string path, out uint high);

    private static long OnDisk(string dir) => Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)
        .Sum(f => { var low = GetCompressedFileSizeW(f, out var high); return ((long)high << 32) | low; });

    [WindowsFact("Transparent compression is a Windows feature.")]
    public void Compression_reports_its_measured_saving_and_removes_nothing()
    {
        using var box = new SandboxDirectory();
        var dir = box.CreateDirectory("sdk");
        var line = string.Concat(Enumerable.Repeat("compressible text, the same again and again. ", 40)) + "\n";
        File.WriteAllText(Path.Combine(dir, "a.txt"), string.Concat(Enumerable.Repeat(line, 8_000)));   // ~14 MB
        var onDiskBefore = OnDisk(dir);
        var executor = new Executor(new UndoWindow(Path.Combine(box.Root, "undo"), new DeletingBin()), (_, _) => Allowed,
            Path.Combine(box.Root, "audit.jsonl"), new DeletingBin());

        var outcome = executor.Apply(PlanOf(ActionKind.Compress, 0, (dir, onDiskBefore, onDiskBefore / 2, false)), Policy.Default, confirmedByPerson: true);
        var step = Assert.Single(outcome.Steps);
        if (step.Status != StepStatus.Done) return;   // a drive without WOF (FAT, some VMs): nothing to measure
        var realSaving = onDiskBefore - OnDisk(dir);

        Assert.True(realSaving > 0);
        Assert.Equal(realSaving, step.SavedBytes);           // the per-folder number is the size on disk that went
        Assert.Equal(realSaving, outcome.ShrunkBytes);
        Assert.Equal(0, outcome.RemovedBytes);               // the folder is still there: nothing was "removed"
        Assert.Equal(0, outcome.PendingBytes);
        Assert.Contains("Compression saved", Verification.Describe(outcome));
        WofCompressorDecompress(dir);
    }

    private static void WofCompressorDecompress(string dir) => DevStorage.Core.Compression.WofCompressor.Decompress(dir);

    [Fact]
    public void A_compressed_folder_counts_its_saving_not_its_size_toward_the_goal()
    {
        using var box = new SandboxDirectory();
        var sdk = box.CreateDirectory("sdk");
        var spare = box.CreateDirectory("spare");
        // A 1,000-byte folder that saved only 100 must not count as 1,000 toward a 500-byte goal.
        var executor = new Executor(new UndoWindow(Path.Combine(box.Root, "undo"), new DeletingBin()), (_, _) => Allowed,
            Path.Combine(box.Root, "audit.jsonl"), new DeletingBin(),
            compressor: p => p == sdk ? new(true, 1_000, 900, null) : new(true, 1_000, 400, null),
            freeSpace: _ => 0);

        var outcome = executor.Apply(PlanOf(ActionKind.Compress, 500, (sdk, 1_000, 500, false), (spare, 1_000, 500, true)),
            Policy.Default, confirmedByPerson: true);

        Assert.Equal([StepStatus.Done, StepStatus.Done], outcome.Steps.Select(s => s.Status));   // the spare ran
        Assert.Equal(700, outcome.ShrunkBytes);
        Assert.Equal(0, outcome.RemovedBytes);
    }

    [Fact]
    public void The_live_progress_line_is_told_after_every_step()
    {
        using var box = new SandboxDirectory();
        var a = Folder(box, "a", 10);
        var b = Folder(box, "b", 10);
        var told = new List<(long Bytes, int Done, int Total)>();
        var executor = new Executor(new UndoWindow(Path.Combine(box.Root, "undo"), new DeletingBin()), (_, _) => Allowed,
            Path.Combine(box.Root, "audit.jsonl"), new DeletingBin(), freeSpace: _ => 0) { Progress = (x, d, t) => told.Add((x, d, t)) };

        executor.Apply(PlanOf(ActionKind.Recycle, 0, (a, 300, 0, false), (b, 200, 0, false)), Policy.Default, confirmedByPerson: true);

        Assert.Equal([(300L, 1, 2), (500L, 2, 2)], told);
    }

    [Fact]
    public void Every_drive_a_plan_touches_is_measured()
    {
        using var box = new SandboxDirectory();
        var here = Folder(box, "cache", 10);
        var elsewhere = OperatingSystem.IsWindows() ? @"Q:\nowhere\cache" : "/nonexistent-root/cache";
        var calls = new Dictionary<string, int>();
        long? Free(string path)
        {
            var root = path == elsewhere ? "other" : "here";
            calls[root] = calls.GetValueOrDefault(root) + 1;
            return root == "other" ? 5_000 * calls[root] : 1_000 * calls[root];   // after = 2 x before
        }
        var executor = new Executor(new UndoWindow(Path.Combine(box.Root, "undo"), new DeletingBin()), (_, _) => Allowed,
            Path.Combine(box.Root, "audit.jsonl"), new DeletingBin(), freeSpace: Free);

        var outcome = executor.Apply(PlanOf(ActionKind.Recycle, 0, (here, 10, 0, false), (elsewhere, 10, 0, false)),
            Policy.Default, confirmedByPerson: true);

        if (OperatingSystem.IsWindows())
        {
            Assert.Equal(2, calls["other"]);          // before and after, on the second drive too
            Assert.Equal(6_000, outcome.FreedNowBytes);   // 1,000 here + 5,000 there
        }
        Assert.Equal(2, calls["here"]);
    }
}
