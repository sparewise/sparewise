using DevStorage.Core.History;
using DevStorage.Core.Models;
using DevStorage.Data;

namespace DevStorage.Tests;

/// <summary>
/// Every test here creates its database inside a SandboxDirectory, so the real
/// history database at %LocalAppData%\DevStorage is never opened or modified.
/// </summary>
public sealed class SqliteSnapshotStoreTests
{
    private static ScanResult Result(string id, long size, bool exists = true) => new()
    {
        LocationId = id,
        DisplayName = id,
        Category = ArtifactCategory.PackageCache,
        ResolvedPath = @"C:\sandbox\" + id,
        Exists = exists,
        SizeBytes = size,
        FileCount = 3
    };

    private static SqliteSnapshotStore StoreIn(SandboxDirectory sandbox) =>
        new(Path.Combine(sandbox.Root, "history.db"));

    [Fact]
    public async Task A_damaged_history_file_is_set_aside_and_kept_and_a_fresh_one_works()
    {
        using var sandbox = new SandboxDirectory();
        var path = Path.Combine(sandbox.Root, "history.db");
        File.WriteAllText(path, "this is not a database, just bytes left by a crash");

        var store = new SqliteSnapshotStore(path);
        Assert.NotNull(store.SetAsidePath);
        Assert.True(File.Exists(store.SetAsidePath));
        Assert.Contains("not a database", File.ReadAllText(store.SetAsidePath!));

        await store.SaveAsync([Result("npm-cache", 100)], DateTime.UtcNow);
        Assert.Equal(100, (await store.GetLatestAsync())!.Entries.Single().SizeBytes);
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
    }

    [Fact]
    public async Task Round_trips_a_snapshot()
    {
        using var sandbox = new SandboxDirectory();
        var store = StoreIn(sandbox);

        var takenAt = new DateTime(2026, 9, 21, 10, 30, 0, DateTimeKind.Utc);
        await store.SaveAsync([Result("docker", 43_000), Result("npm", 17_000)], takenAt);

        var latest = await store.GetLatestAsync();

        Assert.NotNull(latest);
        Assert.Equal(takenAt, latest!.TakenAtUtc);
        Assert.Equal(60_000, latest.TotalBytes);
        Assert.Equal("docker", latest.Entries[0].LocationId); // ordered by size
    }

    [Fact]
    public async Task Stores_absent_locations_with_zero_size()
    {
        // Keeping the absent rows is what lets a later diff tell "appeared on
        // disk" apart from "this location was not being watched before".
        using var sandbox = new SandboxDirectory();
        var store = StoreIn(sandbox);

        await store.SaveAsync(
            [Result("present", 100), Result("absent", 0, exists: false)],
            DateTime.UtcNow);

        var latest = await store.GetLatestAsync();

        Assert.Equal(2, latest!.Entries.Count);
        Assert.Equal("present", latest.Present.Single().LocationId);
        Assert.Equal(0, latest.Entries.Single(e => e.LocationId == "absent").SizeBytes);
    }

    [Fact]
    public async Task Stores_no_filesystem_paths()
    {
        // The history file must stay harmless if it is ever shared.
        using var sandbox = new SandboxDirectory();
        var path = Path.Combine(sandbox.Root, "history.db");
        var store = new SqliteSnapshotStore(path);

        await store.SaveAsync([Result("docker", 43_000)], DateTime.UtcNow);

        // SQLite keeps the handle open via its connection pool, so read with
        // sharing rather than File.ReadAllBytes. The write-ahead log is checked
        // too: freshly written rows may still live there rather than in the db.
        foreach (var file in new[] { path, path + "-wal" })
        {
            if (!File.Exists(file)) continue;

            var text = ReadShared(file);
            Assert.DoesNotContain(@"C:\sandbox", text, StringComparison.OrdinalIgnoreCase);
        }
    }

    private static string ReadShared(string path)
    {
        using var stream = new FileStream(
            path, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete);

        using var memory = new MemoryStream();
        stream.CopyTo(memory);

        return System.Text.Encoding.UTF8.GetString(memory.ToArray());
    }

    [Fact]
    public async Task Returns_the_nearest_snapshot_at_or_before_an_instant()
    {
        using var sandbox = new SandboxDirectory();
        var store = StoreIn(sandbox);

        var week1 = new DateTime(2026, 9, 7, 0, 0, 0, DateTimeKind.Utc);
        var week2 = new DateTime(2026, 9, 14, 0, 0, 0, DateTimeKind.Utc);
        var week3 = new DateTime(2026, 9, 21, 0, 0, 0, DateTimeKind.Utc);

        await store.SaveAsync([Result("a", 1_000)], week1);
        await store.SaveAsync([Result("a", 2_000)], week2);
        await store.SaveAsync([Result("a", 3_000)], week3);

        var nearest = await store.GetNearestBeforeAsync(new DateTime(2026, 9, 16, 0, 0, 0, DateTimeKind.Utc));

        Assert.Equal(week2, nearest!.TakenAtUtc);
    }

    [Fact]
    public async Task Returns_null_when_no_history_exists()
    {
        using var sandbox = new SandboxDirectory();
        var store = StoreIn(sandbox);

        Assert.Null(await store.GetLatestAsync());
        Assert.Null(await store.GetNearestBeforeAsync(DateTime.UtcNow));
        Assert.Empty(await store.GetAllAsync());
    }

    [Fact]
    public async Task Reopening_an_existing_database_preserves_history()
    {
        using var sandbox = new SandboxDirectory();
        var path = Path.Combine(sandbox.Root, "history.db");

        await new SqliteSnapshotStore(path).SaveAsync([Result("a", 500)], DateTime.UtcNow);

        var reopened = new SqliteSnapshotStore(path);

        Assert.Single(await reopened.GetAllAsync());
    }

    [Fact]
    public async Task Diffing_two_stored_snapshots_answers_what_changed()
    {
        using var sandbox = new SandboxDirectory();
        var store = StoreIn(sandbox);

        var lastWeek = new DateTime(2026, 9, 14, 0, 0, 0, DateTimeKind.Utc);
        var today = new DateTime(2026, 9, 21, 0, 0, 0, DateTimeKind.Utc);

        // "ollama" is present in both scans so the diff can speak to it; it was
        // simply empty last week.
        await store.SaveAsync(
            [Result("docker", 30_000), Result("npm", 5_000), Result("ollama", 0, exists: false)],
            lastWeek);
        await store.SaveAsync(
            [Result("docker", 44_000), Result("npm", 0, exists: false), Result("ollama", 31_000)],
            today);

        var previous = await store.GetNearestBeforeAsync(lastWeek);
        var current = await store.GetLatestAsync();

        var delta = SnapshotDiffer.Compare(previous!, current!);

        Assert.Equal(40_000, delta.TotalDeltaBytes);
        Assert.Equal(DeltaKind.Appeared, delta.Locations.Single(l => l.LocationId == "ollama").Kind);
        Assert.Equal(DeltaKind.Disappeared, delta.Locations.Single(l => l.LocationId == "npm").Kind);
    }
}
