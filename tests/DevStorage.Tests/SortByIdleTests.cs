using DevStorage.App;
using DevStorage.App.ViewModels;
using DevStorage.Core.Models;
using DevStorage.Core.Scanning;
using DevStorage.Data;

namespace DevStorage.Tests;

/// <summary>
/// The "longest unused first" ordering. It must follow the same date the row
/// label shows, or the list would contradict itself.
/// </summary>
public sealed class SortByIdleTests
{
    private sealed class FakeClipboard : IClipboard
    {
        public void SetText(string text) { }
    }

    private sealed class FakeScanner(params ScanResult[] results) : IKnownLocationScanner
    {
        public Task<IReadOnlyList<ScanResult>> ScanAsync(
            IProgress<ScanProgress>? progress = null, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<ScanResult>>(results);
    }

    // Write times only, so the expected order holds whether or not this machine
    // records access times: both paths fall back to the write time here.
    private static ScanResult Result(string id, long size, DateTime? written) => new()
    {
        LocationId = id,
        DisplayName = id,
        Category = ArtifactCategory.PackageCache,
        ResolvedPath = Path.Combine(Path.GetTempPath(), id),
        Exists = true,
        SizeBytes = size,
        FileCount = 1,
        LastWriteUtc = written
    };

    private static async Task<MainViewModel> ScannedAsync(SandboxDirectory sandbox)
    {
        var now = DateTime.UtcNow;

        var vm = new MainViewModel(
            new FakeScanner(
                Result("npm-cache", 3_000, now.AddDays(-2)),
                Result("pip-cache", 1_000, now.AddDays(-400)),
                Result("uv-cache", 2_000, null),
                Result("yarn-cache", 500, now.AddDays(-40))),
            new SqliteSnapshotStore(Path.Combine(sandbox.Root, "h.db")),
            new FakeClipboard());

        await vm.ScanCommand.ExecuteAsync(null);
        return vm;
    }

    [Fact]
    public async Task Largest_first_is_the_default()
    {
        using var sandbox = new SandboxDirectory();
        var vm = await ScannedAsync(sandbox);

        Assert.False(vm.SortByIdle);
        Assert.Equal(["npm-cache", "uv-cache", "pip-cache", "yarn-cache"],
            vm.Rows.Select(r => r.DisplayName));
    }

    [Fact]
    public async Task Idle_sort_puts_the_oldest_first_and_undated_rows_last()
    {
        using var sandbox = new SandboxDirectory();
        var vm = await ScannedAsync(sandbox);

        vm.SortByIdle = true;

        // An unknown age is not an old one, so the undated row goes last.
        Assert.Equal(["pip-cache", "yarn-cache", "npm-cache", "uv-cache"],
            vm.Rows.Select(r => r.DisplayName));

        vm.SortByIdle = false;

        Assert.Equal(["npm-cache", "uv-cache", "pip-cache", "yarn-cache"],
            vm.Rows.Select(r => r.DisplayName));
    }

    [Fact]
    public void The_sort_date_is_the_label_date()
    {
        var now = DateTime.UtcNow;
        var accessed = now.AddDays(-100);
        var written = now.AddDays(-10);

        foreach (var availability in Enum.GetValues<LastAccessAvailability>())
        {
            var (when, isUsage) = LastAccessTracking.EffectiveTimestamp(accessed, written, availability);
            var label = LastAccessTracking.DescribeUsage(accessed, written, availability, now);

            // Enabled: the later of read and write, as "used". Otherwise only the
            // write time, as "modified".
            Assert.Equal(written, when);
            Assert.StartsWith(isUsage ? "used" : "modified", label);
            Assert.Equal(availability == LastAccessAvailability.Enabled, isUsage);
        }
    }
}
