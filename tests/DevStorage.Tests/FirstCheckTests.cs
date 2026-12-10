using DevStorage.App;
using DevStorage.App.ViewModels;
using DevStorage.Core.Models;
using DevStorage.Core.Scanning;

namespace DevStorage.Tests;

public sealed class FirstCheckTests
{
    private sealed class CountingScanner : IKnownLocationScanner
    {
        public int Scans;
        public Task<IReadOnlyList<ScanResult>> ScanAsync(IProgress<ScanProgress>? progress = null, CancellationToken ct = default)
        {
            Scans++;
            return Task.FromResult<IReadOnlyList<ScanResult>>([]);
        }
    }

    private sealed class FakeClipboard : IClipboard { public void SetText(string text) { } }

    [Fact]
    public async Task The_full_check_starts_by_itself_only_on_the_first_launch()
    {
        var dir = Directory.CreateTempSubdirectory("firstcheck-").FullName;
        var marker = Path.Combine(dir, "first-check-started");
        try
        {
            var runs = 0;
            // Its own empty history: with none, the shared default one was read, and another test that had recorded a
            // scan there made this one look like an update (it failed only in the full run).
            var store = new DevStorage.Data.SqliteSnapshotStore(Path.Combine(dir, "history.db"));
            var vm = new MainViewModel(new CountingScanner(), store, new FakeClipboard())
            {
                FirstCheckMarkerPath = marker,
                FirstCheck = () => { runs++; return Task.CompletedTask; }
            };

            await vm.StartFirstCheckIfNewAsync();
            await vm.StartFirstCheckIfNewAsync();

            Assert.Equal(1, runs);
            Assert.True(File.Exists(marker));
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task Someone_updating_who_already_scanned_gets_no_surprise_scan()
    {
        var dir = Directory.CreateTempSubdirectory("firstcheck-").FullName;
        try
        {
            var store = new DevStorage.Data.SqliteSnapshotStore(Path.Combine(dir, "history.db"));
            await store.SaveAsync([], DateTime.UtcNow.AddDays(-3));   // an earlier version recorded a scan
            var runs = 0;
            var vm = new MainViewModel(new CountingScanner(), store, new FakeClipboard())
            {
                FirstCheckMarkerPath = Path.Combine(dir, "first-check-started"),
                FirstCheck = () => { runs++; return Task.CompletedTask; }
            };
            await vm.StartFirstCheckIfNewAsync();
            Assert.Equal(0, runs);
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(dir, true); }
    }

    [Theory]
    [InlineData(6, 0)]
    [InlineData(8, 1)]
    public async Task Coming_back_after_a_week_checks_again_by_itself(int daysSinceLastScan, int expectedRuns)
    {
        var dir = Directory.CreateTempSubdirectory("firstcheck-").FullName;
        try
        {
            var now = new DateTime(2026, 11, 3, 12, 0, 0, DateTimeKind.Utc);
            var marker = Path.Combine(dir, "first-check-started");
            File.WriteAllText(marker, now.AddDays(-30).ToString("o"));   // not the first launch
            var store = new DevStorage.Data.SqliteSnapshotStore(Path.Combine(dir, "history.db"));
            await store.SaveAsync([], now.AddDays(-daysSinceLastScan));
            var runs = 0;
            var vm = new MainViewModel(new CountingScanner(), store, new FakeClipboard())
            {
                FirstCheckMarkerPath = marker,
                UtcNow = () => now,
                FirstCheck = () => { runs++; return Task.CompletedTask; }
            };
            await vm.StartFirstCheckIfNewAsync();
            Assert.Equal(expectedRuns, runs);
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task A_new_user_gets_the_first_check_even_though_the_history_file_already_exists()
    {
        // The window creates history.db on every start; an empty history is still a new user.
        var dir = Directory.CreateTempSubdirectory("firstcheck-").FullName;
        try
        {
            var store = new DevStorage.Data.SqliteSnapshotStore(Path.Combine(dir, "history.db"));
            var runs = 0;
            var vm = new MainViewModel(new CountingScanner(), store, new FakeClipboard())
            {
                FirstCheckMarkerPath = Path.Combine(dir, "first-check-started"),
                FirstCheck = () => { runs++; return Task.CompletedTask; }
            };
            await vm.StartFirstCheckIfNewAsync();
            Assert.Equal(1, runs);
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(dir, true); }
    }
}
