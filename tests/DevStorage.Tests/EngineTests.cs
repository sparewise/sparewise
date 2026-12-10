using DevStorage.Core.Cleanup;
using DevStorage.Core.Engine;
using DevStorage.Core.Models;

namespace DevStorage.Tests;

/// <summary>
/// Plan → approve → apply. Every directory is created in a sandbox, and the
/// Recycle Bin is faked, so nothing outside the sandbox is touched.
/// </summary>
public sealed class EngineTests
{
    private sealed class FakeRecycler(bool accept) : IRecycler
    {
        public bool TryRecycle(string path)
        {
            if (!accept) return false;
            Directory.Delete(path, recursive: true);
            return true;
        }
    }

    private static readonly CleanupVerdict Allowed = new() { Eligibility = CleanupEligibility.Eligible, Reason = "ok" };

    private static Item Item(string id, string path, long bytes, bool removable = true, long? lasting = null) => new()
    {
        Id = id,
        Name = id,
        Category = ArtifactCategory.PackageCache,
        Path = path,
        Bytes = bytes,
        Proofs = removable ? [new RestoreProof(RestoreProofKind.Regenerates, $"{id} rebuilds")] : [],
        Removable = removable,
        Reason = "test",
        LastingSaving30Days = lasting
    };

    private sealed class Rig : IDisposable
    {
        public SandboxDirectory Sandbox { get; } = new();
        public string UndoRoot => Path.Combine(Sandbox.Root, "undo");
        public string Audit => Path.Combine(Sandbox.Root, "audit.jsonl");
        public Func<string, string, CleanupVerdict> Verdict { get; set; } = (_, _) => Allowed;

        public Executor Executor(bool binAccepts = true) =>
            new(new UndoWindow(UndoRoot, new FakeRecycler(binAccepts)), (i, p) => Verdict(i, p), Audit, new FakeRecycler(binAccepts));

        public string Cache(string name, int bytes = 1000)
        {
            var dir = Sandbox.CreateDirectory(name);
            Sandbox.CreateFile(Path.Combine(name, "data.bin"), bytes);
            return dir;
        }

        public void Dispose() => Sandbox.Dispose();
    }

    [Fact]
    public void The_planner_only_offers_removable_items_and_stops_at_the_target()
    {
        using var rig = new Rig();
        var items = new[]
        {
            Item("big", rig.Cache("big"), 10_000), Item("mid", rig.Cache("mid"), 5_000),
            Item("model", rig.Cache("model"), 50_000, removable: false), Item("small", rig.Cache("small"), 1_000)
        };

        var plan = Planner.FreeBytes(items, 12_000, rig.UndoRoot);

        Assert.Equal(["big", "mid"], plan.Steps.Where(s => !s.OnlyIfShort).Select(s => s.ItemId));
        Assert.Equal(["small"], plan.Steps.Where(s => s.OnlyIfShort).Select(s => s.ItemId));   // the only other one, kept as a spare
        Assert.DoesNotContain(plan.Steps, s => s.ItemId == "model");
        Assert.True(plan.FullyReversible);            // sandbox is on the undo volume
    }

    [Fact]
    public void Space_that_rebuilds_offline_or_sat_unused_is_freed_before_caches_that_must_download_again()
    {
        using var rig = new Rig();
        var now = DateTime.UtcNow;
        var npmInUse = Item("npm", rig.Cache("npm"), 6_000) with { ComesBackByDownload = true, LastUsedUtc = now.AddDays(-1) };
        var shaders = Item("shaders", rig.Cache("shaders"), 4_000) with { ComesBackByDownload = false };
        var oldPip = Item("pip", rig.Cache("pip"), 3_000) with { ComesBackByDownload = true, LastUsedUtc = now.AddDays(-90) };

        var plan = Planner.FreeBytes([npmInUse, shaders, oldPip], 5_000, rig.UndoRoot, nowUtc: now);

        // npm alone would cover it, but the next build would download it all again; the cheap two do instead.
        Assert.Equal(["pip", "shaders"], plan.Steps.Where(s => !s.OnlyIfShort).Select(s => s.ItemId).Order());
    }

    [Fact]
    public void When_the_chosen_cache_is_held_open_a_spare_reaches_the_goal()
    {
        // Found in the VM: "free 5MB" chose the Edge cache while Edge ran; a free npm cache was never tried.
        using var rig = new Rig();
        var edge = rig.Cache("edge", 8_000);
        var npm = rig.Cache("npm", 20_000);
        var plan = Planner.FreeBytes([Item("edge", edge, 8_000), Item("npm", npm, 20_000)], 5_000, rig.UndoRoot);
        Assert.Equal("edge", Assert.Single(plan.Steps, s => !s.OnlyIfShort).ItemId);

        ApplyOutcome outcome;
        using (new FileStream(Path.Combine(edge, "data.bin"), FileMode.Open, FileAccess.Read, FileShare.None))   // nothing in it can move
            outcome = rig.Executor().Apply(plan, Policy.Default, confirmedByPerson: true);

        Assert.Equal([StepStatus.Failed, StepStatus.Done], outcome.Steps.Select(s => s.Status));
        Assert.False(Directory.Exists(npm));
        Assert.Contains("Goal of", Verification.Describe(outcome, outcome.GoalBytes));
        Assert.DoesNotContain("not reached", Verification.Describe(outcome, outcome.GoalBytes));
    }

