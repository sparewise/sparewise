using DevStorage.Core.Locations;
using DevStorage.Core.Models;
using DevStorage.Core.Scanning;

namespace DevStorage.Tests;

public sealed class LocationProviderTests
{
    private sealed class FixedProvider(params ArtifactLocation[] locations) : IArtifactLocationProvider
    {
        public IReadOnlyList<ArtifactLocation> GetLocations() => locations;
    }

    private static ArtifactLocation Location(string id, string name = "x") =>
        new(id, name, ArtifactCategory.PackageCache, @"%Temp%\" + id);

    [Fact]
    public void Composite_merges_providers()
    {
        var composite = new CompositeLocationProvider(
            new FixedProvider(Location("a")),
            new FixedProvider(Location("b")));

        Assert.Equal(2, composite.GetLocations().Count);
    }

    [Fact]
    public void Composite_keeps_the_first_definition_of_a_duplicate_id()
    {
        var composite = new CompositeLocationProvider(
            new FixedProvider(Location("dup", "first")),
            new FixedProvider(Location("dup", "second")));

        Assert.Equal("first", composite.GetLocations().Single().DisplayName);
    }

    [Fact]
    public void Wsl_provider_reads_the_registry_without_throwing()
    {
        // Read-only: it opens HKCU under Lxss and never writes. On a machine with
        // no WSL installed it returns nothing, which is a correct answer.
        var locations = new WslLocationProvider().GetLocations();

        Assert.NotNull(locations);
    }

    [Fact]
    public void Wsl_provider_never_returns_docker_distributions()
    {
        // Docker's WSL distributions sit under the Docker location already, so
        // reporting them here as well would double-count them.
        var locations = new WslLocationProvider().GetLocations();

        Assert.DoesNotContain(locations, l =>
            l.DisplayName.Contains("docker-desktop", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Wsl_locations_are_absolute_and_offer_no_delete_command()
    {
        foreach (var location in new WslLocationProvider().GetLocations())
        {
            // BasePath carries a \\?\ prefix that must be stripped.
            Assert.False(location.PathTemplate.StartsWith(@"\\?\", StringComparison.Ordinal));
            Assert.True(Path.IsPathRooted(location.PathTemplate));

            // Deleting a distribution destroys an entire Linux filesystem.
            Assert.Null(CleanupCommandBuilder.For(location, location.PathTemplate)?.Command);
        }
    }

    [Fact]
    public void The_default_composite_no_longer_scans_the_whole_Packages_folder()
    {
        // Regression guard. %LocalAppData%\Packages holds every Store app's data;
        // labelling all of it "WSL virtual disks" overstated by 12.7 GB here.
        var locations = CompositeLocationProvider.Default.GetLocations();

        // Matched exactly: %UserProfile%\.nuget\packages is a legitimate row that
        // a looser check would catch too.
        Assert.DoesNotContain(locations, l =>
            l.PathTemplate.Equals(@"%LocalAppData%\Packages", StringComparison.OrdinalIgnoreCase));
    }
}
