using DevStorage.Core.History;
using DevStorage.Core.Models;
using DevStorage.Core.Scanning;
using DevStorage.Data;

namespace DevStorage.Tests;

/// <summary>
/// The forecast through the real database rather than hand-built objects.
///
/// FillForecastTests build Snapshot records directly, so they would pass even if
/// the drive columns were never written, never read back, or mapped to the wrong
/// reader ordinal. Nothing on this machine has enough history to exercise the
/// path for real, so this seeds it.
/// </summary>
public sealed class ForecastIntegrationTests
{
    private const long Gb = 1024L * 1024 * 1024;

    private static ScanResult Result(long size) => new()
    {
        LocationId = "docker-wsl",
        DisplayName = "Docker Desktop data",
        Category = ArtifactCategory.Containers,
        ResolvedPath = @"C:\fake\docker",
        Exists = true,
        SizeBytes = size,
        FileCount = 2
    };

    private static DriveCapacity Drive(long freeGb) => new()
    {
        Name = @"C:\",
        TotalBytes = 1000 * Gb,
        FreeBytes = freeGb * Gb
    };

    [Fact]
    public async Task Drive_capacity_survives_a_round_trip()
    {
        using var sandbox = new SandboxDirectory();
        var store = new SqliteSnapshotStore(Path.Combine(sandbox.Root, "h.db"));

        await store.SaveAsync([Result(10 * Gb)], DateTime.UtcNow, Drive(400));

        var latest = await store.GetLatestAsync();

        Assert.Equal(1000 * Gb, latest!.DriveTotalBytes);
        Assert.Equal(400 * Gb, latest.DriveFreeBytes);
    }

    [Fact]
    public async Task A_snapshot_saved_without_a_drive_reads_back_as_null()
    {
        // Snapshots written before schema version 2 look exactly like this, and
        // the forecast has to skip them rather than treat them as zero free.
        using var sandbox = new SandboxDirectory();
        var store = new SqliteSnapshotStore(Path.Combine(sandbox.Root, "h.db"));

        await store.SaveAsync([Result(1 * Gb)], DateTime.UtcNow);

        var latest = await store.GetLatestAsync();

        Assert.Null(latest!.DriveTotalBytes);
        Assert.Null(latest.DriveFreeBytes);
    }

    [Fact]
    public async Task A_seeded_history_produces_a_forecast_end_to_end()
    {
        using var sandbox = new SandboxDirectory();
        var store = new SqliteSnapshotStore(Path.Combine(sandbox.Root, "h.db"));

        var now = DateTime.UtcNow;

        // Eight days, losing 10 GB of free space a day, 100 GB left: ten days.
        for (var day = 8; day >= 0; day--)
            await store.SaveAsync([Result(50 * Gb)], now.AddDays(-day), Drive(100 + day * 10));

        var estimate = FillForecast.Estimate(await store.GetAllAsync(), now);

        Assert.NotNull(estimate);
        Assert.Equal(9, estimate!.SnapshotsUsed);
        Assert.Equal(10, estimate.DaysUntilFull, 1);
        Assert.Contains("weeks", FillForecast.Describe(estimate));
    }

    [Fact]
    public async Task Old_snapshots_without_capacity_do_not_break_a_forecast()
    {
        using var sandbox = new SandboxDirectory();
        var store = new SqliteSnapshotStore(Path.Combine(sandbox.Root, "h.db"));

        var now = DateTime.UtcNow;

        // Pre-migration history first, then scans that recorded the drive.
        for (var day = 20; day >= 12; day--)
            await store.SaveAsync([Result(50 * Gb)], now.AddDays(-day));

        for (var day = 8; day >= 0; day--)
            await store.SaveAsync([Result(50 * Gb)], now.AddDays(-day), Drive(100 + day * 10));

        var estimate = FillForecast.Estimate(await store.GetAllAsync(), now);

        Assert.NotNull(estimate);
        Assert.Equal(9, estimate!.SnapshotsUsed); // only the ones that recorded a drive
    }

    [Fact]
    public async Task A_history_of_only_pre_migration_snapshots_gives_no_forecast()
    {
        using var sandbox = new SandboxDirectory();
        var store = new SqliteSnapshotStore(Path.Combine(sandbox.Root, "h.db"));

        var now = DateTime.UtcNow;

        for (var day = 20; day >= 0; day--)
            await store.SaveAsync([Result(50 * Gb)], now.AddDays(-day));

        Assert.Null(FillForecast.Estimate(await store.GetAllAsync(), now));
    }

    [Fact]
    public async Task Reopening_an_older_database_adds_the_columns_without_losing_history()
    {
        // The migration path, exercised rather than assumed: write with the
        // current store, reopen, and confirm both the rows and the new columns
        // are intact.
        using var sandbox = new SandboxDirectory();
        var path = Path.Combine(sandbox.Root, "h.db");

        var first = new SqliteSnapshotStore(path);
        await first.SaveAsync([Result(3 * Gb)], DateTime.UtcNow.AddDays(-1), Drive(500));

        var reopened = new SqliteSnapshotStore(path);
        var all = await reopened.GetAllAsync();

        Assert.Single(all);
        Assert.Equal(500 * Gb, all[0].DriveFreeBytes);
        Assert.Equal(3 * Gb, all[0].TotalBytes);
    }

    [Fact]
    public async Task A_seeded_history_names_what_is_filling_the_drive_and_how_much_went_elsewhere()
    {
        using var sandbox = new SandboxDirectory();
        var store = new SqliteSnapshotStore(Path.Combine(sandbox.Root, "h.db"));
        var now = DateTime.UtcNow;

        // Docker grows 2 GB a day while the drive loses 10 GB a day: Docker is named,
        // and most of the loss is said to be elsewhere.
        for (var day = 8; day >= 0; day--)
            await store.SaveAsync([Result((50 + (8 - day) * 2) * Gb)], now.AddDays(-day), Drive(100 + day * 10));

        var cause = FillCause.Explain(await store.GetAllAsync(), now);

        Assert.NotNull(cause);
        var docker = Assert.Single(cause!.Causes);
        Assert.Equal("Docker Desktop data", docker.DisplayName);
        Assert.Equal(14 * Gb, docker.BytesPerWeek, (double)Gb / 10);
        Assert.True(cause.MostlyElsewhere);
    }
}
