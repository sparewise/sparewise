using DevStorage.Core.Models;
using DevStorage.Data;
using Xunit;

namespace DevStorage.Tests;

public sealed class HistoryConcurrencyTests
{
    [Fact]
    public async Task Two_programs_writing_history_at_once_both_succeed()
    {
        // The window and an agent (two processes, here two stores) saving scans at the same moment.
        using var s = new SandboxDirectory();
        var path = Path.Combine(s.Root, "history.db");
        var window = new SqliteSnapshotStore(path);
        var agent = new SqliteSnapshotStore(path);
        ScanResult[] results =
        [
            new() { LocationId = "npm-cache", DisplayName = "npm cache", Category = ArtifactCategory.PackageCache,
                    ResolvedPath = Path.Combine(s.Root, "npm"), Exists = true, SizeBytes = 1234 }
        ];

        var writes = Enumerable.Range(0, 40).Select(i =>
            Task.Run(() => (i % 2 == 0 ? window : agent).SaveAsync(results, DateTime.UtcNow.AddSeconds(i))));
        await Task.WhenAll(writes);

        Assert.Equal(40, (await window.GetAllAsync()).Count);
    }

    [Fact]
    public async Task Programs_opening_a_new_history_file_at_once_all_write()
    {
        // Several programs open a history file that does not exist yet at the same moment, so each
        // creates and migrates the schema while the others do. Without one write transaction around
        // that, two of them add the same column and one fails ("duplicate column name"), or
        // BEGIN IMMEDIATE fails under the contention. A barrier releases them together, and fresh
        // files each round, because the collision only happens while the file is new.
        ScanResult[] results =
        [
            new() { LocationId = "npm-cache", DisplayName = "npm cache", Category = ArtifactCategory.PackageCache,
                    ResolvedPath = "npm", Exists = true, SizeBytes = 1234 }
        ];
        const int programs = 16;

        for (var round = 0; round < 120; round++)
        {
            using var s = new SandboxDirectory();
            var path = Path.Combine(s.Root, "history.db");
            using var start = new Barrier(programs);

            var writers = Enumerable.Range(0, programs).Select(i => Task.Factory.StartNew(() =>
            {
                start.SignalAndWait();
                new SqliteSnapshotStore(path).SaveAsync(results, DateTime.UtcNow.AddSeconds(i)).GetAwaiter().GetResult();
            }, TaskCreationOptions.LongRunning));
            await Task.WhenAll(writers);

            Assert.Equal(programs, (await new SqliteSnapshotStore(path).GetAllAsync()).Count);
        }
    }
}