    [Fact]
    public void Spares_never_push_an_agents_plan_over_the_persons_cap()
    {
        using var rig = new Rig();
        var policy = new Policy { AllowUnattendedReversible = true, MaxUnattendedBytes = 10_000 };
        var plan = Planner.FreeBytes([Item("edge", rig.Cache("edge"), 8_000), Item("npm", rig.Cache("npm"), 20_000)], 5_000, rig.UndoRoot, policy);

        Assert.DoesNotContain(plan.Steps, s => s.OnlyIfShort);              // 8 KB + 20 KB would exceed the 10 KB cap
        Assert.Null(Executor.UnattendedRefusal(plan, policy));
    }

    [Fact]
    public void A_spare_is_left_alone_when_the_goal_was_reached_without_it()
    {
        using var rig = new Rig();
        var edge = rig.Cache("edge", 8_000);
        var npm = rig.Cache("npm", 20_000);
        var plan = Planner.FreeBytes([Item("edge", edge, 8_000), Item("npm", npm, 20_000)], 5_000, rig.UndoRoot);

        var outcome = rig.Executor().Apply(plan, Policy.Default, confirmedByPerson: true);

        Assert.Equal([StepStatus.Done, StepStatus.Skipped], outcome.Steps.Select(s => s.Status));
        Assert.True(Directory.Exists(npm));
    }

    [Fact]
    public void A_saved_plan_keeps_its_spares_and_its_compression_estimate()
    {
        using var rig = new Rig();
        var store = new PlanStore(Path.Combine(rig.Sandbox.Root, "plans"));
        var plan = Planner.FreeBytes([Item("a", rig.Cache("a"), 8_000), Item("b", rig.Cache("b"), 20_000)], 5_000, rig.UndoRoot);
        plan = plan with { Steps = [.. plan.Steps, plan.Steps[0] with { ItemId = "c", Action = ActionKind.Compress, FreesNowBytes = 1_234 }] };

        store.Save(plan);
        var loaded = store.Load(plan.Id)!;

        Assert.Equal(plan.Steps.Select(s => s.OnlyIfShort), loaded.Steps.Select(s => s.OnlyIfShort));
        Assert.Equal(1_234, loaded.Steps[^1].FreesNowBytes);
        Assert.Equal(plan.PlannedBytes, loaded.PlannedBytes);
    }

    [Fact]
    public void Lasting_savings_outrank_raw_size()
    {
        using var rig = new Rig();
        // "regrows" is bigger but is back within the month; "stays" stays freed.
        var items = new[]
        {
            Item("regrows", rig.Cache("regrows"), 10_000, lasting: 0),
            Item("stays", rig.Cache("stays"), 6_000, lasting: 6_000)
        };

        var plan = Planner.FreeBytes(items, 5_000, rig.UndoRoot);

        Assert.Equal("stays", Assert.Single(plan.Steps, s => !s.OnlyIfShort).ItemId);
        Assert.Equal("regrows", Assert.Single(plan.Steps, s => s.OnlyIfShort).ItemId);
    }

    [Fact]
    public void By_default_nothing_applies_without_a_person()
    {
        using var rig = new Rig();
        var cache = rig.Cache("npm");
        var plan = Planner.FreeBytes([Item("npm", cache, 1000)], 1, rig.UndoRoot);

        var outcome = rig.Executor().Apply(plan, Policy.Default, confirmedByPerson: false);

        Assert.False(outcome.Applied);
        Assert.Contains("person", outcome.Refusal);
        Assert.True(Directory.Exists(cache));
    }

    [Fact]
    public void A_confirmed_plan_holds_items_and_undo_brings_them_back()
    {
        using var rig = new Rig();
        var cache = rig.Cache("npm");
        var plan = Planner.FreeBytes([Item("npm", cache, 1000)], 1, rig.UndoRoot);
        var executor = rig.Executor();

        var outcome = executor.Apply(plan, Policy.Default, confirmedByPerson: true);

        Assert.True(outcome.Applied);
        Assert.Equal(1000, outcome.RemovedBytes);
        Assert.False(Directory.Exists(cache));
        Assert.Contains(outcome.RunId!, File.ReadAllText(rig.Audit));

        var undone = executor.Undo(outcome.RunId!);

        Assert.True(Assert.Single(undone).Result.Restored);
        Assert.True(File.Exists(Path.Combine(cache, "data.bin")));
    }

    [Fact]
    public void A_held_step_reports_what_was_measured_not_what_the_plan_expected()
    {
        using var rig = new Rig();
        var cache = rig.Cache("npm", 1000);
        var plan = Planner.FreeBytes([Item("npm", cache, 5000)], 1, rig.UndoRoot);   // scanned as 5,000; 1,000 is there now

        var outcome = rig.Executor().Apply(plan, Policy.Default, confirmedByPerson: true);

        Assert.Equal(1000, Assert.Single(outcome.Steps).MovedBytes);
        Assert.Equal(1000, outcome.RemovedBytes);
    }

