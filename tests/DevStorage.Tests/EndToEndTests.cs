using DevStorage.Core.History;
using DevStorage.Core.Locations;
using DevStorage.Core.Models;
using DevStorage.Core.Scanning;
using DevStorage.Data;

namespace DevStorage.Tests;

/// <summary>
/// Full pipeline against a fabricated home directory: resolve paths, scan, size,
/// build cleanup commands, persist a snapshot, scan again, diff.
///
/// Everything happens inside a SandboxDirectory. The real user profile is never
/// resolved, read, or written.
/// </summary>
public sealed class EndToEndTests
{
    /// <summary>Mirrors the shape of the real table, with paths under the sandbox.</summary>
    private static ArtifactLocation[] FakeLocations() =>
    [
        new("npm-cache", "npm cache", ArtifactCategory.PackageCache,
            @"%Home%\AppData\Local\npm-cache",
            CleanupCommand: "npm cache clean --force", RegeneratesAutomatically: true),

        new("ollama-models", "Ollama models", ArtifactCategory.AiModels,
            @"%Home%\.ollama\models",
            CleanupCommand: "ollama list", RegeneratesAutomatically: false),

        new("gradle-cache", "Gradle cache", ArtifactCategory.PackageCache,
            @"%Home%\.gradle\caches",
            CleanupCommand: null, RegeneratesAutomatically: true),

        new("wsl-vhdx", "WSL virtual disks", ArtifactCategory.Containers,
            @"%Home%\AppData\Local\Packages",
            CleanupCommand: null, RegeneratesAutomatically: false),

        new("not-installed", "Absent tool", ArtifactCategory.IdeCache,
            @"%Home%\.nothing-here"),
    ];

    [Fact]
    public async Task Scan_explain_persist_rescan_and_diff()
    {
        using var sandbox = new SandboxDirectory();

        // ---- Arrange: a fake machine with four tools installed ---------------
        sandbox.CreateFile(Path.Combine("AppData", "Local", "npm-cache", "a.tgz"), 3_000);
        sandbox.CreateFile(Path.Combine(".ollama", "models", "llama.bin"), 10_000);
        sandbox.CreateFile(Path.Combine(".gradle", "caches", "jar.bin"), 2_000);
        sandbox.CreateFile(Path.Combine("AppData", "Local", "Packages", "ext4.vhdx"), 5_000);

        var locations = FakeLocations();
        var resolver = new PathResolver(name => name == "Home" ? sandbox.Root : null);
        var scanner = new KnownLocationScanner(locations, resolver);
        var store = new SqliteSnapshotStore(Path.Combine(sandbox.Root, "e2e.db"));

        // ---- Act 1: first scan ----------------------------------------------
        var progressReports = new List<ScanProgress>();
        var first = await scanner.ScanAsync(new Progress<ScanProgress>(progressReports.Add));

        // ---- Assert: sizes, ordering, and the absent tool --------------------
        Assert.Equal(20_000, first.Where(r => r.Exists).Sum(r => r.SizeBytes));
        Assert.Equal("ollama-models", first[0].LocationId);
        Assert.False(first.Single(r => r.LocationId == "not-installed").Exists);

        // ---- Assert: cleanup commands follow the §7.1 rules ------------------
        var commandFor = first
            .Where(r => r.Exists)
            .ToDictionary(
                r => r.LocationId,
                r => CleanupCommandBuilder.For(
                    locations.Single(l => l.Id == r.LocationId), r.ResolvedPath));

        Assert.Equal("npm cache clean --force", commandFor["npm-cache"]!.Command);
        Assert.Equal("ollama list", commandFor["ollama-models"]!.Command);

        // No native command, but it regenerates, so a quoted absolute rmdir.
        var gradle = commandFor["gradle-cache"]!.Command;
        Assert.StartsWith(OperatingSystem.IsWindows() ? "rmdir /s /q " : "rm -rf ", gradle);
        Assert.Contains(sandbox.Root, gradle);
        Assert.DoesNotContain("%", gradle);

        // A virtual disk is not a cache: no command at all.
        Assert.Null(commandFor["wsl-vhdx"]);

        // ---- Act 2: persist, then simulate a week of drift -------------------
        var lastWeek = DateTime.UtcNow.AddDays(-7);
        await store.SaveAsync(first, lastWeek);

        // Ollama grows, gradle is cleared by the user, a new tool appears.
        sandbox.CreateFile(Path.Combine(".ollama", "models", "mistral.bin"), 8_000);
        Directory.Delete(Path.Combine(sandbox.Root, ".gradle", "caches"), recursive: true);
        sandbox.CreateFile(Path.Combine(".nothing-here", "now-it-is.bin"), 1_000);

        var second = await scanner.ScanAsync();
        await store.SaveAsync(second, DateTime.UtcNow);

        // ---- Assert: the diff tells the true story ---------------------------
        var previous = await store.GetNearestBeforeAsync(lastWeek);
        var current = await store.GetLatestAsync();
        var delta = SnapshotDiffer.Compare(previous!, current!);

        Assert.Equal(7_000, delta.TotalDeltaBytes); // +8,000 -2,000 +1,000

        var ollama = delta.Locations.Single(l => l.LocationId == "ollama-models");
        Assert.Equal(DeltaKind.Grew, ollama.Kind);
        Assert.Equal(8_000, ollama.DeltaBytes);

        Assert.Equal(DeltaKind.Disappeared,
            delta.Locations.Single(l => l.LocationId == "gradle-cache").Kind);

        Assert.Equal(DeltaKind.Appeared,
            delta.Locations.Single(l => l.LocationId == "not-installed").Kind);

        // npm did not move, so it is not part of the story.
        Assert.DoesNotContain(delta.Changed, l => l.LocationId == "npm-cache");

        // ---- Assert: progress was reported for every location ----------------
        Assert.All(progressReports, p => Assert.Equal(locations.Length, p.Total));

        // ---- Assert: the pipeline deleted nothing of its own -----------------
        Assert.True(File.Exists(Path.Combine(sandbox.Root, ".ollama", "models", "llama.bin")));
        Assert.True(File.Exists(Path.Combine(sandbox.Root, "AppData", "Local", "npm-cache", "a.tgz")));
    }

