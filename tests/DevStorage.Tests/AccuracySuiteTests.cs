using System.Text.Json;
using DevStorage.Core.Advice;
using DevStorage.Core.Cleanup;
using DevStorage.Core.Engine;
using DevStorage.Core.Models;
using DevStorage.Core.Reporting;
using DevStorage.Core.Scanning;

namespace DevStorage.Tests;

/// <summary>
/// Every number a person or an agent reads, checked against a drive whose sizes are known to the byte. The layout holds
/// the cases that once slipped past every other test:
/// <list type="bullet">
/// <item>Temp rebuilds by itself but is never removed whole (only its week-old files go): it was suggested and totalled
/// at its whole size, 15 GB where 0.7 GB could go.</item>
/// <item>Chocolatey's cache is listed on its own and lies inside Temp: its bytes were counted twice.</item>
/// <item>The pnpm store's own command keeps what projects use: its size is at most what goes.</item>
/// <item>AI models are the person's decision: never "safe".</item>
/// </list>
/// </summary>
public sealed class AccuracySuiteTests : IDisposable
{
    private const long MiB = 1L << 20;

    private readonly SandboxDirectory _drive = new();
    private readonly IReadOnlyList<ArtifactLocation> _locations;
    private IReadOnlyList<ScanResult> _results = [];

    // Sizes on the fake drive.
    private const long TempOwn = 7 * MiB, Chocolatey = 3 * MiB, Npm = 5 * MiB, Pnpm = 4 * MiB, Models = 11 * MiB;
    private const long Temp = TempOwn + Chocolatey;                       // what Temp measures, Chocolatey included
    private const long Found = TempOwn + Chocolatey + Npm + Pnpm + Models; // every byte once
    private const long Deletable = Chocolatey + Npm + Pnpm;               // what the delete rules allow

    public AccuracySuiteTests()
    {
        var temp = Folder("Temp");
        Fill(temp, TempOwn);
        Fill(Path.Combine(temp, "chocolatey"), Chocolatey);
        Fill(Folder("npm-cache"), Npm);
        Fill(Folder("pnpm-store"), Pnpm);
        Fill(Folder("models"), Models);

        _locations =
        [
            Location("windows-temp", temp, ArtifactCategory.PackageCache, regenerates: true, "Get-ChildItem $env:TEMP ... AddDays(-7)"),
            Location("chocolatey-cache", Path.Combine(temp, "chocolatey"), ArtifactCategory.PackageCache, regenerates: true, null),
            Location("npm-cache", Folder("npm-cache"), ArtifactCategory.PackageCache, regenerates: true, "npm cache clean --force"),
            Location("pnpm-store", Folder("pnpm-store"), ArtifactCategory.PackageCache, regenerates: true, "pnpm store prune"),
            Location("ollama-models", Folder("models"), ArtifactCategory.AiModels, regenerates: false, null),
        ];
    }

    public void Dispose() => _drive.Dispose();

    private string Folder(string name) => Path.Combine(_drive.Root, name);

    private static void Fill(string folder, long bytes)
    {
        Directory.CreateDirectory(folder);
        // Whole MiB files: the sizer counts logical length, so the expected numbers are exact.
        for (var i = 0; i < bytes / MiB; i++) File.WriteAllBytes(Path.Combine(folder, $"f{i}.bin"), new byte[MiB]);
    }

    private static ArtifactLocation Location(string id, string path, ArtifactCategory category, bool regenerates, string? command) =>
        new(id, id, category, path, CleanupCommand: command, RegeneratesAutomatically: regenerates);

    private async Task<IReadOnlyList<ScanResult>> ScanAsync() =>
        _results = await new KnownLocationScanner(_locations, sizer: new DirectorySizer()).ScanAsync();

    private ScanResult Result(string id) => _results.Single(r => r.LocationId == id);

    [Fact]
    public async Task Each_location_measures_exactly_what_is_on_disk()
    {
        await ScanAsync();
        Assert.Equal(Temp, Result("windows-temp").SizeBytes);
        Assert.Equal(Chocolatey, Result("chocolatey-cache").SizeBytes);
        Assert.Equal(Npm, Result("npm-cache").SizeBytes);
        Assert.Equal(Pnpm, Result("pnpm-store").SizeBytes);
        Assert.Equal(Models, Result("ollama-models").SizeBytes);
    }