    [Fact]
    public void Unattended_apply_needs_policy_reversibility_and_the_cap()
    {
        using var rig = new Rig();
        var plan = Planner.FreeBytes([Item("npm", rig.Cache("npm"), 1000)], 1, rig.UndoRoot);

        Assert.NotNull(Executor.UnattendedRefusal(plan, Policy.Default));
        Assert.NotNull(Executor.UnattendedRefusal(plan, new Policy { AllowUnattendedReversible = true, MaxUnattendedBytes = 10 }));
        Assert.Null(Executor.UnattendedRefusal(plan, new Policy { AllowUnattendedReversible = true }));

        var recyclePlan = plan with { Steps = [plan.Steps[0] with { Action = ActionKind.Recycle }] };
        Assert.NotNull(Executor.UnattendedRefusal(recyclePlan, new Policy { AllowUnattendedReversible = true }));
    }

    [Fact]
    public void Apply_re_verifies_and_skips_a_step_that_is_no_longer_safe()
    {
        using var rig = new Rig();
        var cache = rig.Cache("npm");
        var plan = Planner.FreeBytes([Item("npm", cache, 1000)], 1, rig.UndoRoot);

        rig.Verdict = (_, _) => new CleanupVerdict { Eligibility = CleanupEligibility.Refused, Reason = "changed" };
        var outcome = rig.Executor().Apply(plan, Policy.Default, confirmedByPerson: true);

        Assert.Equal(StepStatus.Skipped, Assert.Single(outcome.Steps).Status);
        Assert.True(Directory.Exists(cache));
    }

    [Fact]
    public void An_expired_plan_is_refused()
    {
        using var rig = new Rig();
        var cache = rig.Cache("npm");
        var plan = Planner.FreeBytes([Item("npm", cache, 1000)], 1, rig.UndoRoot, nowUtc: DateTime.UtcNow.AddHours(-2));

        var outcome = rig.Executor().Apply(plan, Policy.Default, confirmedByPerson: true);

        Assert.False(outcome.Applied);
        Assert.Contains("expired", outcome.Refusal);
        Assert.True(Directory.Exists(cache));
    }

    [Fact]
    public void Excluded_paths_are_never_planned_or_applied()
    {
        using var rig = new Rig();
        var cache = rig.Cache("npm");
        var policy = new Policy { ExcludedPaths = [cache] };

        Assert.Empty(Planner.FreeBytes([Item("npm", cache, 1000)], 1, rig.UndoRoot, policy).Steps);

        // Even a plan made before the exclusion is skipped at apply time.
        var plan = Planner.FreeBytes([Item("npm", cache, 1000)], 1, rig.UndoRoot);
        var outcome = rig.Executor().Apply(plan, policy, confirmedByPerson: true);

        Assert.Equal(StepStatus.Skipped, Assert.Single(outcome.Steps).Status);
        Assert.True(Directory.Exists(cache));
    }

    [Fact]
    public void Plans_round_trip_and_bad_ids_are_rejected()
    {
        using var rig = new Rig();
        var store = new PlanStore(Path.Combine(rig.Sandbox.Root, "plans"));
        var plan = Planner.FreeBytes([Item("npm", rig.Cache("npm"), 1000)], 1, rig.UndoRoot);

        store.Save(plan);
        var loaded = store.Load(plan.Id)!;

        Assert.Equal(plan.Steps.Single().Path, loaded.Steps.Single().Path);
        Assert.Equal(plan.ConfirmationCode, loaded.ConfirmationCode);
        Assert.Null(store.Load(@"..\..\evil"));
        Assert.Null(store.Load("not-a-plan"));
    }

    [Fact]
    public void A_broken_policy_file_fails_closed()
    {
        using var rig = new Rig();
        var path = Path.Combine(rig.Sandbox.Root, "policy.json");

        File.WriteAllText(path, "{ allowUnattendedReversible: true, broken");
        Assert.False(PlanStore.LoadPolicy(path).AllowUnattendedReversible);

        File.WriteAllText(path, """{"allowUnattendedReversible": true, "maxUnattendedBytes": 5}""");
        var policy = PlanStore.LoadPolicy(path);
        Assert.True(policy.AllowUnattendedReversible);
        Assert.Equal(5, policy.MaxUnattendedBytes);
    }

    // ---- compression: frees space now, removes nothing -----------------------

    // Compression is Windows' own transparent file compression, and the test
    // sandbox is only inside the user profile (where compression is allowed) on
    // Windows, where the temp folder lives under it.
    private const string CompressionOnlyOnWindows = "Transparent compression is a Windows feature; covered by the Windows CI job.";

    private static Item Cold(string id, string path, long bytes, ArtifactCategory category = ArtifactCategory.IdeCache,
        int idleDays = 90) =>
        Item(id, path, bytes) with { Category = category, LastUsedUtc = DateTime.UtcNow.AddDays(-idleDays) };

