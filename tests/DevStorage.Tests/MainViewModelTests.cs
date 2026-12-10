using DevStorage.App;
using DevStorage.App.ViewModels;
using DevStorage.Core.History;
using DevStorage.Core.Models;
using DevStorage.Core.Scanning;
using DevStorage.Data;

namespace DevStorage.Tests;

public sealed class MainViewModelTests
{
    private sealed class FakeClipboard : IClipboard
    {
        public List<string> Copied { get; } = [];
        public void SetText(string text) => Copied.Add(text);
    }

    private sealed class FakeScanner(params ScanResult[] results) : IKnownLocationScanner
    {
        public Task<IReadOnlyList<ScanResult>> ScanAsync(
            IProgress<ScanProgress>? progress = null, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report(new ScanProgress("fake", results.Length, results.Length));
            return Task.FromResult<IReadOnlyList<ScanResult>>(results);
        }
    }

    /// <summary>Uses a real known-location id so the row survives the lookup.</summary>
    private static ScanResult Result(string locationId, long size) => new()
    {
        LocationId = locationId,
        DisplayName = locationId,
        Category = ArtifactCategory.PackageCache,
        ResolvedPath = @"C:\fake\" + locationId,
        Exists = true,
        SizeBytes = size,
        FileCount = 5,
        LastWriteUtc = DateTime.UtcNow.AddDays(-10)
    };

    private static SqliteSnapshotStore StoreIn(SandboxDirectory sandbox) =>
        new(Path.Combine(sandbox.Root, "vm-history.db"));

    [Fact]
    public async Task Scan_populates_rows_and_total()
    {
        using var sandbox = new SandboxDirectory();

        var vm = new MainViewModel(
            new FakeScanner(Result("npm-cache", 2048), Result("pip-cache", 1024)),
            StoreIn(sandbox),
            new FakeClipboard());

        await vm.ScanCommand.ExecuteAsync(null);

        Assert.Equal(2, vm.Rows.Count);
        Assert.Equal("3.0 KB", vm.TotalFound);
        Assert.False(vm.IsScanning);
    }

    [Fact]
    public async Task Locations_that_are_not_installed_are_not_shown()
    {
        using var sandbox = new SandboxDirectory();

        var absent = Result("npm-cache", 0) with { Exists = false };
        var vm = new MainViewModel(new FakeScanner(absent), StoreIn(sandbox), new FakeClipboard());

        await vm.ScanCommand.ExecuteAsync(null);

        Assert.Empty(vm.Rows);
    }

    [Fact]
    public async Task First_scan_reports_that_history_has_started()
    {
        using var sandbox = new SandboxDirectory();

        var vm = new MainViewModel(
            new FakeScanner(Result("npm-cache", 100)), StoreIn(sandbox), new FakeClipboard());

        await vm.ScanCommand.ExecuteAsync(null);

        Assert.Contains("First scan", vm.ChangeSummary);
        Assert.Empty(vm.Changes);
    }

    [Fact]
    public async Task Second_scan_compares_against_the_first_not_against_itself()
    {
        // The ordering bug this guards against looks exactly like a working
        // feature: every scan would report zero change.
        using var sandbox = new SandboxDirectory();
        var store = StoreIn(sandbox);

        var first = new MainViewModel(
            new FakeScanner(Result("npm-cache", 1_000)), store, new FakeClipboard());
        await first.ScanCommand.ExecuteAsync(null);

        var second = new MainViewModel(
            new FakeScanner(Result("npm-cache", 5_000)), store, new FakeClipboard());
        await second.ScanCommand.ExecuteAsync(null);

        var change = Assert.Single(second.Changes);
        Assert.Equal("+3.9 KB", change.Change);
        Assert.Contains("Since", second.ChangeSummary);
    }

    [Fact]
    public async Task A_location_that_fills_up_is_labelled_new()
    {
        using var sandbox = new SandboxDirectory();
        var store = StoreIn(sandbox);

        // Watched from the first scan, empty then, populated now.
        var empty = Result("ollama-models", 0) with { Exists = false };

        await new MainViewModel(
            new FakeScanner(Result("npm-cache", 1_000), empty), store, new FakeClipboard())
            .ScanCommand.ExecuteAsync(null);

        var second = new MainViewModel(
            new FakeScanner(Result("npm-cache", 1_000), Result("ollama-models", 9_000)),
            store, new FakeClipboard());
        await second.ScanCommand.ExecuteAsync(null);

        Assert.Equal("new", second.Changes.Single(c => c.DisplayName == "ollama-models").Note);
    }

