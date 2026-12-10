using System.Text;
using System.Text.Json;
using DevStorage.Core.Cleanup;
using DevStorage.Core.Compression;
using DevStorage.Core.Diagnostics;

namespace DevStorage.Core.Engine;

/// <summary>
/// The only code that changes the disk. Applies a plan step by step, after
/// checking approval and re-verifying every step, and records each run so it
/// can be undone.
/// </summary>
public sealed class Executor
{
    private const string LockName = "DevStorage.Engine.Apply";

    private static int _heldHere;

    /// <summary>True while this process itself holds the lock: the window's own clean-ups, not an agent's.</summary>
    public static bool ApplyingInThisProcess => Volatile.Read(ref _heldHere) > 0;

    /// <summary>True while some process is applying a plan (agent, command line or window).</summary>
    public static bool ApplyRunning()
    {
        if (!Mutex.TryOpenExisting(LockName, out var m)) return false;
        using (m)
        {
            try { if (m.WaitOne(0)) { m.ReleaseMutex(); return false; } return true; }
            catch (AbandonedMutexException) { m.ReleaseMutex(); return false; }
        }
    }

    private readonly UndoWindow _undo;
    private readonly IRecycler _recycler;
    private readonly Func<string, string, CleanupVerdict> _verdictFor;
    private readonly string _auditPath;
    private readonly Func<string, CompressionResult> _compressor;
    private readonly Func<string, CompressionResult> _decompressor;
    private readonly Func<string, long?> _freeSpace;
    private readonly RemovalRules _rules;

    /// <summary>Free space on the drive holding a path; null when it cannot be read.</summary>
    private static long? FreeSpaceOn(string path)
    {
        try { return Path.GetPathRoot(Path.GetFullPath(path)) is { Length: > 0 } root ? new DriveInfo(root).AvailableFreeSpace : null; }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>One path per distinct drive the plan's steps are on (the first step's path stands for its drive).</summary>
    private static List<string> DrivesOf(Plan plan) =>
        plan.Steps.GroupBy(s => RootOf(s.Path), StringComparer.OrdinalIgnoreCase).Select(g => g.First().Path).ToList();