    [WindowsFact(CompressionOnlyOnWindows)]
    public void Compression_is_planned_only_for_cold_compressible_items()
    {
        using var rig = new Rig();
        var items = new[]
        {
            Cold("sdk", rig.Cache("sdk"), 10_000),
            Cold("recent", rig.Cache("recent"), 10_000, idleDays: 3),
            Cold("model", rig.Cache("model"), 10_000, ArtifactCategory.AiModels),
            Cold("archives", rig.Cache("archives"), 10_000),
            Item("undated", rig.Cache("undated"), 10_000) with { Category = ArtifactCategory.IdeCache }
        };

        var plan = Planner.CompressCold(items, path => path.EndsWith("archives") ? 0.05 : 0.5);

        var step = Assert.Single(plan.Steps);
        Assert.Equal("sdk", step.ItemId);
        Assert.Equal(ActionKind.Compress, step.Action);
        Assert.Equal(5_000, step.FreesNowBytes);
        Assert.Equal(5_000, plan.FreesNowBytes);
        Assert.True(plan.FullyReversible);
    }

    [Fact]
    public void Holding_frees_nothing_now_and_the_plan_says_so()
    {
        using var rig = new Rig();
        var plan = Planner.FreeBytes([Item("npm", rig.Cache("npm"), 1000)], 1, rig.UndoRoot);

        Assert.Equal(0, plan.FreesNowBytes);
        Assert.Equal(1000, plan.TotalBytes);
    }

    /// <summary>A bin that refuses a whole folder (one file in use) but takes its other items.</summary>
    private sealed class InUseRecycler : IRecycler
    {
        public bool TryRecycle(string path) => false;
        public IReadOnlyList<string> RecycleMany(IReadOnlyList<string> paths)
        {
            static bool InUse(string p) => Path.GetFileName(p).StartsWith("in-use", StringComparison.Ordinal) ||
                (Directory.Exists(p) && Directory.EnumerateFiles(p, "in-use*", SearchOption.AllDirectories).Any());
            var gone = paths.Where(p => !InUse(p)).ToList();
            foreach (var p in gone) { if (Directory.Exists(p)) Directory.Delete(p, true); else File.Delete(p); }
            return gone;
        }
    }

    [Fact]
    public void When_a_program_holds_one_file_the_rest_of_a_cache_still_goes_and_the_result_is_measured()
    {
        // Found on a clean PC: an open Edge kept its whole cache from the Recycle Bin.
        using var rig = new Rig();
        var dir = rig.Cache("edge");
        File.WriteAllBytes(Path.Combine(dir, "a.bin"), new byte[600]);
        Directory.CreateDirectory(Path.Combine(dir, "sub"));
        File.WriteAllBytes(Path.Combine(dir, "sub", "b.bin"), new byte[400]);
        File.WriteAllBytes(Path.Combine(dir, "sub", "in-use.journal"), new byte[100]);
        var before = new DirectoryInfo(dir).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length);

        var executor = new Executor(new UndoWindow(rig.UndoRoot, new FakeRecycler(true)), (_, _) => Allowed, rig.Audit, new InUseRecycler());
        var plan = Planner.FreeBytes([Item("edge", dir, before)], 1, rig.UndoRoot);
        plan = plan with { Steps = [plan.Steps[0] with { Action = ActionKind.Recycle }] };
        var outcome = executor.Apply(plan, Policy.Default, confirmedByPerson: true);