    [Fact]
    public async Task A_newly_tracked_location_is_not_reported_as_growth()
    {
        // What happens when the location table gains a row between releases.
        using var sandbox = new SandboxDirectory();
        var store = StoreIn(sandbox);

        await new MainViewModel(
            new FakeScanner(Result("npm-cache", 1_000)), store, new FakeClipboard())
            .ScanCommand.ExecuteAsync(null);

        var second = new MainViewModel(
            new FakeScanner(Result("npm-cache", 1_000), Result("uv-cache", 4_900_000)),
            store, new FakeClipboard());
        await second.ScanCommand.ExecuteAsync(null);

        Assert.DoesNotContain(second.Changes, c => c.DisplayName == "uv-cache");
        Assert.Contains("Now tracking 1 new location", second.ChangeSummary);
    }

    [Fact]
    public async Task Scanning_twice_with_no_change_says_so()
    {
        using var sandbox = new SandboxDirectory();
        var store = StoreIn(sandbox);

        await new MainViewModel(new FakeScanner(Result("npm-cache", 500)), store, new FakeClipboard())
            .ScanCommand.ExecuteAsync(null);

        var second = new MainViewModel(
            new FakeScanner(Result("npm-cache", 500)), store, new FakeClipboard());
        await second.ScanCommand.ExecuteAsync(null);

        Assert.Empty(second.Changes);
        Assert.Contains("Nothing changed", second.ChangeSummary);
    }

    [Fact]
    public void Copy_puts_text_on_the_clipboard_and_ignores_blanks()
    {
        var clipboard = new FakeClipboard();
        var vm = new MainViewModel(new FakeScanner(), null, clipboard);

        vm.CopyTextCommand.Execute("npm cache clean --force");
        vm.CopyTextCommand.Execute("   ");
        vm.CopyTextCommand.Execute(null);

        Assert.Equal(["npm cache clean --force"], clipboard.Copied);
    }

    [Fact]
    public async Task A_failing_history_store_does_not_fail_the_scan()
    {
        // History is a bonus; the scan is the product.
        var vm = new MainViewModel(
            new FakeScanner(Result("npm-cache", 777)), new ThrowingStore(), new FakeClipboard());

        await vm.ScanCommand.ExecuteAsync(null);

        Assert.Single(vm.Rows);
        Assert.Contains("Found 1 location in", vm.StatusText);
    }

    private sealed class FakeFileSaver(string? path) : IFileSaver
    {
        public string? PickSavePath(string suggestedName) => path;
    }

    [Fact]
    public void Export_is_unavailable_before_a_scan_has_run()
    {
        var vm = new MainViewModel(new FakeScanner(), null, new FakeClipboard());

        Assert.False(vm.CanExport);
        Assert.False(vm.ExportCommand.CanExecute(null));
    }

    [Fact]
    public async Task Export_writes_a_report_for_the_last_scan()
    {
        using var sandbox = new SandboxDirectory();
        var target = Path.Combine(sandbox.Root, "report.md");

        var vm = new MainViewModel(
            new FakeScanner(Result("ollama-models", 5_000)), StoreIn(sandbox), new FakeClipboard(),
            null, null, new FakeFileSaver(target));

        await vm.ScanCommand.ExecuteAsync(null);
        Assert.True(vm.CanExport);

        vm.ExportCommand.Execute(null);

        Assert.True(File.Exists(target));
        Assert.Contains("ollama-models", await File.ReadAllTextAsync(target));
        Assert.Contains("Report saved", vm.StatusText);
    }

    [Fact]
    public async Task Cancelling_the_save_dialog_writes_nothing()
    {
        using var sandbox = new SandboxDirectory();

        var vm = new MainViewModel(
            new FakeScanner(Result("npm-cache", 100)), StoreIn(sandbox), new FakeClipboard(),
            null, null, new FakeFileSaver(null));

        await vm.ScanCommand.ExecuteAsync(null);
        vm.ExportCommand.Execute(null);

        Assert.Empty(Directory.GetFiles(sandbox.Root, "*.md"));
    }

    [Fact]
    public async Task An_unwritable_destination_reports_rather_than_crashes()
    {
        using var sandbox = new SandboxDirectory();

        // A directory path is never writable as a file.
        var vm = new MainViewModel(
            new FakeScanner(Result("npm-cache", 100)), StoreIn(sandbox), new FakeClipboard(),
            null, null, new FakeFileSaver(sandbox.Root));

        await vm.ScanCommand.ExecuteAsync(null);
        vm.ExportCommand.Execute(null);

        Assert.Contains("Could not write", vm.StatusText);
    }

    private sealed class ThrowingStore : ISnapshotStore
    {
        public Task<long> SaveAsync(
            IReadOnlyList<ScanResult> r, DateTime t, DriveCapacity? drive = null,
            CancellationToken ct = default)
            => throw new IOException("disk on fire");

        public Task<Snapshot?> GetLatestAsync(CancellationToken ct = default)
            => Task.FromResult<Snapshot?>(null);

        public Task<Snapshot?> GetNearestBeforeAsync(DateTime i, CancellationToken ct = default)
            => Task.FromResult<Snapshot?>(null);

        public Task<IReadOnlyList<Snapshot>> GetAllAsync(CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<Snapshot>>([]);
    }
}
