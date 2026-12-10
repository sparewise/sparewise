using DevStorage.Core.Cleanup;
using DevStorage.Core.Locations;
using DevStorage.Core.Models;

namespace DevStorage.Tests;

/// <summary>Every row of every platform's table, whichever OS runs the tests.</summary>
internal static class EveryTable
{
    public static IEnumerable<ArtifactLocation> Rows =>
        KnownLocations.Tables.Values.SelectMany(table => table);
}

/// <summary>
/// Rules that hold across the three tables. The tables are data, edited by
/// hand, and the ways they can go wrong are ways no compiler notices.
/// </summary>
public sealed class LocationTablesTests
{
    [Fact]
    public void The_running_system_gets_its_own_table()
    {
        var expected = OperatingSystem.IsWindows() ? KnownLocations.Windows
            : OperatingSystem.IsMacOS() ? KnownLocations.MacOS
            : KnownLocations.Linux;

        Assert.Same(expected, KnownLocations.All);
    }

    [Fact]
    public void A_shared_id_means_the_same_thing_on_every_platform()
    {
        // History is keyed by id, and so are the delete rules and uninstall
        // routes. An id that is a disposable cache on one system and not on
        // another would make the same row safe to delete in one place only.
        var mismatches = EveryTable.Rows
            .GroupBy(l => l.Id)
            .Where(g => g.Select(l => (l.Category, l.RegeneratesAutomatically)).Distinct().Count() > 1)
            .Select(g => g.Key)
            .ToList();

        Assert.True(mismatches.Count == 0,
            $"These ids differ in category or deletability between platforms: {string.Join(", ", mismatches)}");
    }

    [Theory]
    [InlineData("macOS")]
    [InlineData("Linux")]
    public void Unix_tables_live_under_the_home_folder(string platform)
    {
        // A Windows variable left in a Unix template never resolves, so the
        // location would silently read as "not installed" forever.
        foreach (var location in KnownLocations.Tables[platform])
            Assert.StartsWith(@"%HOME%\", location.PathTemplate);
    }

    [Fact]
    public void The_windows_table_never_uses_the_unix_home_variable()
    {
        foreach (var location in KnownLocations.Windows)
            Assert.DoesNotContain("%HOME%", location.PathTemplate, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>"%LocalAppData%Jedi" points at a folder that never exists, so the entry is silently never found (2026-10-17).</summary>
    [Fact]
    public void A_folder_variable_is_always_followed_by_a_separator()
    {
        var joined = KnownLocations.Tables.SelectMany(t => t.Value)
            .Where(l => System.Text.RegularExpressions.Regex.IsMatch(l.PathTemplate, @"%[A-Za-z]+%[^\\/]"))
            .Select(l => $"{l.Id}: {l.PathTemplate}").ToList();
        Assert.True(joined.Count == 0, string.Join("\n", joined));
    }

    [Theory]
    [InlineData("macOS")]
    [InlineData("Linux")]
    public void Unix_tables_resolve_against_a_home_folder(string platform)
    {
        var resolver = new PathResolver(name => name == "HOME" ? "/home/someone" : null);

        foreach (var location in KnownLocations.Tables[platform])
        {
            var resolved = resolver.Resolve(location.PathTemplate);
            Assert.False(string.IsNullOrEmpty(resolved), location.Id);
        }
    }

    [Theory]
    [InlineData("macOS")]
    [InlineData("Linux")]
    public void Nothing_large_and_permanent_is_a_dead_end(string platform)
    {
        // Models, virtual machines and installed toolchains cannot be ticked.
        // Each needs either its tool's own command or an uninstall route, or
        // the user is shown a large number and given nothing to do about it.
        foreach (var location in KnownLocations.Tables[platform]
                     .Where(l => !l.RegeneratesAutomatically &&
                                 l.Category is ArtifactCategory.Containers or ArtifactCategory.AiModels))
        {
            Assert.True(location.CleanupCommand is not null || UninstallRoutes.Has(location.Id),
                $"{platform} {location.Id} offers no way to act on it.");
        }
    }

    [Theory]
    [InlineData("macOS")]
    [InlineData("Linux")]
    public void Unix_commands_do_not_use_windows_shells(string platform)
    {
        string[] windowsOnly = ["rmdir /s", "Get-ChildItem", "Remove-Item", "Clear-RecycleBin", "%LocalAppData%", "$env:"];

        foreach (var location in KnownLocations.Tables[platform].Where(l => l.CleanupCommand is not null))
        {
            foreach (var marker in windowsOnly)
                Assert.DoesNotContain(marker, location.CleanupCommand!, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Theory]
    [InlineData("xcode-derived-data")]
    [InlineData("homebrew-cache")]
    [InlineData("cocoapods-cache")]
    public void Mac_build_caches_are_offered(string id) =>
        Assert.True(KnownLocations.MacOS.Single(l => l.Id == id).RegeneratesAutomatically);

    [Theory]
    [InlineData("xcode-archives")]
    [InlineData("ios-simulators")]
    [InlineData("trash")]
    [InlineData("downloads")]
    public void Mac_locations_holding_real_work_are_never_offered(string id)
    {
        var location = KnownLocations.MacOS.Single(l => l.Id == id);
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        Assert.False(CleanupSafety.Evaluate(location, Path.Combine(profile, "somewhere", id)).CanDelete);
    }

    [Theory]
    [InlineData("flatpak-user")]
    [InlineData("podman-storage")]
    [InlineData("trash")]
    public void Linux_locations_holding_installed_software_or_data_are_never_offered(string id)
    {
        var location = KnownLocations.Linux.Single(l => l.Id == id);
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        Assert.False(CleanupSafety.Evaluate(location, Path.Combine(profile, "somewhere", id)).CanDelete);
    }
}
