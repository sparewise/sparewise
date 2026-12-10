using DevStorage.Core.Cleanup;
using DevStorage.Core.Models;

namespace DevStorage.Tests;

/// <summary>
/// Almost every test here asserts a refusal. Every other bug in this project
/// produced a wrong number; a bug here destroys work, so the default for
/// anything unrecognised has to be no.
/// </summary>
public sealed class CleanupSafetyTests
{
    private static string Profile => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    private static ArtifactLocation Location(bool regenerates, string name = "npm cache") =>
        new("npm-cache", name, ArtifactCategory.PackageCache, @"%LocalAppData%\npm-cache",
            CleanupCommand: null, RegeneratesAutomatically: regenerates);

    private static ProjectArtifact Artifact(string path) => new()
    {
        ProjectPath = Path.GetDirectoryName(path)!,
        ArtifactPath = path,
        ArtifactKind = Path.GetFileName(path),
        SizeBytes = 1000
    };

    // ---- what may be removed ------------------------------------------------

    [Fact]
    public void A_cache_that_rebuilds_is_eligible()
    {
        var verdict = CleanupSafety.Evaluate(
            Location(regenerates: true),
            Path.Combine(Profile, "AppData", "Local", "npm-cache"));

        Assert.True(verdict.CanDelete);
    }

    [WindowsFact]
    public void Node_modules_is_eligible_even_outside_the_profile()
    {
        // Projects live on other drives. They are allowed only through the
        // artifact rules, which require a recognised rebuildable name.
        var verdict = CleanupSafety.Evaluate(Artifact(@"D:\work\myapp\node_modules"));

        Assert.True(verdict.CanDelete);
    }

    // ---- what is not offered ------------------------------------------------

    [Fact]
    public void A_location_that_does_not_rebuild_is_never_offered()
    {
        // Model weights, virtual disks, installed toolchains.
        var verdict = CleanupSafety.Evaluate(
            Location(regenerates: false, "Ollama models"),
            Path.Combine(Profile, ".ollama", "models"));

        Assert.False(verdict.CanDelete);
        Assert.Equal(CleanupEligibility.NotOffered, verdict.Eligibility);
    }

    [WindowsFact]
    public void An_unrecognised_project_directory_is_not_offered()
    {
        Assert.False(CleanupSafety.Evaluate(Artifact(@"D:\work\myapp\important-data")).CanDelete);
    }

    // ---- outright refusals --------------------------------------------------

    [WindowsTheory]
    [InlineData(@"D:\work\myapp\.git")]
    [InlineData(@"D:\work\myapp\src")]
    [InlineData(@"C:\Windows\System32")]
    [InlineData(@"C:\Program Files\dotnet")]
    public void Never_touched_directories_are_refused(string path)
    {
        Assert.Equal(CleanupEligibility.Refused, CleanupSafety.Evaluate(Artifact(path)).Eligibility);
    }

    [WindowsFact]
    public void A_git_repository_is_refused_even_named_as_an_artifact()
    {
        // The name is attacker-controlled in effect: it comes from the disk.
        var disguised = Artifact(@"D:\work\myapp\.git") with { ArtifactKind = "node_modules" };

        Assert.False(CleanupSafety.Evaluate(disguised).CanDelete);
    }

