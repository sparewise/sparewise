using DevStorage.Core.Analysis;
using DevStorage.Core.Models;

namespace DevStorage.Tests;

public sealed class NodeModulesAnalyzerTests
{
    private readonly NodeModulesAnalyzer _analyzer = new();

    /// <summary>Creates node_modules/&lt;name&gt; with a manifest and some bulk.</summary>
    private static void AddPackage(
        SandboxDirectory sandbox, string project, string name, string version, int bytes)
    {
        var path = Path.Combine(sandbox.Root, project, "node_modules", name);
        Directory.CreateDirectory(path);

        File.WriteAllText(
            Path.Combine(path, "package.json"),
            $$"""{"name":"{{name}}","version":"{{version}}"}""");

        File.WriteAllBytes(Path.Combine(path, "index.js"), new byte[bytes]);
    }

    private static ProjectArtifact Artifact(SandboxDirectory sandbox, string project) => new()
    {
        ProjectPath = Path.Combine(sandbox.Root, project),
        ArtifactPath = Path.Combine(sandbox.Root, project, "node_modules"),
        ArtifactKind = "node_modules",
        SizeBytes = 0
    };

    [Fact]
    public async Task Finds_the_same_package_version_in_two_projects()
    {
        using var sandbox = new SandboxDirectory();
        AddPackage(sandbox, "a", "lodash", "4.17.21", 10_000);
        AddPackage(sandbox, "b", "lodash", "4.17.21", 10_000);

        var report = await _analyzer.AnalyseAsync([Artifact(sandbox, "a"), Artifact(sandbox, "b")]);

        var duplicate = Assert.Single(report.Duplicates);
        Assert.Equal("lodash", duplicate.Name);
        Assert.Equal(2, duplicate.Copies);

        // Two copies, one worth saving.
        Assert.True(duplicate.RecoverableBytes > 9_000);
    }

    [Fact]
    public async Task Different_versions_are_not_duplicates()
    {
        // Two projects on different majors genuinely need both.
        using var sandbox = new SandboxDirectory();
        AddPackage(sandbox, "a", "react", "18.2.0", 10_000);
        AddPackage(sandbox, "b", "react", "19.0.0", 10_000);

        var report = await _analyzer.AnalyseAsync([Artifact(sandbox, "a"), Artifact(sandbox, "b")]);

        Assert.Empty(report.Duplicates);
    }

    [Fact]
    public async Task Three_copies_report_two_as_recoverable()
    {
        using var sandbox = new SandboxDirectory();
        foreach (var project in new[] { "a", "b", "c" })
            AddPackage(sandbox, project, "chalk", "5.0.0", 20_000);

        var duplicate = Assert.Single(
            (await _analyzer.AnalyseAsync(
                [Artifact(sandbox, "a"), Artifact(sandbox, "b"), Artifact(sandbox, "c")])).Duplicates);

        Assert.Equal(3, duplicate.Copies);
        Assert.True(duplicate.RecoverableBytes > 39_000);
    }

    [Fact]
    public async Task The_saving_uses_the_smallest_copy()
    {
        // An install can carry build output the others lack. Taking the largest
        // would overstate what sharing one copy actually saves.
        using var sandbox = new SandboxDirectory();
        AddPackage(sandbox, "a", "esbuild", "0.20.0", 5_000);
        AddPackage(sandbox, "b", "esbuild", "0.20.0", 50_000);

        var duplicate = Assert.Single(
            (await _analyzer.AnalyseAsync([Artifact(sandbox, "a"), Artifact(sandbox, "b")])).Duplicates);

        Assert.True(duplicate.RecoverableBytes < 10_000,
            $"expected the smaller copy to bound the saving, got {duplicate.RecoverableBytes}");
    }

    [Fact]
    public async Task Handles_scoped_packages()
    {
        using var sandbox = new SandboxDirectory();
        AddPackage(sandbox, "a", Path.Combine("@types", "node"), "20.0.0", 8_000);
        AddPackage(sandbox, "b", Path.Combine("@types", "node"), "20.0.0", 8_000);

        var duplicate = Assert.Single(
            (await _analyzer.AnalyseAsync([Artifact(sandbox, "a"), Artifact(sandbox, "b")])).Duplicates);

        Assert.Equal("@types/node", duplicate.Name);
        Assert.Equal(2, duplicate.Copies);
    }