    private static string RootOf(string path)
    {
        try { return Path.GetPathRoot(Path.GetFullPath(path)) ?? path; }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return path; }
    }

    /// <param name="verdictFor">Re-checks (item id, path) at apply time. Must return the current safety verdict.</param>
    public Executor(UndoWindow undo, Func<string, string, CleanupVerdict> verdictFor,
        string auditPath, IRecycler? recycler = null,
        Func<string, CompressionResult>? compressor = null, Func<string, CompressionResult>? decompressor = null,
        Func<string, long?>? freeSpace = null, RemovalRules? rules = null)
    {
        _freeSpace = freeSpace ?? FreeSpaceOn;
        _rules = rules ?? RemovalRules.Default;
        _compressor = compressor ?? (path => WofCompressor.Compress(path));
        _decompressor = decompressor ?? WofCompressor.Decompress;
        _undo = undo;
        _verdictFor = verdictFor;
        _auditPath = auditPath;
        _recycler = recycler ?? new Recycler();
    }

    /// <summary>
    /// Why a plan cannot run unattended under a policy, or null if it can. A
    /// plan that cannot must be confirmed by a person.
    /// </summary>
    public static string? UnattendedRefusal(Plan plan, Policy policy)
    {
        if (!policy.AllowUnattendedReversible)
            return "Your settings say a person must confirm every change.";
        if (!plan.FullyReversible)
            return "Some of these changes cannot be undone by this tool, so a person must confirm them.";
        if (plan.TotalBytes > policy.MaxUnattendedBytes)
            return "This is more than your settings allow without a person confirming.";
        return null;
    }

    /// <summary>
    /// Told after each step: bytes moved (or, for compression, saved) so far, steps finished, steps in all.
    /// For a live "moved so far": moving to the bin or undo window frees nothing yet, so it never says "freed".
    /// </summary>
    public Action<long, int, int>? Progress { get; set; }

    /// <param name="confirmedByPerson">True only when a person confirmed this exact plan.</param>
    public ApplyOutcome Apply(Plan plan, Policy policy, bool confirmedByPerson, DateTime? nowUtc = null)
    {
        var now = nowUtc ?? DateTime.UtcNow;

        if (now > plan.ExpiresUtc)
            return Refused("This plan has expired: the disk may have changed since it was made. Make a new one.");

        if (!confirmedByPerson && UnattendedRefusal(plan, policy) is { } refusal)
            return Refused(refusal);

        using var gate = new Mutex(false, LockName);
        var acquired = false;

        try
        {
            try { acquired = gate.WaitOne(TimeSpan.FromSeconds(30)); }
            catch (AbandonedMutexException) { acquired = true; }   // previous holder died; we own it now

            if (!acquired) return Refused("Another change is already running.");
            Interlocked.Increment(ref _heldHere);

            var runId = Guid.NewGuid().ToString("N");
            var outcomes = new List<StepOutcome>();

            // Measured before and after, so the result says what the drive actually gained, not what was planned.
            // Every drive the plan touches, not only the first step's: a plan with items on C: and D: once
            // reported only C:'s change, so what D: gained was missing from the measured result.
            var drives = DrivesOf(plan);
            var freeBefore = drives.ToDictionary(d => d, d => _freeSpace(d));

            // Many small junk files: each checked against its rule, then the eligible ones go to the
            // bin together (one shell call per batch) instead of one call each.
            var junk = plan.Steps.Where(s => s.ItemId == Removals.Junk && s.Action == ActionKind.Recycle).ToList();
            if (junk.Count > 1) outcomes.AddRange(RecycleFilesTogether(junk, policy));
            foreach (var step in plan.Steps.Where(s => junk.Count <= 1 || !junk.Contains(s)))
            {
                // A spare runs only while what actually moved is short of the target.
                var movedSoFar = outcomes.Where(o => o.Status == StepStatus.Done).Sum(o => o.ProgressBytes);
                if (step.OnlyIfShort && plan.TargetBytes > 0 && movedSoFar >= plan.TargetBytes)
                {
                    outcomes.Add(new StepOutcome(step, StepStatus.Skipped, "Not needed: the goal was reached without it.", null));
                    continue;
                }
                outcomes.Add(RunStepSafely(step, policy, runId));
                // Declared since the live line was added but never called, so the window never showed it.
                Progress?.Invoke(outcomes.Sum(o => o.ProgressBytes), outcomes.Count, plan.Steps.Count);
            }

            var freeAfter = drives.ToDictionary(d => d, d => _freeSpace(d));
            var measured = drives.Where(d => freeBefore[d] is not null && freeAfter[d] is not null).ToList();
            Audit(plan, runId, outcomes, confirmedByPerson, now);

            return new ApplyOutcome
            {
                Applied = true, RunId = runId, Refusal = null, Steps = outcomes,
                FreeBytesBefore = measured.Count == 0 ? null : measured.Sum(d => freeBefore[d]!.Value),
                FreeBytesAfter = measured.Count == 0 ? null : measured.Sum(d => freeAfter[d]!.Value),
                GoalBytes = plan.TargetBytes > 0 ? plan.TargetBytes : null
            };
        }
        finally
        {
            if (acquired)
            {
                // Released first: someone watching then sees the lock free or still ours, never someone else's.
                gate.ReleaseMutex();
                Interlocked.Decrement(ref _heldHere);
            }
        }
    }

    /// <summary>Restores everything a run held. Items the tool has since rebuilt are left and reported.</summary>
    public IReadOnlyList<(HeldItem Item, RestoreResult Result)> Undo(string runId)
    {
        var results = _undo.List()
            .Where(i => i.RunId == runId)
            .Select(i => (i, _undo.Restore(i.Id)))
            .ToList();
        if (results.Count > 0)
            EventLogAudit.RunUndoneEvent(runId, results.Count(r => r.Item2.Restored), results.Count(r => !r.Item2.Restored), 0, DateTime.UtcNow);
        return results;
    }

    /// <summary>
    /// Every folder a run ever compressed (from the audit log). Windows' compact compression leaves no mark on a file,
    /// so the drive map asks Windows for the real size on disk of files in these folders only.
    /// </summary>
    public static IReadOnlyList<string> CompressedFolders(string auditPath)
    {
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (!File.Exists(auditPath)) return [];
            foreach (var line in OwnDataFile.ReadText(auditPath).Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                if (!line.Contains(nameof(ActionKind.Compress), StringComparison.Ordinal)) continue;
                try
                {
                    using var doc = JsonDocument.Parse(line);
                    foreach (var step in doc.RootElement.GetProperty("steps").EnumerateArray())
                        if (step.GetProperty("action").GetString() == nameof(ActionKind.Compress) &&
                            step.GetProperty("status").GetString() == nameof(StepStatus.Done) &&
                            step.GetProperty("path").GetString() is { Length: > 0 } path)
                            found.Add(Path.GetFullPath(path).TrimEnd('\\', '/'));
                }
                catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or ArgumentException) { }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return found.ToList();
    }

    /// <summary>Decompresses every folder a run compressed, found through the audit log.</summary>
    public IReadOnlyList<(string Path, CompressionResult Result)> UndoCompression(string runId)
    {
        var results = new List<(string, CompressionResult)>();
        if (!File.Exists(_auditPath)) return results;

        foreach (var line in OwnDataFile.ReadText(_auditPath).Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                using var doc = JsonDocument.Parse(line);
                var root = doc.RootElement;
                if (root.GetProperty("runId").GetString() != runId) continue;

                foreach (var step in root.GetProperty("steps").EnumerateArray())
                {
                    if (step.GetProperty("action").GetString() == nameof(ActionKind.Compress) &&
                        step.GetProperty("status").GetString() == nameof(StepStatus.Done))
                    {
                        var path = step.GetProperty("path").GetString()!;
                        results.Add((path, _decompressor(path)));
                    }
                }
            }
            catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
            {
                // A damaged audit line is skipped; the others still undo.
            }
        }

        if (results.Count > 0)
            EventLogAudit.RunUndoneEvent(runId, 0, 0, results.Count(r => r.Item2.Succeeded), DateTime.UtcNow);
        return results;
    }

    /// <summary>
    /// One step, with any unexpected failure recorded against that step: an
    /// exception must never abort the remaining steps or lose the audit record.
    /// </summary>
    private StepOutcome RunStepSafely(PlanStep step, Policy policy, string runId)
    {
        try
        {
            return RunStep(step, policy, runId);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                                      or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            AppLog.Warn($"Step failed for {step.Path}: {ex.Message}");
            return new StepOutcome(step, StepStatus.Failed, ex.Message, null);
        }
    }

    private StepOutcome RunStep(PlanStep step, Policy policy, string runId)
    {
        // Re-verified now, not trusted from when the plan was made.
        if (Planner.IsExcluded(step.Path, policy))
            return new StepOutcome(step, StepStatus.Skipped, "You asked for this folder never to be touched.", null);

        // Removal kinds can be single files (old junk); locations are folders.
        if (!Directory.Exists(step.Path) && !(Removals.IsRemovalKind(step.ItemId) && File.Exists(step.Path)))
            return new StepOutcome(step, StepStatus.Skipped, "It is no longer there.", null);

        if (step.Action == ActionKind.Compress)
        {
            // Compression removes nothing, so it needs the path rules but not
            // proof of regeneration.
            if (CleanupSafety.StructuralRefusal(step.Path) is { } refused)
                return new StepOutcome(step, StepStatus.Skipped, refused.Reason, null);

            var compressed = _compressor(step.Path);
            return compressed.Succeeded
                ? new StepOutcome(step, StepStatus.Done, $"Shrunk, saving {compressed.SavedBytes} bytes (measured).", null) { SavedBytes = compressed.SavedBytes }
                : new StepOutcome(step, StepStatus.Failed, compressed.Error, null);
        }

        // Removal kinds (junk, empty folders, leftovers, moved originals) are checked by their own rules,
        // held by the engine; scanned locations by the caller's location verdict. Either way, checked now.
        var verdict = _rules.Check(step, DateTime.UtcNow) ?? _verdictFor(step.ItemId, step.Path);
        if (!verdict.CanDelete)
            return new StepOutcome(step, StepStatus.Skipped, verdict.Reason, null);

        // The unused part of a cache: the files unread for 90 days, worked out again now, set aside together.
        if (step.ItemId == Removals.UnusedPart && step.Action == ActionKind.Hold)
        {
            var files = DevStorage.Core.Analysis.CacheStaleness.StaleFiles(step.Path, Scanning.LastAccessTracking.Detect(), DateTime.UtcNow);
            if (files.Count == 0) return new StepOutcome(step, StepStatus.Skipped, "Nothing in it is unused any more.", null);
            var part = _undo.HoldFiles(step.Path, files, step.Name, runId: runId);
            return part.Held
                ? new StepOutcome(step, StepStatus.Done, null, part.Item!.Id) { MovedBytes = part.Item.Bytes, LeftInUse = part.Item.LeftInUse }
                : new StepOutcome(step, StepStatus.Failed, part.Error, null);
        }

        if (step.Action == ActionKind.Hold)
        {
            var held = _undo.Hold(step.Path, step.Name, step.Bytes, runId: runId);
            if (!held.Held) return new StepOutcome(step, StepStatus.Failed, held.Error, null);
            return held.Item!.Partial
                ? new StepOutcome(step, StepStatus.Done,
                    $"Most of it is set aside; {held.Item.LeftInUse} item(s) in use were left. Close the program using them and run it again for the rest.",
                    held.Item.Id) { MovedBytes = held.Item.Bytes, LeftInUse = held.Item.LeftInUse }
                : new StepOutcome(step, StepStatus.Done, null, held.Item.Id) { MovedBytes = held.Item.Bytes };   // measured, not planned
        }

        // Said plainly when the bin cannot take it at all (bin off, too large, no bin on that drive).
        if (_recycler is Recycler && RecycleBinGuard.Refusal(step.Path, step.Bytes) is { } why)
            return new StepOutcome(step, StepStatus.Failed, why, null);
        // A path too long for Windows' Recycle Bin fails the same way as a file in use, so it is told apart here,
        // before anything is tried: otherwise the person is asked to close a program that holds nothing.
        if (Recycler.TooLongForBin(step.Path) is { } tooLong)
            return new StepOutcome(step, StepStatus.Failed, Recycler.LongPathRefusal(tooLong), null);
        if (_recycler.TryRecycle(step.Path))
            return new StepOutcome(step, StepStatus.Done, "In the Recycle Bin.", null);
        if (File.Exists(step.Path))
            return new StepOutcome(step, StepStatus.Failed, "In use or refused by the Recycle Bin; left where it is.", null) { LeftInUse = 1 };
        if (!Directory.Exists(step.Path))
            return new StepOutcome(step, StepStatus.Done, "In the Recycle Bin.", null);

        // The whole folder was refused, most often because a program (a browser, an editor) has one
        // file open. Move what can go, item by item, and leave only what is in use.
        // What can go is first gathered into one folder (inside the undo window, so it is tracked), so the
        // Recycle Bin gets one item instead of hundreds of loose cache files; if that fails, item by item as before.
        var before = FolderMover.SizeOf(step.Path);
        var left = RecycleGathered(step, runId) ?? RecycleWhatCan(step.Path, depth: 0);
        var moved = Math.Max(0, before - FolderMover.SizeOf(step.Path));
        if (moved == 0)
            return new StepOutcome(step, StepStatus.Failed,
                "The Recycle Bin did not take it (too large, or its files are in use). Nothing was permanently deleted.", null) { LeftInUse = left };
        return new StepOutcome(step, StepStatus.Done,
            left > 0 ? $"Most of it is in the Recycle Bin; {left} item(s) in use were left. Close the program using them and run it again for the rest."
                     : "In the Recycle Bin.", null) { MovedBytes = moved, LeftInUse = left };
    }

    private List<StepOutcome> RecycleFilesTogether(List<PlanStep> steps, Policy policy)
    {
        var outcomes = new List<StepOutcome>();
        var eligible = new List<PlanStep>();
        var now = DateTime.UtcNow;
        foreach (var step in steps)
        {
            if (Planner.IsExcluded(step.Path, policy)) { outcomes.Add(new StepOutcome(step, StepStatus.Skipped, "You asked for this folder never to be touched.", null)); continue; }
            var verdict = _rules.Check(step, now) ?? _verdictFor(step.ItemId, step.Path);
            if (!verdict.CanDelete) { outcomes.Add(new StepOutcome(step, StepStatus.Skipped, verdict.Reason, null)); continue; }
            if (Recycler.TooLongForBin(step.Path) is { } tooLong) { outcomes.Add(new StepOutcome(step, StepStatus.Failed, Recycler.LongPathRefusal(tooLong), null)); continue; }
            eligible.Add(step);
        }
        // Gathered per junk folder into one folder and recycled as one item, so a clean puts one entry in the
        // Recycle Bin instead of hundreds; what could not be gathered goes file by file as before.
        var goneSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var roots = new[] { _rules.JunkRoots.Temp, _rules.JunkRoots.ErrorReports, _rules.JunkRoots.CrashDumps };
        foreach (var group in eligible.GroupBy(s => roots.FirstOrDefault(r => IsUnder(s.Path, r))))
            if (group.Key is { } root) goneSet.UnionWith(RecycleJunkGathered(root, group.ToList()));
        var rest = eligible.Where(s => !goneSet.Contains(s.Path)).Select(s => s.Path).ToList();
        IReadOnlyList<string> gone;
        try { gone = rest.Count > 0 ? _recycler.RecycleMany(rest) : []; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { gone = []; }
        goneSet.UnionWith(gone);
        foreach (var step in eligible)
            outcomes.Add(goneSet.Contains(step.Path)
                ? new StepOutcome(step, StepStatus.Done, "In the Recycle Bin.", null)
                : new StepOutcome(step, StepStatus.Failed, "In use or refused by the Recycle Bin; left where it is.", null) { LeftInUse = 1 });
        return outcomes;
    }

    /// <summary>
    /// Moves the junk files that are not open into "Sparewise cleaned DATE" inside their junk folder, keeping
    /// their sub-folders, and recycles that one folder. Returns the paths that went. If the bin refuses the
    /// folder, everything is moved back and nothing is reported gone.
    /// </summary>
    private IReadOnlyList<string> RecycleJunkGathered(string root, List<PlanStep> steps)
    {
        if (steps.Count < 2) return [];
        var gather = Path.Combine(root, $"Sparewise cleaned {DateTime.Now:yyyy-MM-dd HHmmss}");
        if (Directory.Exists(gather)) return [];
        var moved = new List<(string From, string To)>();
        try
        {
            foreach (var step in steps)
            {
                if (FolderMover.IsOpen(step.Path)) continue;
                var target = Path.Combine(gather, Path.GetRelativePath(root, step.Path));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                try { File.Move(step.Path, target); moved.Add((step.Path, target)); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
            if (moved.Count > 0 && _recycler.TryRecycle(gather)) return moved.Select(m => m.From).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }

        // Not recycled: every file back where it was, then the empty gathering folder removed.
        foreach (var (from, to) in moved)
            try { if (File.Exists(to) && !File.Exists(from)) File.Move(to, from); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        try { if (Directory.Exists(gather) && !Directory.EnumerateFiles(gather, "*", SearchOption.AllDirectories).Any()) Directory.Delete(gather, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return [];
    }

    private static bool IsUnder(string path, string root)
    {
        if (string.IsNullOrEmpty(root)) return false;
        var r = Path.GetFullPath(root).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
        return Path.GetFullPath(path).StartsWith(r, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Moves everything not in use into one "NAME (cleaned DATE)" folder inside the undo window, recorded there
    /// first, and recycles that one folder. Returns how many items stayed, or null when gathering was not
    /// possible (nothing is lost: anything gathered is put back, or stays recorded in the undo window).
    /// Gathering beside the folder, as before, left the files untracked if the process died before the bin
    /// call; inside the undo window a crash leaves a record that <see cref="UndoWindow.Recover"/> settles.
    /// </summary>
    private int? RecycleGathered(PlanStep step, string runId)
    {
        var gather = _undo.BeginGather(step.Path, step.Name, runId);
        if (gather is null) return null;
        var recycled = false;
        try { recycled = _recycler.TryRecycle(gather.Item.HeldPath); }
        finally { _undo.EndGather(gather.Item, recycled); }
        return recycled ? gather.Left : null;
    }

    /// <summary>Recycles the contents of a folder, going into folders that hold something in use; returns how many items stayed.</summary>
    private int RecycleWhatCan(string folder, int depth)
    {
        List<string> children;
        try { children = Directory.EnumerateFileSystemEntries(folder).ToList(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return 1; }
        var gone = _recycler.RecycleMany(children).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var left = 0;
        foreach (var child in children.Where(c => !gone.Contains(c)))
        {
            var isFolder = Directory.Exists(child) && (File.GetAttributes(child) & FileAttributes.ReparsePoint) == 0;
            left += isFolder && depth < 4 ? RecycleWhatCan(child, depth + 1) : 1;
        }
        return left;
    }

    private void Audit(Plan plan, string runId, IReadOnlyList<StepOutcome> outcomes, bool confirmed, DateTime now)
    {
        try
        {
            using var buffer = new MemoryStream();
            using (var json = new Utf8JsonWriter(buffer))
            {
                json.WriteStartObject();
                json.WriteString("runId", runId);
                json.WriteString("planId", plan.Id);
                json.WriteString("atUtc", now);
                json.WriteBoolean("confirmedByPerson", confirmed);
                json.WriteStartArray("steps");
                foreach (var o in outcomes)
                {
                    json.WriteStartObject();
                    json.WriteString("item", o.Step.ItemId);
                    json.WriteString("path", o.Step.Path);
                    json.WriteString("action", o.Step.Action.ToString());
                    json.WriteNumber("bytes", o.Step.Bytes);
                    json.WriteString("status", o.Status.ToString());
                    if (o.Detail is not null) json.WriteString("detail", o.Detail);
                    if (o.HeldId is not null) json.WriteString("heldId", o.HeldId);
                    json.WriteEndObject();
                }
                json.WriteEndArray();
                json.WriteEndObject();
            }

            Directory.CreateDirectory(Path.GetDirectoryName(_auditPath)!);
            File.AppendAllText(_auditPath, Encoding.UTF8.GetString(buffer.ToArray()) + Environment.NewLine);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn($"Could not write the audit log: {ex.Message}");
        }

        // A copy for the organization's monitoring (Windows Application log); never throws.
        EventLogAudit.PlanApplied(plan, runId, outcomes, confirmed, now);
    }

    private static ApplyOutcome Refused(string reason) =>
        new() { Applied = false, RunId = null, Refusal = reason, Steps = [] };
}