    [WindowsTheory]
    [InlineData(@"C:\")]
    [InlineData(@"C:\Users")]
    [InlineData(@"D:\node_modules")]
    public void Paths_close_to_a_drive_root_are_refused(string path)
    {
        Assert.Equal(CleanupEligibility.Refused, CleanupSafety.Evaluate(Artifact(path)).Eligibility);
    }

    [WindowsFact]
    public void A_path_containing_traversal_is_refused_rather_than_normalised()
    {
        // Normalising and continuing would mean the path that was checked is not
        // the path that gets deleted.
        var verdict = CleanupSafety.Evaluate(Artifact(@"D:\work\myapp\..\..\node_modules"));

        Assert.Equal(CleanupEligibility.Refused, verdict.Eligibility);
    }

    [WindowsFact]
    public void A_cache_path_outside_the_user_profile_is_refused()
    {
        var verdict = CleanupSafety.Evaluate(
            Location(regenerates: true), @"D:\someone-elses\npm-cache");

        Assert.Equal(CleanupEligibility.Refused, verdict.Eligibility);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void An_empty_path_is_refused(string path)
    {
        Assert.Equal(CleanupEligibility.Refused, CleanupSafety.Evaluate(Artifact(path)).Eligibility);
    }

    // ---- the same rules on macOS and Linux -------------------------------

    [UnixFact]
    public void A_cache_directly_in_the_home_folder_is_eligible()
    {
        // ~/.npm is three segments deep, where C:\Users\x\.npm is four.
        var verdict = CleanupSafety.Evaluate(Location(regenerates: true), Path.Combine(Profile, ".npm"));

        Assert.True(verdict.CanDelete, verdict.Reason);
    }

    [UnixFact]
    public void Node_modules_outside_the_home_folder_is_eligible()
    {
        Assert.True(CleanupSafety.Evaluate(Artifact("/srv/work/myapp/node_modules")).CanDelete);
    }

    [UnixTheory]
    [InlineData("/usr/lib/node_modules")]
    [InlineData("/usr/local/lib/node_modules")]
    [InlineData("/opt/homebrew/lib/node_modules")]
    [InlineData("/nix/store/abc-node/node_modules")]
    [InlineData("/srv/work/myapp/.git")]
    [InlineData("/srv/work/myapp/src")]
    public void Unix_system_and_source_directories_are_refused(string path)
    {
        Assert.Equal(CleanupEligibility.Refused, CleanupSafety.Evaluate(Artifact(path)).Eligibility);
    }

    [UnixTheory]
    [InlineData("/")]
    [InlineData("/home")]
    [InlineData("/node_modules")]
    [InlineData("/srv/node_modules")]
    public void Unix_paths_close_to_the_root_are_refused(string path)
    {
        Assert.Equal(CleanupEligibility.Refused, CleanupSafety.Evaluate(Artifact(path)).Eligibility);
    }

    [UnixFact]
    public void A_unix_path_containing_traversal_is_refused()
    {
        Assert.Equal(CleanupEligibility.Refused,
            CleanupSafety.Evaluate(Artifact("/srv/work/myapp/../../node_modules")).Eligibility);
    }

    [UnixFact]
    public void A_unix_cache_path_outside_the_home_folder_is_refused()
    {
        Assert.Equal(CleanupEligibility.Refused,
            CleanupSafety.Evaluate(Location(regenerates: true), "/srv/someone-elses/npm-cache").Eligibility);
    }

    [Fact]
    public void Every_ai_model_location_in_the_real_table_is_unoffered()
    {
        // The guarantee that matters most: nothing in the shipped table that
        // holds model weights can ever reach the delete path.
        foreach (var location in EveryTable.Rows
                     .Where(l => l.Category == ArtifactCategory.AiModels))
        {
            var verdict = CleanupSafety.Evaluate(
                location, Path.Combine(Profile, "models", location.Id));

            Assert.False(verdict.CanDelete, $"{location.Id} must never be deletable.");
        }
    }

    [Fact]
    public void Every_container_location_in_the_real_table_is_unoffered()
    {
        // Virtual disks hold entire filesystems.
        foreach (var location in EveryTable.Rows
                     .Where(l => l.Category == ArtifactCategory.Containers))
        {
            var verdict = CleanupSafety.Evaluate(
                location, Path.Combine(Profile, "containers", location.Id));

            Assert.False(verdict.CanDelete, $"{location.Id} must never be deletable.");
        }
    }

    // ---- regressions from the pre-release review -----------------------------

    [Fact]
    public void A_sibling_profile_sharing_the_name_as_a_prefix_is_outside_the_profile()
    {
        // C:\Users\alex2 is not inside C:\Users\alex.
        var sibling = Profile.TrimEnd(Path.DirectorySeparatorChar) + "2";

        var verdict = CleanupSafety.Evaluate(
            Location(regenerates: true),
            Path.Combine(sibling, "AppData", "Local", "npm-cache"));

        Assert.Equal(CleanupEligibility.Refused, verdict.Eligibility);
    }

    [WindowsFact]
    public void A_known_location_outside_the_profile_is_refused_even_when_named_like_a_build_folder()
    {
        // The other-drive exemption is for project artifacts only.
        var verdict = CleanupSafety.Evaluate(
            Location(regenerates: true),
            @"D:\tools\sdk\cache\build");

        Assert.Equal(CleanupEligibility.Refused, verdict.Eligibility);
    }

    [UnixFact]
    public void A_unix_known_location_outside_the_home_folder_is_refused_even_when_named_like_a_build_folder()
    {
        var verdict = CleanupSafety.Evaluate(Location(regenerates: true), "/srv/tools/sdk/cache/build");

        Assert.Equal(CleanupEligibility.Refused, verdict.Eligibility);
    }
}
