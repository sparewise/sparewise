using System.Diagnostics;
using DevStorage.Core.Budgets;

namespace DevStorage.Tests;

/// <summary>
/// Gradle's cache retention setting. Every Gradle home here is a sandbox folder;
/// the real ~/.gradle is never read or written.
/// </summary>
public class GradleRetentionTests
{
    private static string Home(SandboxDirectory s) => s.CreateDirectory("gradle-home");

    [Fact]
    public void Without_a_gradle_home_nothing_is_set_or_written()
    {
        using var s = new SandboxDirectory();
        var missing = Path.Combine(s.Root, "never-used");

        Assert.Equal(GradleRetentionState.NoGradle, GradleRetention.Read(missing).State);
        Assert.NotNull(GradleRetention.Apply(missing, 14, 5));
        Assert.False(Directory.Exists(missing));
    }

    [Fact]
    public void A_fresh_home_reports_gradles_own_defaults()
    {
        using var s = new SandboxDirectory();

        var status = GradleRetention.Read(Home(s));

        Assert.Equal(GradleRetentionState.Defaults, status.State);
        Assert.Equal(30, status.DownloadedDays);
        Assert.Equal(7, status.CreatedDays);
    }

    [Fact]
    public void Applying_writes_one_marked_script_that_reads_back()
    {
        using var s = new SandboxDirectory();
        var home = Home(s);

        Assert.Null(GradleRetention.Apply(home, 14, 5));

        var status = GradleRetention.Read(home);
        Assert.Equal(GradleRetentionState.SetHere, status.State);
        Assert.Equal(14, status.DownloadedDays);
        Assert.Equal(5, status.CreatedDays);

        var files = Directory.GetFiles(Path.Combine(home, "init.d"));
        var script = Assert.Single(files);
        Assert.Equal(GradleRetention.FileName, Path.GetFileName(script));
        Assert.StartsWith(GradleRetention.Marker, File.ReadAllText(script));
    }

    [Fact]
    public void The_script_guards_older_gradle_and_sets_both_values()
    {
        var script = GradleRetention.Script(21, 3);

        Assert.Contains("GradleVersion.current() >= GradleVersion.version(\"8.0\")", script);
        Assert.Contains("downloadedResources.removeUnusedEntriesAfterDays = 21", script);
        Assert.Contains("createdResources.removeUnusedEntriesAfterDays = 3", script);
    }

    [Fact]
    public void Applying_again_replaces_the_values()
    {
        using var s = new SandboxDirectory();
        var home = Home(s);

        GradleRetention.Apply(home, 14, 5);
        GradleRetention.Apply(home, 60, 10);

        var status = GradleRetention.Read(home);
        Assert.Equal((60, 10), (status.DownloadedDays!.Value, status.CreatedDays!.Value));
    }

    [Theory]
    [InlineData(0, 7)]
    [InlineData(30, 0)]
    [InlineData(366, 7)]
    public void Days_outside_the_range_are_refused(int downloaded, int created)
    {
        using var s = new SandboxDirectory();
        var home = Home(s);

        Assert.NotNull(GradleRetention.Apply(home, downloaded, created));
        Assert.False(Directory.Exists(Path.Combine(home, "init.d")));
    }

    [Fact]
    public void A_setting_already_made_in_another_script_is_left_alone()
    {
        using var s = new SandboxDirectory();
        var home = Home(s);
        var theirs = s.CreateFile(Path.Combine("gradle-home", "init.d", "mine.init.gradle.kts"), 0);
        File.WriteAllText(theirs, "beforeSettings { caches { downloadedResources.setRemoveUnusedEntriesAfterDays(90) } }");

        var status = GradleRetention.Read(home);
        var error = GradleRetention.Apply(home, 14, 5);

        Assert.Equal(GradleRetentionState.SetElsewhere, status.State);
        Assert.Equal(theirs, status.OtherScript);
        Assert.Contains("left as it is", error);
        Assert.False(File.Exists(Path.Combine(home, "init.d", GradleRetention.FileName)));
    }

    [Fact]
    public void Reset_removes_only_this_tools_script()
    {
        using var s = new SandboxDirectory();
        var home = Home(s);
        var other = s.CreateFile(Path.Combine("gradle-home", "init.d", "other.init.gradle"), 0);
        File.WriteAllText(other, "println 'hello'");
        GradleRetention.Apply(home, 14, 5);

        Assert.Null(GradleRetention.Reset(home));

        Assert.Equal(GradleRetentionState.Defaults, GradleRetention.Read(home).State);
        Assert.True(File.Exists(other));
    }

    [Fact]
    public void A_file_with_the_same_name_not_written_here_is_never_removed()
    {
        using var s = new SandboxDirectory();
        var home = Home(s);
        var lookalike = s.CreateFile(Path.Combine("gradle-home", "init.d", GradleRetention.FileName), 0);
        File.WriteAllText(lookalike, "println 'someone else wrote this'");

        Assert.NotNull(GradleRetention.Reset(home));
        Assert.True(File.Exists(lookalike));
    }

    [Fact]
    public void Reset_with_nothing_set_is_fine()
    {
        using var s = new SandboxDirectory();

        Assert.Null(GradleRetention.Reset(Home(s)));
    }

    /// <summary>
    /// Opt-in (DEVSTORAGE_REAL_GRADLE=1, with gradle on PATH): runs real Gradle
    /// with a sandbox Gradle home and a sandbox project, and reads back the
    /// retention Gradle actually applied. The probe reads a Gradle-internal value,
    /// which is fine for a test and is never used by the tool itself.
    /// </summary>
    [RealGradleFact]
    public void Real_gradle_applies_the_written_retention()
    {
        using var s = new SandboxDirectory();
        var home = Home(s);
        var project = s.CreateDirectory("project");
        File.WriteAllText(Path.Combine(project, "settings.gradle"), """
            rootProject.name = 'probe'
            def days = { p -> Math.round((System.currentTimeMillis() - p.getEntryRetentionTimestampSupplier().get()) / 86400000.0) }
            println "downloaded=" + days(settings.caches.downloadedResources)
            println "created=" + days(settings.caches.createdResources)
            """);

        Assert.Contains("downloaded=30", RunGradle(project, home));

        Assert.Null(GradleRetention.Apply(home, 14, 5));
        var output = RunGradle(project, home);
        Assert.Contains("downloaded=14", output);
        Assert.Contains("created=5", output);

        Assert.Null(GradleRetention.Reset(home));
        Assert.Contains("downloaded=30", RunGradle(project, home));
    }

    private static string RunGradle(string project, string home)
    {
        var start = new ProcessStartInfo(OperatingSystem.IsWindows() ? "gradle.bat" : "gradle", "--offline -q help")
        {
            WorkingDirectory = project,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        start.Environment["GRADLE_USER_HOME"] = home;

        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
        process.WaitForExit(300_000);
        return output;
    }

    private sealed class RealGradleFactAttribute : FactAttribute
    {
        public RealGradleFactAttribute()
        {
            if (Environment.GetEnvironmentVariable("DEVSTORAGE_REAL_GRADLE") != "1")
                Skip = "Runs real Gradle; set DEVSTORAGE_REAL_GRADLE=1 with gradle on PATH.";
        }
    }
}
