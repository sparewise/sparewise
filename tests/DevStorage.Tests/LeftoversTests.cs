using DevStorage.Core.Analysis;

namespace DevStorage.Tests;

public sealed class LeftoversTests
{
    private static readonly DateTime Now = DateTime.UtcNow;

    private static void Age(string path, TimeSpan age) => File.SetLastWriteTimeUtc(path, Now - age);

    private static IReadOnlyList<TidyItem> Find(SandboxDirectory s, params string[] protectedRoots) =>
        Leftovers.Find(s.Root, Now, protectedRoots.Select(p => Path.Combine(s.Root, p)).ToList());

    [Fact]
    public void A_nest_of_empty_folders_is_one_finding_and_a_folder_with_a_file_is_never_empty()
    {
        using var s = new SandboxDirectory();
        Directory.CreateDirectory(Path.Combine(s.Root, "old", "a", "b"));
        Directory.CreateDirectory(Path.Combine(s.Root, "old", "c"));
        s.CreateFile(Path.Combine("kept", "deep", "note.txt"), 10);
        Directory.CreateDirectory(Path.Combine(s.Root, "kept", "empty"));

        var empties = Find(s).Where(l => l.Kind == LeftoverKind.EmptyFolder).Select(l => Path.GetRelativePath(s.Root, l.Path)).Order().ToList();

        Assert.Equal(["kept" + Path.DirectorySeparatorChar + "empty", "old"], empties);
    }

    [Fact]
    public void Old_unfinished_downloads_lock_files_and_temp_files_are_found_and_fresh_ones_are_not()
    {
        using var s = new SandboxDirectory();
        Age(s.CreateFile("movie.mp4.crdownload", 500), TimeSpan.FromDays(10));
        Age(s.CreateFile("today.crdownload", 500), TimeSpan.FromHours(1));
        Age(s.CreateFile("~$report.docx", 162), TimeSpan.FromDays(3));
        Age(s.CreateFile("~$open-now.docx", 162), TimeSpan.FromMinutes(5));
        Age(s.CreateFile("setup.tmp", 50), TimeSpan.FromDays(30));
        Age(s.CreateFile("busy.tmp", 50), TimeSpan.FromHours(2));

        var found = Find(s).ToDictionary(l => Path.GetFileName(l.Path), l => l.Kind);

        Assert.Equal(LeftoverKind.UnfinishedDownload, found["movie.mp4.crdownload"]);
        Assert.Equal(LeftoverKind.OfficeLockFile, found["~$report.docx"]);
        Assert.Equal(LeftoverKind.OldTemporaryFile, found["setup.tmp"]);
        Assert.DoesNotContain("today.crdownload", found.Keys);
        Assert.DoesNotContain("~$open-now.docx", found.Keys);
        Assert.DoesNotContain("busy.tmp", found.Keys);
    }

    [Fact]
    public void Empty_marker_files_and_repository_internals_and_protected_places_are_left_alone()
    {
        using var s = new SandboxDirectory();
        s.CreateFile(Path.Combine("pkg", "__init__.py"), 0);
        s.CreateFile(Path.Combine("logs", ".gitkeep"), 0);
        s.CreateFile("zero.txt", 0);
        Directory.CreateDirectory(Path.Combine(s.Root, "repo", ".git", "refs", "tags"));
        Directory.CreateDirectory(Path.Combine(s.Root, "Program Files", "Tool", "plugins"));

        var found = Find(s, "Program Files");

        Assert.Single(found, l => l.Kind == LeftoverKind.EmptyFile && l.Path.EndsWith("zero.txt"));
        Assert.DoesNotContain(found, l => l.Path.Contains("__init__") || l.Path.Contains(".gitkeep"));
        Assert.DoesNotContain(found, l => l.Path.Contains(".git" + Path.DirectorySeparatorChar) || l.Path.Contains("Program Files"));
        // "repo" holds .git, so it is not empty either.
        Assert.DoesNotContain(found, l => l.Path.EndsWith("repo"));
        Assert.Empty(Leftovers.Find(Path.Combine(s.Root, "Program Files"), Now, [Path.Combine(s.Root, "Program Files")]));
    }

    [Fact]
    public void Emptiness_is_checked_again_before_removal()
    {
        using var s = new SandboxDirectory();
        var folder = Path.Combine(s.Root, "was-empty");
        Directory.CreateDirectory(Path.Combine(folder, "inner"));
        Assert.True(Leftovers.IsStillEmpty(folder));

        s.CreateFile(Path.Combine("was-empty", "inner", "new.txt"), 1);
        Assert.False(Leftovers.IsStillEmpty(folder));
        Assert.False(Leftovers.IsStillEmpty(Path.Combine(s.Root, "missing")));
    }

    [Theory]
    // Found on a clean PC: mapping C: offered C:\Users\Default\Desktop, the template for new accounts.
    [InlineData(@"Default\Desktop")]
    [InlineData(@"Default\AppData\Roaming\Microsoft\Spelling")]
    [InlineData(@"Public\Documents")]
    [InlineData(@"All Users")]
    [InlineData(@"someone\AppData\Local\Microsoft\Windows\INetCache")]
    public void Windows_places_in_any_account_are_never_tidied(string underUsers)
    {
        var users = Path.GetDirectoryName(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile))!;
        Assert.True(Leftovers.IsWindowsPlace(Path.Combine(users, underUsers)));
    }

    [Fact]
    public void A_profiles_own_folders_are_looked_inside_but_never_listed()
    {
        var users = Path.GetDirectoryName(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile))!;
        Assert.True(Leftovers.IsProfileFolder(Path.Combine(users, "someone", "Downloads")));
        Assert.True(Leftovers.IsProfileFolder(Path.Combine(users, "someone")));
        Assert.False(Leftovers.IsWindowsPlace(Path.Combine(users, "someone", "Downloads", "old-empty")));
        Assert.False(Leftovers.IsProfileFolder(Path.Combine(users, "someone", "Downloads", "old-empty")));
        Assert.True(Leftovers.IsWindowsPlace(Path.Combine(Path.GetPathRoot(users)!, "PerfLogs")));
        Assert.False(Leftovers.IsWindowsPlace(Path.Combine(Path.GetPathRoot(users)!, "Projects", "empty")));
    }
}
