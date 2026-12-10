using DevStorage.Core.Cleanup;
using DevStorage.Core.Locations;
using DevStorage.Core.Models;

namespace DevStorage.Tests;

/// <summary>
/// The locations that are not developer-specific carry the most risk of a wrong
/// safety flag, because several of them hold the user's own files rather than
/// anything a tool rebuilt.
/// </summary>
public sealed class UniversalLocationsTests
{
    private static string Profile => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    private static ArtifactLocation ById(string id) =>
        KnownLocations.Windows.Single(l => l.Id == id);

    [Theory]
    [InlineData("downloads")]
    [InlineData("recycle-bin")]
    public void Locations_holding_the_users_own_files_are_never_deletable(string id)
    {
        // Downloads holds installers and datasets someone chose to keep. The
        // Recycle Bin holds files they already deleted, which is their decision
        // to finalise, not ours. A Firefox profile holds bookmarks and logins
        // alongside its cache.
        var verdict = CleanupSafety.Evaluate(ById(id), Path.Combine(Profile, "somewhere", "deep"));

        Assert.False(verdict.CanDelete, $"{id} must never be offered for deletion.");
    }

    [Fact]
    public void Downloads_offers_no_cleanup_command_either()
    {
        // Not even a copyable command: there is no safe blanket instruction for
        // a folder of files the user chose to save.
        var downloads = ById("downloads");

        Assert.Null(downloads.CleanupCommand);
        Assert.False(downloads.RegeneratesAutomatically);
    }

    [Fact]
    public void The_recycle_bin_offers_the_native_command_rather_than_a_delete()
    {
        var bin = ById("recycle-bin");

        Assert.Equal("Clear-RecycleBin -Force", bin.CleanupCommand);
        Assert.False(bin.RegeneratesAutomatically);
    }

    [Theory]
    [InlineData("crash-dumps")]
    [InlineData("adobe-media-cache")]
    [InlineData("capcut-cache")]
    [InlineData("chrome-cache")]
    [InlineData("slack-cache")]
    [InlineData("directx-shader-cache")]
    [InlineData("nvidia-dxcache")]
    [InlineData("nvidia-dxcache-perdriver")]
    public void Genuine_caches_are_deletable(string id)
    {
        var verdict = CleanupSafety.Evaluate(
            ById(id), Path.Combine(Profile, "AppData", "Local", "something"));

        Assert.True(verdict.CanDelete, $"{id} is a cache and should be offered.");
    }

    [Theory]
    [InlineData("iphone-backups")]
    [InlineData("iphone-backups-itunes")]
    public void Phone_backups_are_never_deletable_and_point_to_apples_own_app(string id)
    {
        var location = ById(id);
        var verdict = CleanupSafety.Evaluate(location, Path.Combine(Profile, "Apple", "MobileSync", "Backup"));

        Assert.False(verdict.CanDelete);
        Assert.Contains("delete backups of devices you no longer use", UninstallRoutes.For(id));
    }

    [Fact]
    public void Every_location_that_regenerates_has_either_a_command_or_is_deletable()
    {
        // A location marked as rebuilding but offering neither a command nor a
        // checkbox would be a dead end: the user is told it is disposable and
        // given no way to act.
        foreach (var location in EveryTable.Rows.Where(l => l.RegeneratesAutomatically))
        {
            var verdict = CleanupSafety.Evaluate(
                location, Path.Combine(Profile, "AppData", "Local", location.Id));

            Assert.True(
                location.CleanupCommand is not null || verdict.CanDelete,
                $"{location.Id} claims to rebuild but offers no way to act on that.");
        }
    }

    [Fact]
    public void The_temp_folder_is_never_offered_for_removal_as_a_whole()
    {
        // Windows does not recreate %TEMP%, and programs fail without it. The
        // checkbox once allowed moving the whole folder to the Recycle Bin, while
        // the row's own text promised only old files would go.
        var verdict = CleanupSafety.Evaluate(
            ById("windows-temp"), Path.Combine(Profile, "AppData", "Local", "Temp"));

        Assert.False(verdict.CanDelete);
        Assert.Equal(CleanupEligibility.NotOffered, verdict.Eligibility);
        Assert.Contains("older than a week", verdict.Reason);
    }

    [Fact]
    public void Temporary_files_are_cleared_by_age_rather_than_wholesale()
    {
        // Running applications hold files in %TEMP%. A blanket rmdir there is
        // the kind of advice that breaks something and teaches people not to
        // trust the tool, so an age-limited command is given instead, which also
        // stops the default rmdir fallback being offered.
        var temp = ById("windows-temp");

        Assert.NotNull(temp.CleanupCommand);
        Assert.Contains("AddDays(-7)", temp.CleanupCommand);
        Assert.DoesNotContain("rmdir", temp.CleanupCommand, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void No_cleanup_command_in_the_table_deletes_a_whole_profile_folder()
    {
        // A command that names a directory the user would recognise as theirs,
        // rather than a tool's cache, is a mistake worth catching in the table
        // rather than in a bug report.
        string[] theirs = ["Downloads", "Documents", "Desktop", "Pictures", "OneDrive"];

        foreach (var location in EveryTable.Rows.Where(l => l.CleanupCommand is not null))
        {
            foreach (var folder in theirs)
            {
                Assert.DoesNotContain(folder, location.CleanupCommand!, StringComparison.OrdinalIgnoreCase);
            }
        }
    }

    [Fact]
    public void The_table_has_no_duplicate_ids_after_the_additions()
    {
        var duplicates = KnownLocations.Tables.Values
            .SelectMany(table => table.GroupBy(l => l.Id, StringComparer.OrdinalIgnoreCase))
            .Where(g => g.Count() > 1)
            .Select(g => g.Key);

        Assert.Empty(duplicates);
    }
}
