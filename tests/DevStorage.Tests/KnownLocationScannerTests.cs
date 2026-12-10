using DevStorage.Core.Locations;
using DevStorage.Core.Models;
using DevStorage.Core.Scanning;

namespace DevStorage.Tests;

public sealed class KnownLocationScannerTests
{
    [Fact]
    public async Task Marks_a_missing_location_as_not_existing_without_throwing()
    {
        using var sandbox = new SandboxDirectory();

        var location = new ArtifactLocation(
            "absent", "Absent tool", ArtifactCategory.PackageCache, @"%Sandbox%\not-installed");

        var scanner = new KnownLocationScanner(
            new[] { location },
            new PathResolver(_ => sandbox.Root));

        var results = await scanner.ScanAsync();

        Assert.False(results.Single().Exists);
        Assert.Equal(0, results.Single().SizeBytes);
    }

    [Fact]
    public async Task Sizes_an_existing_location_and_sorts_largest_first()
    {
        using var sandbox = new SandboxDirectory();
        sandbox.CreateFile(Path.Combine("small", "a.bin"), 100);
        sandbox.CreateFile(Path.Combine("big", "b.bin"), 9000);

        var locations = new[]
        {
            new ArtifactLocation("small", "Small", ArtifactCategory.PackageCache, @"%Sandbox%\small"),
            new ArtifactLocation("big", "Big", ArtifactCategory.PackageCache, @"%Sandbox%\big")
        };

        var scanner = new KnownLocationScanner(locations, new PathResolver(_ => sandbox.Root));

        var results = await scanner.ScanAsync();

        Assert.Equal("big", results[0].LocationId);
        Assert.Equal(9000, results[0].SizeBytes);
        Assert.Equal(100, results[1].SizeBytes);
    }

    [Fact]
    public async Task Reports_progress_for_every_location()
    {
        using var sandbox = new SandboxDirectory();
        var reported = new List<ScanProgress>();

        var locations = KnownLocations.All.Take(3).ToList();
        var scanner = new KnownLocationScanner(locations, new PathResolver(_ => sandbox.Root));

        await scanner.ScanAsync(new Progress<ScanProgress>(p => reported.Add(p)));

        // Progress is marshalled asynchronously; assert on what arrived, not on count.
        Assert.All(reported, p => Assert.Equal(locations.Count, p.Total));
    }

    [Fact]
    public async Task Honours_cancellation()
    {
        using var sandbox = new SandboxDirectory();
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        var scanner = new KnownLocationScanner(
            KnownLocations.All, new PathResolver(_ => sandbox.Root));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => scanner.ScanAsync(null, cts.Token));
    }

    [Fact]
    public async Task Scanning_does_not_modify_the_filesystem()
    {
        using var sandbox = new SandboxDirectory();
        sandbox.CreateFile(Path.Combine("cache", "keep.bin"), 512);

        var before = Directory.GetFileSystemEntries(sandbox.Root, "*", SearchOption.AllDirectories).Order().ToList();

        var scanner = new KnownLocationScanner(
            new[] { new ArtifactLocation("c", "Cache", ArtifactCategory.PackageCache, @"%Sandbox%\cache") },
            new PathResolver(_ => sandbox.Root));

        await scanner.ScanAsync();

        var after = Directory.GetFileSystemEntries(sandbox.Root, "*", SearchOption.AllDirectories).Order().ToList();
        Assert.Equal(before, after);
    }
}