    [Fact]
    public async Task A_package_without_a_manifest_is_skipped()
    {
        using var sandbox = new SandboxDirectory();
        Directory.CreateDirectory(Path.Combine(sandbox.Root, "a", "node_modules", "broken"));
        Directory.CreateDirectory(Path.Combine(sandbox.Root, "b", "node_modules", "broken"));

        var report = await _analyzer.AnalyseAsync([Artifact(sandbox, "a"), Artifact(sandbox, "b")]);

        Assert.Empty(report.Duplicates);
    }

    [Fact]
    public async Task A_malformed_manifest_does_not_stop_the_analysis()
    {
        using var sandbox = new SandboxDirectory();
        AddPackage(sandbox, "a", "good", "1.0.0", 4_000);
        AddPackage(sandbox, "b", "good", "1.0.0", 4_000);

        var broken = Path.Combine(sandbox.Root, "a", "node_modules", "bad");
        Directory.CreateDirectory(broken);
        File.WriteAllText(Path.Combine(broken, "package.json"), "{ this is not json");

        var report = await _analyzer.AnalyseAsync([Artifact(sandbox, "a"), Artifact(sandbox, "b")]);

        Assert.Single(report.Duplicates);
    }

    [Fact]
    public async Task Ignores_artifacts_that_are_not_node_modules()
    {
        using var sandbox = new SandboxDirectory();
        AddPackage(sandbox, "a", "lodash", "4.17.21", 1_000);

        var venv = Artifact(sandbox, "a") with { ArtifactKind = "venv" };

        var report = await _analyzer.AnalyseAsync([venv]);

        Assert.Equal(0, report.ProjectsExamined);
    }

    [Fact]
    public async Task Honours_cancellation()
    {
        using var sandbox = new SandboxDirectory();
        AddPackage(sandbox, "a", "lodash", "4.17.21", 1_000);

        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => _analyzer.AnalyseAsync([Artifact(sandbox, "a")], null, cts.Token));
    }

    [Fact]
    public async Task Analysis_changes_nothing_on_disk()
    {
        using var sandbox = new SandboxDirectory();
        AddPackage(sandbox, "a", "lodash", "4.17.21", 2_000);
        AddPackage(sandbox, "b", "lodash", "4.17.21", 2_000);

        var before = Directory.GetFiles(sandbox.Root, "*", SearchOption.AllDirectories)
            .Select(f => (f, File.GetLastWriteTimeUtc(f))).Order().ToList();

        await _analyzer.AnalyseAsync([Artifact(sandbox, "a"), Artifact(sandbox, "b")]);

        var after = Directory.GetFiles(sandbox.Root, "*", SearchOption.AllDirectories)
            .Select(f => (f, File.GetLastWriteTimeUtc(f))).Order().ToList();

        Assert.Equal(before, after);
    }

    [Fact]
    public async Task A_scoped_package_is_not_the_package_of_the_same_short_name()
    {
        using var sandbox = new SandboxDirectory();
        AddPackage(sandbox, "a", "node", "20.1.0", 10_000);
        AddPackage(sandbox, "b", Path.Combine("@types", "node"), "20.1.0", 10_000);

        var report = await _analyzer.AnalyseAsync([Artifact(sandbox, "a"), Artifact(sandbox, "b")]);

        Assert.Empty(report.Duplicates);
    }

    [Fact]
    public async Task Projects_pnpm_manages_are_already_shared_and_not_counted()
    {
        using var sandbox = new SandboxDirectory();
        AddPackage(sandbox, "a", "lodash", "4.17.21", 10_000);
        AddPackage(sandbox, "b", "lodash", "4.17.21", 10_000);
        Directory.CreateDirectory(Path.Combine(sandbox.Root, "b", "node_modules", ".pnpm"));

        var report = await _analyzer.AnalyseAsync([Artifact(sandbox, "a"), Artifact(sandbox, "b")]);

        Assert.Empty(report.Duplicates);
        Assert.Equal(1, report.AlreadyShared);
        Assert.Equal(1, report.ProjectsExamined);
    }
}