    [Fact]
    public async Task Project_artifacts_and_known_locations_compose_without_overlap()
    {
        using var sandbox = new SandboxDirectory();

        sandbox.CreateFile(Path.Combine("home", ".ollama", "models", "m.bin"), 10_000);
        sandbox.CreateFile(Path.Combine("projects", "App", "node_modules", "d.js"), 4_000);
        sandbox.CreateFile(Path.Combine("projects", "Api", "node_modules", "d.js"), 6_000);

        var knownScanner = new KnownLocationScanner(
            [new ArtifactLocation("ollama-models", "Ollama models", ArtifactCategory.AiModels,
                @"%Home%\.ollama\models")],
            new PathResolver(n => n == "Home" ? Path.Combine(sandbox.Root, "home") : null));

        var known = await knownScanner.ScanAsync();
        var projects = await new ProjectScanner(new DevStorage.Core.Scanning.DirectorySizer()).ScanAsync(Path.Combine(sandbox.Root, "projects"));

        Assert.Equal(10_000, known.Single().SizeBytes);
        Assert.Equal(2, projects.Count);
        Assert.Equal(10_000, projects.Sum(p => p.SizeBytes));

        // The two scanners cover disjoint trees, so a combined total is honest.
        Assert.Equal(20_000, known.Sum(k => k.SizeBytes) + projects.Sum(p => p.SizeBytes));
    }

    [Fact]
    public void The_real_known_location_table_is_internally_consistent()
    {
        foreach (var location in EveryTable.Rows)
        {
            Assert.False(string.IsNullOrWhiteSpace(location.DisplayName), location.Id);
            Assert.Contains("%", location.PathTemplate);

            // AI model directories must never be offered a blanket delete.
            if (location.Category == ArtifactCategory.AiModels)
                Assert.False(location.RegeneratesAutomatically, location.Id);
        }
    }
}
