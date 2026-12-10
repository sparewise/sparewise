using DevStorage.Core.Cleanup;
using DevStorage.Core.Locations;
using DevStorage.Core.Models;

namespace DevStorage.Tests;

/// <summary>
/// The rule the routes exist to enforce: uninstall where the thing has an
/// uninstaller, delete only where it does not.
/// </summary>
public sealed class UninstallRoutesTests
{
    private static string Profile => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    [Fact]
    public void Every_route_points_at_a_location_that_exists()
    {
        // A route for an id that was renamed or removed would never be shown,
        // and nothing else in the build would notice.
        var known = EveryTable.Rows.Select(l => l.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);

        var orphans = UninstallRoutes.Ids.Where(id => !known.Contains(id)).ToList();

        Assert.True(
            orphans.Count == 0,
            $"These routes name locations that no longer exist: {string.Join(", ", orphans)}");
    }

    [Fact]
    public void Large_non_cache_locations_offer_a_route_rather_than_a_dead_end()
    {
        // These used to report "no safe cleanup command", which is true and
        // useless. Every one of them has a supported way to be removed.
        string[] mustHaveRoute =
        [
            "ollama-models", "huggingface-hub", "lmstudio-models",
            "unity-editors", "vscode-extensions", "android-sdk",
            "nvm-versions", "rustup-toolchains", "dotnet-tools",
            "virtualbox-vms", "vagrant-boxes", "docker-wsl",
            "playwright-browsers", "puppeteer-browsers"
        ];

        foreach (var id in mustHaveRoute)
        {
            Assert.True(UninstallRoutes.Has(id), $"{id} has no uninstall route and would be a dead end.");
        }
    }

    [Fact]
    public void Nothing_that_is_offered_for_deletion_needs_an_uninstall_route()
    {
        // The two paths are mutually exclusive by design. A cache has no
        // uninstaller; anything with an uninstaller should not be deleted by us.
        foreach (var location in EveryTable.Rows)
        {
            var verdict = CleanupSafety.Evaluate(
                location, Path.Combine(Profile, "AppData", "Local", location.Id));

            if (verdict.CanDelete && UninstallRoutes.Has(location.Id))
            {
                // The Recycle Bin is the one legitimate overlap: it is offered a
                // native command, not a deletion by us.
                Assert.Equal("recycle-bin", location.Id);
            }
        }
    }

    [Fact]
    public void Model_locations_route_to_removing_one_model_rather_than_all()
    {
        // Wiping a model directory wholesale is exactly the advice this avoids.
        foreach (var id in new[] { "ollama-models", "lmstudio-models", "comfyui-models" })
        {
            var route = UninstallRoutes.For(id)!;

            Assert.DoesNotContain("rmdir", route, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Remove-Item", route, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void The_downloads_route_says_plainly_that_it_is_not_a_cache()
    {
        Assert.Contains("not a cache", UninstallRoutes.For("downloads")!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void No_route_deletes_a_whole_profile_folder()
    {
        string[] theirs = ["Documents", "Desktop", "Pictures", "OneDrive"];

        foreach (var location in EveryTable.Rows.Where(l => UninstallRoutes.Has(l.Id)))
        {
            var route = UninstallRoutes.For(location.Id)!;

            foreach (var folder in theirs)
                Assert.DoesNotContain(folder, route, StringComparison.OrdinalIgnoreCase);
        }
    }
}
