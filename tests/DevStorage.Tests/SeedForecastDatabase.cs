using DevStorage.Core.Models;
using DevStorage.Core.Scanning;
using DevStorage.Data;

namespace DevStorage.Tests;

/// <summary>
/// Writes a history with enough of a downward trend to produce a forecast, at a
/// path given by an environment variable.
///
/// Skipped unless DEVSTORAGE_SEED_DB is set, so an ordinary test run never
/// creates anything outside its sandbox. It exists so the CLI's forecast output
/// can be run for real without seeding invented history into someone's actual
/// database, which would corrupt the one feature that depends on the history
/// being true.
/// </summary>
public sealed class SeedForecastDatabase
{
    private const long Gb = 1024L * 1024 * 1024;

    [Fact]
    public async Task Seed()
    {
        var target = Environment.GetEnvironmentVariable("DEVSTORAGE_SEED_DB");
        if (string.IsNullOrWhiteSpace(target)) return; // not a seeding run

        if (File.Exists(target)) File.Delete(target);

        var store = new SqliteSnapshotStore(target);
        var now = DateTime.UtcNow;

        // Seeded above the machine's actual free space, so that the live scan
        // which follows continues the decline instead of reversing it. Seeding
        // an arbitrary level made the next real data point look like a sudden
        // recovery, and the forecast correctly said nothing.
        var drive = new DriveCapacityReader().GetFixedDrives().FirstOrDefault();
        var baseFree = drive?.FreeBytes ?? 400 * Gb;
        var total = drive?.TotalBytes ?? 1000 * Gb;

        for (var day = 8; day >= 1; day--)
        {
            await store.SaveAsync(
                [
                    new ScanResult
                    {
                        LocationId = "docker-wsl",
                        DisplayName = "Docker Desktop data",
                        Category = ArtifactCategory.Containers,
                        ResolvedPath = @"C:\seeded",
                        Exists = true,
                        SizeBytes = 50 * Gb,
                        FileCount = 2
                    }
                ],
                now.AddDays(-day),
                new DriveCapacity
                {
                    Name = drive?.Name ?? @"C:\",
                    TotalBytes = total,

                    // 10 GB lost per day, ending just above today's real figure.
                    FreeBytes = baseFree + day * 10 * Gb
                });
        }

        Assert.True(File.Exists(target));
    }
}