        var step = Assert.Single(outcome.Steps);
        Assert.Equal(StepStatus.Done, step.Status);
        Assert.Equal(1, step.LeftInUse);
        Assert.Equal(before - 100, step.MovedBytes);
        Assert.Equal(before - 100, outcome.RemovedBytes);          // measured, not the planned size
        Assert.True(File.Exists(Path.Combine(dir, "sub", "in-use.journal")));
    }

    /// <summary>Refuses a folder while any file in it is open (as Windows does); records what it took.</summary>
    private sealed class LockAwareBin : IRecycler
    {
        public List<string> Taken { get; } = [];
        public bool TryRecycle(string path)
        {
            try
            {
                foreach (var f in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
                    using (new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.None)) { }   // all or nothing
                Directory.Delete(path, recursive: true); Taken.Add(path); return true;
            }
            catch (IOException) { return false; }
        }
    }

    [Fact]
    public void A_cache_with_an_open_file_reaches_the_bin_as_one_item_and_the_open_file_stays()
    {
        // Found in the VM: an open Edge turned one cache into 216 separate Recycle Bin items.
        using var rig = new Rig();
        var dir = rig.Cache("edge");
        Directory.CreateDirectory(Path.Combine(dir, "sub"));
        for (var i = 0; i < 20; i++) File.WriteAllBytes(Path.Combine(dir, "sub", $"f{i}.bin"), new byte[100]);
        var open = Path.Combine(dir, "sub", "journal");
        File.WriteAllBytes(open, new byte[50]);
        var before = new DirectoryInfo(dir).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length);
        var bin = new LockAwareBin();

        using (new FileStream(open, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete))   // as browsers hold cache files: renamable
        {
            var executor = new Executor(new UndoWindow(rig.UndoRoot, new FakeRecycler(true)), (_, _) => Allowed, rig.Audit, bin);
            var plan = Planner.FreeBytes([Item("edge", dir, before)], 1, rig.UndoRoot);
            plan = plan with { Steps = [plan.Steps[0] with { Action = ActionKind.Recycle }] };
            var step = Assert.Single(executor.Apply(plan, Policy.Default, confirmedByPerson: true).Steps);

            Assert.Equal(StepStatus.Done, step.Status);
            Assert.Equal(1, step.LeftInUse);
            Assert.Equal(before - 50, step.MovedBytes);
        }
        Assert.Contains("(cleaned ", Path.GetFileName(Assert.Single(bin.Taken)));
        Assert.True(File.Exists(open));
    }

    /// <summary>A bin that, when asked, checks the item is already on record in the undo window; then takes it.</summary>
    private sealed class RecordCheckingBin(string undoRoot) : IRecycler
    {
        public bool WasRecorded { get; private set; }
        public bool WasInsideUndoRoot { get; private set; }
        public bool TryRecycle(string path)
        {
            // Everything of the cache is gathered; the whole cache itself is declined, as Windows does with an open file.
            if (!path.StartsWith(undoRoot, StringComparison.OrdinalIgnoreCase)) return false;
            WasInsideUndoRoot = true;
            WasRecorded = new UndoWindow(undoRoot, new FakeRecycler(true)).List().Any(i => string.Equals(i.HeldPath, path, StringComparison.OrdinalIgnoreCase));
            Directory.Delete(path, recursive: true);
            return true;
        }
    }

    [Fact]
    public void What_is_gathered_for_the_bin_is_on_record_in_the_undo_window_before_the_bin_is_asked()
    {
        // Review finding: the gathering folder sat beside the cache with no record, so a crash or power cut between
        // gathering and the bin call stranded the files where nothing tracked them and nobody was told.
        using var rig = new Rig();
        var dir = rig.Cache("edge");
        Directory.CreateDirectory(Path.Combine(dir, "sub"));
        File.WriteAllBytes(Path.Combine(dir, "sub", "b.bin"), new byte[400]);
        var bin = new RecordCheckingBin(rig.UndoRoot);
        var undo = new UndoWindow(rig.UndoRoot, new FakeRecycler(true));

        var executor = new Executor(undo, (_, _) => Allowed, rig.Audit, bin);
        var step = Assert.Single(executor.Apply(RecyclePlan(dir), Policy.Default, confirmedByPerson: true).Steps);

        Assert.Equal(StepStatus.Done, step.Status);
        Assert.True(bin.WasInsideUndoRoot, "The gathered folder was not inside the undo window.");
        Assert.True(bin.WasRecorded, "The gathered folder had no record when the bin was asked to take it.");
        Assert.Equal(1400, step.MovedBytes);
        Assert.Empty(undo.List());                                                           // taken by the bin: no record stays
        Assert.Empty(Directory.EnumerateFileSystemEntries(Path.Combine(rig.UndoRoot, "items")));   // and no empty folder either
        Assert.DoesNotContain(Directory.EnumerateFileSystemEntries(rig.Sandbox.Root), e => e.Contains("(cleaned"));   // nothing beside the cache
    }

    private const string LongPathsOnlyOnWindows = "Only Windows' Recycle Bin has a path length limit.";

    /// <summary>A bin that takes files as well as folders (stands in for the real one, inside the sandbox).</summary>
    private sealed class FileBin : IRecycler
    {
        public bool TryRecycle(string path)
        {
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true); else File.Delete(path);
            return true;
        }
    }

    /// <summary>A file deep enough that its full path passes Windows' Recycle Bin limit; the folder it was made in.</summary>
    private static string DeepFile(SandboxDirectory sandbox, string top)
    {
        var relative = top;
        while (Path.Combine(sandbox.Root, relative).Length < Recycler.MaxBinPathLength + 20)
            relative = Path.Combine(relative, new string('n', 40));
        return sandbox.CreateFile(Path.Combine(relative, "deep.bin"), 100);
    }

    [WindowsFact(LongPathsOnlyOnWindows)]
    public void A_path_too_long_for_the_Recycle_Bin_is_said_so_and_never_called_in_use()
    {
        // Review finding: SHFileOperation refuses paths of 260 characters or more (a deep node_modules), and the
        // engine then reported "in use", so the person was asked to close a program that held nothing.
        using var rig = new Rig();
        var cache = rig.Cache("modules");
        var deep = DeepFile(rig.Sandbox, "modules");
        Assert.True(deep.Length > Recycler.MaxBinPathLength);

        var outcome = rig.Executor(binAccepts: true).Apply(RecyclePlan(cache), Policy.Default, confirmedByPerson: true);

        var step = Assert.Single(outcome.Steps);
        Assert.Equal(StepStatus.Failed, step.Status);
        Assert.Contains("characters long", step.Detail);
        Assert.DoesNotContain("in use", step.Detail, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, step.LeftInUse);                         // so no program is named to the person or an agent
        Assert.True(File.Exists(deep));
        Assert.True(File.Exists(Path.Combine(cache, "data.bin")));   // nothing was taken piecemeal either
    }

    [WindowsFact(LongPathsOnlyOnWindows)]
    public void A_junk_file_with_a_path_too_long_for_the_bin_is_reported_as_such_and_the_rest_still_goes()
    {
        using var rig = new Rig();
        var temp = rig.Sandbox.CreateDirectory("Temp");
        var fine = rig.Sandbox.CreateFile(Path.Combine("Temp", "old.tmp"), 10);
        var deep = DeepFile(rig.Sandbox, "Temp");
        foreach (var f in new[] { fine, deep })
        {
            File.SetCreationTimeUtc(f, DateTime.UtcNow.AddDays(-30));
            File.SetLastWriteTimeUtc(f, DateTime.UtcNow.AddDays(-30));
        }
        var rules = new RemovalRules { JunkRoots = new(temp, Path.Combine(rig.Sandbox.Root, "WER"), Path.Combine(rig.Sandbox.Root, "Dumps")) };
        var executor = new Executor(new UndoWindow(rig.UndoRoot, new FakeRecycler(true)), (_, _) => Allowed, rig.Audit, new FileBin(), rules: rules);
        var now = DateTime.UtcNow;
        var plan = new Plan
        {
            Id = Guid.NewGuid().ToString("N"), CreatedUtc = now, ExpiresUtc = now.AddHours(1), TargetBytes = 0,
            Steps = new[] { fine, deep }.Select(p => new PlanStep { ItemId = Removals.Junk, Name = Path.GetFileName(p), Path = p, Bytes = 10, Action = ActionKind.Recycle, Reason = "test" }).ToList()
        };

        var outcome = executor.Apply(plan, Policy.Default, confirmedByPerson: true);

        var fineStep = Assert.Single(outcome.Steps, s => s.Step.Path == fine);
        var deepStep = Assert.Single(outcome.Steps, s => s.Step.Path == deep);
        Assert.Equal(StepStatus.Done, fineStep.Status);
        Assert.Equal(StepStatus.Failed, deepStep.Status);
        Assert.Contains("characters long", deepStep.Detail);
        Assert.Equal(0, deepStep.LeftInUse);
        Assert.False(File.Exists(fine));
        Assert.True(File.Exists(deep));
    }

    [WindowsFact(CompressionOnlyOnWindows)]
    public void A_compress_run_is_undone_by_decompressing_what_it_compressed()
    {
        using var rig = new Rig();
        var dir = rig.Cache("sdk");
        var compressed = new List<string>();
        var decompressed = new List<string>();

        var executor = new Executor(
            new UndoWindow(rig.UndoRoot, new FakeRecycler(true)), (_, _) => Allowed, rig.Audit, new FakeRecycler(true),
            compressor: p => { compressed.Add(p); return new(true, 1000, 400, null); },
            decompressor: p => { decompressed.Add(p); return new(true, 400, 1000, null); });

        var plan = Planner.CompressCold([Cold("sdk", dir, 1000)], _ => 0.6);
        var outcome = executor.Apply(plan, Policy.Default, confirmedByPerson: true);

        Assert.Equal([dir], compressed);
        Assert.True(Directory.Exists(dir));                      // nothing moved or removed

        var undone = executor.UndoCompression(outcome.RunId!);

        Assert.Equal([dir], decompressed);
        Assert.True(Assert.Single(undone).Result.Succeeded);
    }

    // ---- autopilot: least destructive first, honest about time -----------------

    [Fact]
    public void Above_the_floor_the_autopilot_proposes_nothing()
    {
        using var rig = new Rig();
        var decision = Autopilot.Decide(100_000, 50_000, [Cold("sdk", rig.Cache("sdk"), 10_000)], _ => 0.5, rig.UndoRoot);

        Assert.False(decision.Needed);
        Assert.Empty(decision.Compress.Steps);
        Assert.Null(decision.Remove);
    }

    [WindowsFact(CompressionOnlyOnWindows)]
    public void Compression_comes_first_and_only_as_much_as_needed()
    {
        using var rig = new Rig();
        var items = new[] { Cold("a", rig.Cache("a"), 10_000), Cold("b", rig.Cache("b"), 8_000), Cold("c", rig.Cache("c"), 1_000) };

        var decision = Autopilot.Decide(freeBytes: 45_000, floorBytes: 50_000, items, _ => 0.5, rig.UndoRoot);

        Assert.True(decision.CompressionReachesFloor);
        Assert.Equal(["a"], decision.Compress.Steps.Select(s => s.ItemId));   // 5,000 covers the 5,000 shortfall
        Assert.Null(decision.Remove);
    }

    [WindowsFact(CompressionOnlyOnWindows)]
    public void When_compression_falls_short_removal_covers_the_rest_and_frees_nothing_now()
    {
        using var rig = new Rig();
        var items = new[]
        {
            Cold("sdk", rig.Cache("sdk"), 10_000),
            Item("npm", rig.Cache("npm"), 40_000)          // removable cache, not cold
        };

        var decision = Autopilot.Decide(freeBytes: 20_000, floorBytes: 50_000, items, _ => 0.5, rig.UndoRoot);

        Assert.False(decision.CompressionReachesFloor);
        Assert.Equal(5_000, decision.Compress.FreesNowBytes);
        Assert.NotNull(decision.Remove);
        Assert.Equal("npm", Assert.Single(decision.Remove!.Steps).ItemId);
        Assert.Equal(0, decision.Remove.FreesNowBytes);
    }

    [WindowsFact(CompressionOnlyOnWindows)]
    public void Emulator_images_are_never_proposed_for_compression()
    {
        using var rig = new Rig();
        var items = new[] { Cold("android-avd", rig.Cache("avd"), 50_000), Cold("sdk", rig.Cache("sdk"), 10_000) };

        var plan = Planner.CompressCold(items, _ => 0.5);

        Assert.Equal(["sdk"], plan.Steps.Select(s => s.ItemId));
    }

    [Fact]
    public void A_relative_excluded_path_makes_the_policy_fall_back_to_the_safe_default()
    {
        using var rig = new Rig();
        var path = Path.Combine(rig.Sandbox.Root, "policy.json");
        File.WriteAllText(path, """{"allowUnattendedReversible": true, "excludedPaths": ["projects\keep"]}""");

        Assert.False(PlanStore.LoadPolicy(path).AllowUnattendedReversible);
    }

    [Fact]
    public void Expired_plans_are_removed_and_current_ones_kept()
    {
        using var rig = new Rig();
        var store = new PlanStore(Path.Combine(rig.Sandbox.Root, "plans"));
        var old = Planner.FreeBytes([Item("a", rig.Cache("a"), 10)], 1, rig.UndoRoot, nowUtc: DateTime.UtcNow.AddDays(-3));
        var current = Planner.FreeBytes([Item("b", rig.Cache("b"), 10)], 1, rig.UndoRoot);
        store.Save(old);
        store.Save(current);

        store.RemoveExpired();

        Assert.Null(store.Load(old.Id));
        Assert.NotNull(store.Load(current.Id));
    }

    // ---- recycle steps (ported from the retired CleanupEngine tests) ----------

    private static Plan RecyclePlan(params string[] paths)
    {
        var now = DateTime.UtcNow;
        return new Plan
        {
            Id = Guid.NewGuid().ToString("N"), CreatedUtc = now, ExpiresUtc = now.AddHours(1), TargetBytes = 0,
            Steps = paths.Select(p => new PlanStep
            {
                ItemId = Path.GetFileName(p), Name = Path.GetFileName(p), Path = p, Bytes = 100,
                Action = ActionKind.Recycle, Reason = "test"
            }).ToList()
        };
    }

    private sealed class SelectiveBin(string declines) : IRecycler
    {
        public bool TryRecycle(string path)
        {
            // Declines the item and anything made from it (its contents, the folder they are gathered into).
            if (path.Contains(declines, StringComparison.OrdinalIgnoreCase)) return false;
            Directory.Delete(path, recursive: true);
            return true;
        }
    }

    [Fact]
    public void A_bin_that_declines_leaves_the_item_and_says_nothing_was_deleted_permanently()
    {
        using var rig = new Rig();
        var cache = rig.Cache("big");

        var outcome = rig.Executor(binAccepts: false).Apply(RecyclePlan(cache), Policy.Default, confirmedByPerson: true);

        var step = Assert.Single(outcome.Steps);
        Assert.Equal(StepStatus.Failed, step.Status);
        Assert.Contains("Nothing was permanently deleted", step.Detail);
        Assert.True(Directory.Exists(cache));
    }

    [Fact]
    public void One_failure_does_not_stop_the_rest()
    {
        using var rig = new Rig();
        var stuck = rig.Cache("stuck");
        var fine = rig.Cache("fine");

        var executor = new Executor(new UndoWindow(rig.UndoRoot, new SelectiveBin("stuck")), (_, _) => Allowed,
            rig.Audit, new SelectiveBin("stuck"));
        var outcome = executor.Apply(RecyclePlan(stuck, fine), Policy.Default, confirmedByPerson: true);

        Assert.Equal([StepStatus.Failed, StepStatus.Done], outcome.Steps.Select(s => s.Status));
        Assert.True(Directory.Exists(stuck));
        Assert.False(Directory.Exists(fine));
    }

    [Fact]
    public void A_vanished_folder_is_skipped_not_fatal()
    {
        using var rig = new Rig();
        var outcome = rig.Executor().Apply(RecyclePlan(Path.Combine(rig.Sandbox.Root, "gone")), Policy.Default, confirmedByPerson: true);

        Assert.True(outcome.Applied);
        Assert.Equal(StepStatus.Skipped, Assert.Single(outcome.Steps).Status);
    }

    [Fact]
    public void An_empty_plan_changes_nothing()
    {
        using var rig = new Rig();
        var outcome = rig.Executor().Apply(RecyclePlan(), Policy.Default, confirmedByPerson: true);

        Assert.True(outcome.Applied);
        Assert.Empty(outcome.Steps);
    }

    [Fact]
    public void The_real_safety_rules_stop_a_dangerous_path_at_apply_time()
    {
        using var rig = new Rig();
        var git = rig.Sandbox.CreateDirectory(Path.Combine("project", ".git"));
        var npm = DevStorage.Core.Locations.KnownLocations.All.Single(l => l.Id == "npm-cache");

        var executor = new Executor(new UndoWindow(rig.UndoRoot, new FakeRecycler(true)),
            (_, path) => CleanupSafety.Evaluate(npm, path), rig.Audit, new FakeRecycler(true));
        var outcome = executor.Apply(RecyclePlan(git), Policy.Default, confirmedByPerson: true);

        Assert.Equal(StepStatus.Skipped, Assert.Single(outcome.Steps).Status);
        Assert.True(Directory.Exists(git));
    }

    private sealed class ThrowingBin(string throwsFor) : IRecycler
    {
        public bool TryRecycle(string path)
        {
            if (path.EndsWith(throwsFor, StringComparison.OrdinalIgnoreCase))
                throw new UnauthorizedAccessException("simulated");
            Directory.Delete(path, recursive: true);
            return true;
        }
    }

    [Fact]
    public void An_exception_in_one_step_is_recorded_and_the_run_continues()
    {
        using var rig = new Rig();
        var bad = rig.Cache("bad");
        var good = rig.Cache("good");

        var executor = new Executor(new UndoWindow(rig.UndoRoot, new FakeRecycler(true)), (_, _) => Allowed,
            rig.Audit, new ThrowingBin("bad"));
        var outcome = executor.Apply(RecyclePlan(bad, good), Policy.Default, confirmedByPerson: true);

        Assert.True(outcome.Applied);
        Assert.Equal([StepStatus.Failed, StepStatus.Done], outcome.Steps.Select(s => s.Status));
        Assert.Contains(outcome.RunId!, File.ReadAllText(rig.Audit));   // the audit record survived
    }

    // ---- unattended autopilot (tray) ------------------------------------------

    private Executor FakeCompressExecutor(Rig rig, List<string> compressed) => new(
        new UndoWindow(rig.UndoRoot, new FakeRecycler(true)), (_, _) => Allowed, rig.Audit, new FakeRecycler(true),
        compressor: p => { compressed.Add(p); return new(true, 100, 50, null); });

    [Fact]
    public void The_unattended_autopilot_is_off_unless_the_policy_turns_it_on()
    {
        using var rig = new Rig();
        var compressed = new List<string>();
        var items = new[] { Cold("sdk", rig.Cache("sdk"), 10_000) };

        var noFloor = Autopilot.RunUnattended(1, new Policy { AllowUnattendedReversible = true }, items, _ => 0.5,
            FakeCompressExecutor(rig, compressed), rig.UndoRoot);
        var noPermission = Autopilot.RunUnattended(1, new Policy { AutopilotFloorBytes = 50_000 }, items, _ => 0.5,
            FakeCompressExecutor(rig, compressed), rig.UndoRoot);

        Assert.Null(noFloor.Outcome);
        Assert.Null(noPermission.Outcome);
        Assert.Empty(compressed);
    }

    [WindowsFact(CompressionOnlyOnWindows)]
    public void Below_the_floor_with_permission_it_compresses_and_nothing_else()
    {
        using var rig = new Rig();
        var compressed = new List<string>();
        var sdk = rig.Cache("sdk");
        var npm = rig.Cache("npm");
        var items = new[] { Cold("sdk", sdk, 10_000), Item("npm", npm, 40_000) };
        var policy = new Policy { AllowUnattendedReversible = true, AutopilotFloorBytes = 50_000 };

        var run = Autopilot.RunUnattended(20_000, policy, items, _ => 0.5, FakeCompressExecutor(rig, compressed), rig.UndoRoot);

        Assert.True(run.Outcome!.Applied);
        Assert.Equal([sdk], compressed);
        Assert.True(Directory.Exists(npm));      // removal is never unattended here
    }

    [Fact]
    public void Above_the_floor_it_does_nothing()
    {
        using var rig = new Rig();
        var compressed = new List<string>();
        var policy = new Policy { AllowUnattendedReversible = true, AutopilotFloorBytes = 50_000 };

        var run = Autopilot.RunUnattended(90_000, policy, [Cold("sdk", rig.Cache("sdk"), 10_000)], _ => 0.5,
            FakeCompressExecutor(rig, compressed), rig.UndoRoot);

        Assert.Null(run.Outcome);
        Assert.Empty(compressed);
    }

    [Fact]
    public void The_policy_reads_the_autopilot_floor()
    {
        using var rig = new Rig();
        var path = Path.Combine(rig.Sandbox.Root, "policy.json");
        File.WriteAllText(path, """{"allowUnattendedReversible": true, "autopilotFloorBytes": 1000}""");

        Assert.Equal(1000, PlanStore.LoadPolicy(path).AutopilotFloorBytes);
    }
}
