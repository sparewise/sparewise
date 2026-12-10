using DevStorage.Core.Engine;
using DevStorage.Core.Cleanup;

namespace DevStorage.Tests;

/// <summary>Generated temp, report and dump folders; never this PC's own.</summary>
public sealed class WindowsJunkTests
{
    private static readonly DateTime Now = DateTime.UtcNow;

    private static string Aged(SandboxDirectory s, string relative, int bytes, TimeSpan age)
    {
        var path = s.CreateFile(relative, bytes);
        File.SetCreationTimeUtc(path, Now - age);
        File.SetLastWriteTimeUtc(path, Now - age);
        return path;
    }

    [Fact]
    public void A_file_unpacked_today_with_an_old_date_is_not_junk()
    {
        // Installers and archive tools keep a file's original write time when they unpack it into Temp.
        using var s = new SandboxDirectory();
        var unpacked = s.CreateFile(@"Temp\setup-123\payload.dll", 100);    // arrives now
        File.SetLastWriteTimeUtc(unpacked, Now - TimeSpan.FromDays(900));   // but says 2023

        Assert.Empty(WindowsJunk.Find(Now, Roots(s)));
        var check = new RemovalRules { JunkRoots = Roots(s) }.Check(Removals.JunkFile(new JunkFile(JunkKind.TemporaryFile, unpacked, 100, Now)), Now);
        Assert.False(check!.CanDelete);
    }

    private static WindowsJunk.Roots Roots(SandboxDirectory s) =>
        new(Path.Combine(s.Root, "Temp"), Path.Combine(s.Root, "WER"), Path.Combine(s.Root, "CrashDumps"));

    /// <summary>Deletes for real (generated files) and can refuse one, like a file in use.</summary>
    private sealed class FakeBin(string? inUse = null) : IRecycler
    {
        public bool TryRecycle(string path)
        {
            if (path == inUse) return false;
            File.Delete(path);
            return true;
        }
    }

    [Fact]
    public void Only_old_temp_files_and_day_old_reports_and_dumps_are_junk()
    {
        using var s = new SandboxDirectory();
        Aged(s, @"Temp\old-setup\a.tmp", 100, TimeSpan.FromDays(30));
        Aged(s, @"Temp\fresh.log", 100, TimeSpan.FromHours(3));
        Aged(s, @"WER\ReportArchive\r1\Report.wer", 50, TimeSpan.FromDays(2));
        Aged(s, @"WER\ReportQueue\new\Report.wer", 50, TimeSpan.FromHours(1));
        Aged(s, @"CrashDumps\app.exe.1234.dmp", 900, TimeSpan.FromDays(5));

        var junk = WindowsJunk.Find(Now, Roots(s));

        Assert.Equal(3, junk.Count);
        Assert.Contains(junk, j => j.Kind == JunkKind.TemporaryFile && j.Path.EndsWith("a.tmp"));
        Assert.Contains(junk, j => j.Kind == JunkKind.ErrorReport && j.Path.Contains("r1"));
        Assert.Contains(junk, j => j.Kind == JunkKind.CrashDump && j.Bytes == 900);
    }

    /// <summary>Takes files and folders like the real bin (deletes generated ones), and records each item.</summary>
    private sealed class FolderBin : IRecycler
    {
        public List<string> Items { get; } = [];
        public bool TryRecycle(string path)
        {
            try { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); else File.Delete(path); }
            catch (IOException) { return false; }   // open: the real bin refuses it too
            Items.Add(path);
            return true;
        }
    }

    [Fact]
    public void A_junk_clean_is_one_Recycle_Bin_item_and_an_open_file_stays()
    {
        using var s = new SandboxDirectory();
        var a = Aged(s, @"Temp\a.tmp", 100, TimeSpan.FromDays(30));
        var b = Aged(s, @"Temp\setup\b.log", 100, TimeSpan.FromDays(30));
        var c = Aged(s, @"Temp\setup\c.tmp", 100, TimeSpan.FromDays(30));
        var open = Aged(s, @"Temp\open.tmp", 100, TimeSpan.FromDays(30));
        var junk = WindowsJunk.Find(Now, Roots(s));
        var bin = new FolderBin();
        var executor = new Executor(new UndoWindow(Path.Combine(s.Root, "undo")), (_, _) => new CleanupVerdict { Eligibility = CleanupEligibility.Refused, Reason = "-" },
            Path.Combine(s.Root, "audit.jsonl"), bin, rules: new RemovalRules { JunkRoots = Roots(s) });

        ApplyOutcome outcome;
        using (new FileStream(open, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            outcome = executor.Apply(Removals.Plan(junk.Select(Removals.JunkFile)), Policy.Default, confirmedByPerson: true, nowUtc: Now);

        Assert.Contains("Sparewise cleaned", Path.GetFileName(Assert.Single(bin.Items)));   // one item, not three
        Assert.Equal(3, outcome.Steps.Count(o => o.Status == StepStatus.Done));
        Assert.Equal(300, outcome.RemovedBytes);
        Assert.False(File.Exists(a) || File.Exists(b) || File.Exists(c));
        Assert.True(File.Exists(open));
    }

    [Fact]
    public void Cleaning_leaves_files_in_use_and_files_that_changed_since_they_were_found()
    {
        using var s = new SandboxDirectory();
        var a = Aged(s, @"Temp\a.tmp", 100, TimeSpan.FromDays(30));
        var busy = Aged(s, @"Temp\busy.tmp", 200, TimeSpan.FromDays(30));
        var changed = Aged(s, @"Temp\changed.tmp", 300, TimeSpan.FromDays(30));
        var junk = WindowsJunk.Find(Now, Roots(s));

        File.SetLastWriteTimeUtc(changed, Now);   // written to after it was found
        // Through the engine, as the window and agents do: each file checked again by the junk rule.
        var executor = new Executor(new UndoWindow(Path.Combine(s.Root, "undo")), (_, _) => new CleanupVerdict { Eligibility = CleanupEligibility.Refused, Reason = "-" },
            Path.Combine(s.Root, "audit.jsonl"), new FakeBin(inUse: busy), rules: new RemovalRules { JunkRoots = Roots(s) });
        var outcome = executor.Apply(Removals.Plan(junk.Select(Removals.JunkFile)), Policy.Default, confirmedByPerson: true, nowUtc: Now);

        Assert.Equal(1, outcome.Steps.Count(o => o.Status == StepStatus.Done));
        Assert.Equal(100, outcome.RemovedBytes);
        Assert.Contains(outcome.Steps, o => o.Step.Path == changed && o.Status == StepStatus.Skipped);
        Assert.Contains(outcome.Steps, o => o.Step.Path == busy && o.LeftInUse == 1);
        Assert.True(File.Exists(Path.Combine(s.Root, "audit.jsonl")));   // recorded like every other change
        Assert.False(File.Exists(a));
        Assert.True(File.Exists(busy));
        Assert.True(File.Exists(changed));
    }
}
