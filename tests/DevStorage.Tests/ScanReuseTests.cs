using DevStorage.Core.Models;
using DevStorage.Core.Scanning;

namespace DevStorage.Tests;

/// <summary>
/// The MCP server reuses a location's measurement for a few minutes, so scan then plan_free_space then
/// storage_overview measure the drive once instead of three times. Off by default; anything that changes the disk
/// forgets what was kept.
/// </summary>
[Collection("ScanReuse")]
public sealed class ScanReuseTests
{
    private static ArtifactLocation Location(string path) =>
        new("reuse-test", "Reuse test", ArtifactCategory.PackageCache, path, RegeneratesAutomatically: true);

    [Fact]
    public async Task A_recent_measurement_is_reused_until_forgotten_and_never_by_default()
    {
        using var s = new SandboxDirectory();
        var folder = Path.Combine(s.Root, "cache");
        Directory.CreateDirectory(folder);
        File.WriteAllBytes(Path.Combine(folder, "a.bin"), new byte[4096]);
        var locations = new[] { Location(folder) };

        // Off by default: every scan measures.
        var first = (await new KnownLocationScanner(locations).ScanAsync()).Single();
        File.WriteAllBytes(Path.Combine(folder, "b.bin"), new byte[8192]);
        var second = (await new KnownLocationScanner(locations).ScanAsync()).Single();
        Assert.True(second.FileCount > first.FileCount);

        KnownLocationScanner.ReuseRecentFor = TimeSpan.FromMinutes(5);
        try
        {
            KnownLocationScanner.ForgetRecent();
            var kept = (await new KnownLocationScanner(locations).ScanAsync()).Single();
            File.WriteAllBytes(Path.Combine(folder, "c.bin"), new byte[8192]);
            var reused = (await new KnownLocationScanner(locations).ScanAsync()).Single();
            Assert.Equal(kept.FileCount, reused.FileCount);

            KnownLocationScanner.ForgetRecent();
            var fresh = (await new KnownLocationScanner(locations).ScanAsync()).Single();
            Assert.Equal(kept.FileCount + 1, fresh.FileCount);

            // A scanner with its own sizer measures differently and never takes a kept result.
            var own = (await new KnownLocationScanner(locations, sizer: new DirectorySizer(wholeClusters: true)).ScanAsync()).Single();
            File.WriteAllBytes(Path.Combine(folder, "d.bin"), new byte[8192]);
            var ownAgain = (await new KnownLocationScanner(locations, sizer: new DirectorySizer(wholeClusters: true)).ScanAsync()).Single();
            Assert.Equal(own.FileCount + 1, ownAgain.FileCount);
        }
        finally
        {
            KnownLocationScanner.ReuseRecentFor = TimeSpan.Zero;
            KnownLocationScanner.ForgetRecent();
        }
    }
}

[CollectionDefinition("ScanReuse", DisableParallelization = true)]
public sealed class ScanReuseCollection;
