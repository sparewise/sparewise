using DevStorage.App;
using DevStorage.App.ViewModels;
using DevStorage.Core.Models;
using DevStorage.Core.Reporting;
using DevStorage.Core.Scanning;
using DevStorage.Data;

namespace DevStorage.Tests;

/// <summary>The answer card and storage map at the top of the window.</summary>
public sealed class OverviewPanelTests
{
    private sealed class FakeClipboard : IClipboard { public void SetText(string text) { } }

    private sealed class FakeScanner(params ScanResult[] results) : IKnownLocationScanner
    {
        public Task<IReadOnlyList<ScanResult>> ScanAsync(IProgress<ScanProgress>? progress = null, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<ScanResult>>(results);
    }

    private static ScanResult Result(string locationId, long size) => new()
    {
        LocationId = locationId,
        DisplayName = locationId,
        Category = ArtifactCategory.PackageCache,
        ResolvedPath = @"C:\fake\" + locationId,
        Exists = true,
        SizeBytes = size,
        FileCount = 5
    };

    private static async Task<MainViewModel> ScannedAsync(SandboxDirectory s, params ScanResult[] results)
    {
        var vm = new MainViewModel(new FakeScanner(results), new SqliteSnapshotStore(Path.Combine(s.Root, "h.db")), new FakeClipboard());
        await vm.ScanCommand.ExecuteAsync(null);
        return vm;
    }

    [Fact]
    public void Before_a_scan_there_is_no_answer_and_no_map()
    {
        using var s = new SandboxDirectory();
        var vm = new MainViewModel(new FakeScanner(), new SqliteSnapshotStore(Path.Combine(s.Root, "h.db")), new FakeClipboard());

        vm.SetMapSize(800, 110);

        Assert.False(vm.HasOverview);
        Assert.Empty(vm.MapTiles);
    }

    [Fact]
    public async Task The_answer_matches_what_the_rows_allow_to_be_deleted()
    {
        using var s = new SandboxDirectory();
        var vm = await ScannedAsync(s, Result("npm-cache", 3 * 1024), Result("ollama-models", 5 * 1024));

        var safe = vm.Rows.Where(r => r.CanDelete).Sum(r => r.SizeBytes);

        Assert.True(vm.HasOverview);
        Assert.Equal(safe * 100.0 / (8 * 1024), vm.HeroSafePercent, 6);
        var own = NestedSizes.Exclusive(vm.Rows.Select(r => (r.ResolvedPath, r.SizeBytes)).ToList());
        var expected = HeroSummary.Build(vm.Rows.Select((r, i) => (own[i], r.CanDelete)));
        Assert.Equal(expected.Headline, vm.HeroHeadline);
        Assert.Equal(expected.Detail, vm.HeroDetail);
    }

    [Fact]
    public async Task The_map_has_one_tile_per_row_and_follows_the_window_size()
    {
        using var s = new SandboxDirectory();
        var vm = await ScannedAsync(s, Result("npm-cache", 3000), Result("pip-cache", 1000));

        vm.SetMapSize(800, 110);
        Assert.Equal(2, vm.MapTiles.Count);
        Assert.All(vm.MapTiles, t => Assert.True(t.X + t.Width <= 800 && t.Y + t.Height <= 110));

        vm.SetMapSize(400, 110);
        Assert.All(vm.MapTiles, t => Assert.True(t.X + t.Width <= 400));
    }

    [Fact]
    public async Task Choosing_a_tile_opens_its_row_every_time()
    {
        using var s = new SandboxDirectory();
        var vm = await ScannedAsync(s, Result("npm-cache", 3000), Result("pip-cache", 1000));
        var focused = new List<string?>();
        vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(MainViewModel.FocusedRow)) focused.Add(vm.FocusedRow?.LocationId); };

        vm.ShowMapTileCommand.Execute("pip-cache");
        vm.ShowMapTileCommand.Execute("pip-cache");

        var row = vm.Rows.Single(r => r.LocationId == "pip-cache");
        Assert.True(row.IsExpanded);
        Assert.Equal(2, focused.Count(id => id == "pip-cache"));
    }

    [Fact]
    public async Task Rows_carry_a_size_bar_against_the_largest_and_chips_in_words()
    {
        using var s = new SandboxDirectory();
        var vm = await ScannedAsync(s, Result("npm-cache", 4000), Result("gradle-cache", 1000));

        var npm = vm.Rows.Single(r => r.LocationId == "npm-cache");
        var gradle = vm.Rows.Single(r => r.LocationId == "gradle-cache");

        Assert.Equal(100, npm.SizeShare, 6);
        Assert.Equal(25, gradle.SizeShare, 6);
        Assert.Equal(npm.CanDelete ? "Rebuilds itself" : "Remove with its app", npm.SafetyChip);
        Assert.Equal("Cleans itself", gradle.SelfCleaningChip);
        Assert.Equal("Never cleans itself", npm.SelfCleaningChip);
    }
}
