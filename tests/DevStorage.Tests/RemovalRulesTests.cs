using DevStorage.Core.Cleanup;
using DevStorage.Core.Engine;
using Xunit;

namespace DevStorage.Tests;

/// <summary>
/// Every removal that is not a scanned location goes through the engine and is checked by these
/// rules at the moment it runs. A plan cannot widen them: the folders they apply to are held by
/// the rules, not by the plan.
/// </summary>
public sealed class RemovalRulesTests
{
    private static readonly DateTime Now = DateTime.UtcNow;

    private static string Aged(SandboxDirectory s, string relative, TimeSpan age)
    {
        var path = s.CreateFile(relative, 10);
        File.SetCreationTimeUtc(path, Now - age);
        File.SetLastWriteTimeUtc(path, Now - age);
        return path;
    }

    private static RemovalRules Rules(SandboxDirectory s) => new()
    {
        JunkRoots = new WindowsJunk.Roots(Path.Combine(s.Root, "Temp"), Path.Combine(s.Root, "WER"), Path.Combine(s.Root, "Dumps")),
        LeftoverRoots = [Path.Combine(s.Root, "AppData")],
        TidyProtectedRoots = []
    };

    [Fact]
    public void A_step_called_junk_for_a_file_outside_the_junk_folders_is_refused()
    {
        using var s = new SandboxDirectory();
        var thesis = Aged(s, @"Documents\thesis.docx", TimeSpan.FromDays(400));
        var oldTemp = Aged(s, @"Temp\old.tmp", TimeSpan.FromDays(30));
        var newTemp = Aged(s, @"Temp\new.tmp", TimeSpan.FromHours(2));
        var rules = Rules(s);

        Assert.False(rules.Check(Removals.JunkFile(new JunkFile(JunkKind.TemporaryFile, thesis, 10, Now)), Now)!.CanDelete);
        Assert.True(rules.Check(Removals.JunkFile(new JunkFile(JunkKind.TemporaryFile, oldTemp, 10, Now)), Now)!.CanDelete);
        Assert.False(rules.Check(Removals.JunkFile(new JunkFile(JunkKind.TemporaryFile, newTemp, 10, Now)), Now)!.CanDelete);
    }

    [Fact]
    public void An_app_leftover_must_be_an_apps_own_folder_inside_AppData()
    {
        using var s = new SandboxDirectory();
        Directory.CreateDirectory(Path.Combine(s.Root, @"AppData\OldEditor"));
        Directory.CreateDirectory(Path.Combine(s.Root, @"AppData\Microsoft"));
        Directory.CreateDirectory(Path.Combine(s.Root, @"Documents\OldEditor"));
        var rules = Rules(s);

        Assert.True(rules.Check(Removals.AppLeftoverAt(Path.Combine(s.Root, @"AppData\OldEditor"), 0, "OldEditor"), Now)!.CanDelete);
        Assert.False(rules.Check(Removals.AppLeftoverAt(Path.Combine(s.Root, @"AppData\Microsoft"), 0, "x"), Now)!.CanDelete);   // shared name
        Assert.False(rules.Check(Removals.AppLeftoverAt(Path.Combine(s.Root, "AppData"), 0, "x"), Now)!.CanDelete);              // AppData itself
        Assert.False(rules.Check(Removals.AppLeftoverAt(Path.Combine(s.Root, @"Documents\OldEditor"), 0, "x"), Now)!.CanDelete);  // outside
    }

    [Fact]
    public void An_empty_folder_must_still_be_empty_and_never_a_Windows_place()
    {
        using var s = new SandboxDirectory();
        var empty = Path.Combine(s.Root, "old-empty");
        Directory.CreateDirectory(empty);
        var gained = Path.Combine(s.Root, "gained");
        s.CreateFile(@"gained\note.txt", 5);

        Assert.True(Rules(s).Check(Removals.EmptyFolderAt(empty), Now)!.CanDelete);
        Assert.False(Rules(s).Check(Removals.EmptyFolderAt(gained), Now)!.CanDelete);

        var users = Path.GetDirectoryName(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile))!;
        Assert.False(RemovalRules.Default.Check(Removals.EmptyFolderAt(Path.Combine(users, "Default", "Desktop")), Now)!.CanDelete);
    }

    [Fact]
    public void Scanned_locations_are_not_judged_here()
    {
        var step = new PlanStep { ItemId = "npm-cache", Name = "npm", Path = @"C:\x", Bytes = 1, Action = ActionKind.Recycle, Reason = "-" };
        Assert.Null(RemovalRules.Default.Check(step, Now));
    }

    [Fact]
    public void An_empty_folder_inside_program_or_app_data_folders_is_refused_by_the_engine()
    {
        // Real protected places, checked without touching them: the rule refuses before looking inside.
        var rules = new RemovalRules();
        foreach (var root in DevStorage.Core.Analysis.Leftovers.DefaultProtectedRoots())
            Assert.False(rules.Check(Removals.EmptyFolderAt(Path.Combine(root, "SparewiseTestNoSuchFolder")), Now)!.CanDelete);
    }

    [Fact]
    public void A_moved_folder_original_goes_only_when_the_copy_matches_file_by_file()
    {
        using var s = new SandboxDirectory();
        s.CreateFile(@"from\a.bin", 100);
        s.CreateFile(@"from\sub\b.bin", 200);
        s.CreateFile(@"to\a.bin", 100);
        s.CreateFile(@"to\other.bin", 400);   // same count and more bytes, but b.bin is missing
        var source = Path.Combine(s.Root, "from");
        var copy = Path.Combine(s.Root, "to");
        var rules = new RemovalRules();

        Assert.False(rules.Check(Removals.MovedOriginalAt(source, copy, 300), Now)!.CanDelete);

        s.CreateFile(@"to\sub\b.bin", 199);    // present, wrong size
        Assert.False(rules.Check(Removals.MovedOriginalAt(source, copy, 300), Now)!.CanDelete);

        File.WriteAllBytes(Path.Combine(copy, "sub", "b.bin"), new byte[200]);
        foreach (var f in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))   // copies keep the originals' times
            File.SetLastWriteTimeUtc(Path.Combine(copy, Path.GetRelativePath(source, f)), File.GetLastWriteTimeUtc(f));
        Assert.True(rules.Check(Removals.MovedOriginalAt(source, copy, 300), Now)!.CanDelete);

        File.SetLastWriteTimeUtc(Path.Combine(source, "a.bin"), DateTime.UtcNow.AddMinutes(5));  // edited after copying, same size
        Assert.False(rules.Check(Removals.MovedOriginalAt(source, copy, 300), Now)!.CanDelete);
    }
}