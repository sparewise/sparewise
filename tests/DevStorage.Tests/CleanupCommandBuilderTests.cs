using DevStorage.Core.Locations;
using DevStorage.Core.Models;
using DevStorage.Core.Scanning;

namespace DevStorage.Tests;

public sealed class CleanupCommandBuilderTests
{
    [Fact]
    public void Prefers_the_tools_own_command_over_a_raw_delete()
    {
        var location = new ArtifactLocation(
            "npm-cache", "npm cache", ArtifactCategory.PackageCache,
            @"%LocalAppData%\npm-cache",
            CleanupCommand: "npm cache clean --force",
            RegeneratesAutomatically: true);

        var suggestion = CleanupCommandBuilder.For(location, @"C:\Users\x\AppData\Local\npm-cache");

        Assert.Equal("npm cache clean --force", suggestion!.Command);
    }

    [WindowsFact]
    public void Offers_a_quoted_absolute_rmdir_for_regenerating_caches()
    {
        var location = new ArtifactLocation(
            "gradle", "Gradle cache", ArtifactCategory.PackageCache,
            @"%UserProfile%\.gradle\caches",
            CleanupCommand: null,
            RegeneratesAutomatically: true);

        var suggestion = CleanupCommandBuilder.For(location, @"C:\Users\x\.gradle\caches");

        Assert.Equal(@"rmdir /s /q ""C:\Users\x\.gradle\caches""", suggestion!.Command);
        Assert.DoesNotContain("%", suggestion.Command);
    }

    [Fact]
    public void Offers_nothing_when_no_safe_command_exists()
    {
        var location = new ArtifactLocation(
            "wsl-vhdx", "WSL virtual disks", ArtifactCategory.Containers,
            @"%LocalAppData%\Packages",
            CleanupCommand: null,
            RegeneratesAutomatically: false);

        Assert.Null(CleanupCommandBuilder.For(location, @"C:\Users\x\AppData\Local\Packages"));
    }

    [Fact]
    public void Never_offers_a_raw_delete_for_ai_model_directories()
    {
        // Model weights are expensive to re-download and are not caches.
        foreach (var location in EveryTable.Rows.Where(l => l.Category == ArtifactCategory.AiModels))
        {
            var suggestion = CleanupCommandBuilder.For(location, Path.Combine(Path.GetTempPath(), "models"));
            var command = suggestion?.Command ?? "";
            Assert.False(
                command.StartsWith("rmdir", StringComparison.OrdinalIgnoreCase) ||
                command.StartsWith("rm ", StringComparison.Ordinal),
                $"{location.Id} must not offer a raw delete.");
        }
    }

    [WindowsFact]
    public void Rejects_a_path_containing_a_quote_character()
    {
        var location = new ArtifactLocation(
            "x", "X", ArtifactCategory.PackageCache, @"%Temp%\x",
            CleanupCommand: null, RegeneratesAutomatically: true);

        Assert.Throws<ArgumentException>(() => CleanupCommandBuilder.For(location, "C:" + Path.DirectorySeparatorChar + "we\"ird"));
    }

    private static ArtifactLocation Cache() => new(
        "gradle-cache", "Gradle cache", ArtifactCategory.PackageCache, @"%HOME%\.gradle\caches",
        CleanupCommand: null, RegeneratesAutomatically: true);

    [UnixFact]
    public void A_rebuilding_cache_without_a_native_command_gets_rm_on_unix()
    {
        var suggestion = CleanupCommandBuilder.For(Cache(), "/home/x/.gradle/caches/");

        Assert.Equal("rm -rf '/home/x/.gradle/caches'", suggestion!.Command);
    }

    [UnixTheory]
    [InlineData("/home/x/$(reboot)", "rm -rf '/home/x/$(reboot)'")]
    [InlineData("/home/x/`id`", "rm -rf '/home/x/`id`'")]
    [InlineData("/home/x/a b*", "rm -rf '/home/x/a b*'")]
    [InlineData("/home/x/it's", "rm -rf '/home/x/it'\\''s'")]
    public void Unix_paths_are_quoted_so_the_shell_takes_them_literally(string path, string expected)
    {
        // Everything inside single quotes is literal to a POSIX shell, so no
        // name on disk can turn a pasted command into a different one.
        Assert.Equal(expected, CleanupCommandBuilder.For(Cache(), path)!.Command);
    }

    [UnixFact]
    public void A_unix_path_with_a_newline_is_refused_rather_than_quoted()
    {
        // A pasted newline would run whatever follows it as a second command.
        Assert.Throws<ArgumentException>(() => CleanupCommandBuilder.For(Cache(), "/home/x/a\nrm -rf ~"));
    }

    [Fact]
    public void Known_locations_have_unique_ids()
    {
        var duplicates = KnownLocations.Tables.Values
            .SelectMany(table => table.GroupBy(l => l.Id, StringComparer.OrdinalIgnoreCase))
            .Where(g => g.Count() > 1)
            .Select(g => g.Key);

        Assert.Empty(duplicates);
    }
}