    [Fact]
    public async Task The_delete_rules_offer_exactly_the_caches_and_never_Temp_whole_or_models()
    {
        await ScanAsync();
        var offered = _results.Where(r => CleanupSafety.Evaluate(_locations.Single(l => l.Id == r.LocationId), r.ResolvedPath).CanDelete)
            .Select(r => r.LocationId).OrderBy(x => x).ToList();
        Assert.Equal(["chocolatey-cache", "npm-cache", "pnpm-store"], offered);
    }

    [Fact]
    public async Task The_scan_json_totals_say_what_can_be_freed()
    {
        await ScanAsync();
        var json = MachineReport.Build(_results, _locations, [], LastAccessAvailability.Unknown, DateTime.UtcNow, TimeSpan.Zero, "test");
        using var doc = JsonDocument.Parse(json);
        var totals = doc.RootElement.GetProperty("totals");
        Assert.Equal(Deletable, totals.GetProperty("deletableBytes").GetInt64());
    }

    [Fact]
    public async Task The_overview_counts_every_byte_once_and_safe_is_exactly_the_deletable_caches()
    {
        await ScanAsync();
        var drive = new DriveCapacity { Name = "T:\\", TotalBytes = 1000 * MiB, FreeBytes = 400 * MiB };
        var overview = StorageOverview.Build(drive, _results, _locations);

        Assert.Equal(Deletable, overview.Bytes(OverviewPart.SafeToClear));
        Assert.Equal(Models, overview.Bytes(OverviewPart.AiModels));
        // The parts of what was found add up to the found bytes once each: Chocolatey is not counted inside Temp again.
        var foundParts = overview.Slices.Where(s => s.Part is not (OverviewPart.Free or OverviewPart.WindowsAppsAndFiles)).Sum(s => s.Bytes);
        Assert.Equal(Found, foundParts);
        // And the whole ring is the drive.
        Assert.Equal(drive.TotalBytes, overview.Slices.Sum(s => s.Bytes));
    }

    [Fact]
    public async Task Homes_headline_total_counts_nested_folders_once()
    {
        await ScanAsync();
        var rows = _results.Select(r => (r.ResolvedPath, r.SizeBytes, CanDelete: CleanupSafety.Evaluate(_locations.Single(l => l.Id == r.LocationId), r.ResolvedPath).CanDelete)).ToList();
        var own = NestedSizes.Exclusive(rows.Select(r => (r.ResolvedPath, r.SizeBytes)).ToList());
        var hero = HeroSummary.Build(rows.Select((r, i) => (own[i], r.CanDelete)));

        Assert.Equal(Found, hero.TotalBytes);
        Assert.Equal(Deletable, hero.SafeBytes);
    }

    [Fact]
    public async Task Suggestions_never_promise_more_than_their_command_frees()
    {
        await ScanAsync();
        // Suggestions start at 512 MB; the measured MiB become GiB here (measuring itself is the first test).
        var scaled = _results.Select(r => r with { SizeBytes = r.SizeBytes * 1024 }).ToList();
        var plan = ActionPlanner.Plan(scaled, _locations, []);

        Assert.DoesNotContain(plan, a => a.Title.Contains("windows-temp"));
        Assert.DoesNotContain(plan, a => a.Title.Contains("ollama-models"));
        var npm = Assert.Single(plan, a => a.Title.Contains("npm-cache"));
        Assert.Equal(Npm * 1024, npm.RecoverableBytes);
        Assert.Equal(Certainty.Measured, npm.Certainty);
        var pnpm = Assert.Single(plan, a => a.Title.Contains("pnpm-store"));
        Assert.Equal(Certainty.Estimated, pnpm.Certainty);   // "up to": pnpm store prune keeps what projects use
    }

    [Fact]
    public async Task A_free_space_plan_only_takes_deletable_caches_and_adds_up()
    {
        await ScanAsync();
        _drive.AgeAll(TimeSpan.FromDays(120));
        await ScanAsync();
        var items = ItemBuilder.Build(_results, _locations);
        var plan = Planner.FreeBytes(items, 6 * MiB, Path.Combine(_drive.Root, "undo"));

        Assert.NotEmpty(plan.Steps);
        Assert.All(plan.Steps, s => Assert.Contains(s.ItemId, new[] { "chocolatey-cache", "npm-cache", "pnpm-store" }));
        Assert.Equal(plan.Steps.Sum(s => s.Bytes), plan.TotalBytes);
        Assert.True(plan.TotalBytes >= 6 * MiB, $"planned {plan.TotalBytes} for a 6 MiB goal");
    }
}
