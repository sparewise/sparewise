using DevStorage.Core.Analysis;
using DevStorage.Core.Models;

namespace DevStorage.Tests;

public sealed class PythonEnvironmentAnalyzerTests
{
    private readonly PythonEnvironmentAnalyzer _analyzer = new();

    /// <summary>Creates venv/Lib/site-packages/&lt;name&gt;-&lt;version&gt;.dist-info with a RECORD.</summary>
    private static void AddDistribution(
        SandboxDirectory sandbox, string project, string name, string version, long bytes)
    {
        var distInfo = Path.Combine(
            sandbox.Root, project, "venv", "Lib", "site-packages", $"{name}-{version}.dist-info");

        Directory.CreateDirectory(distInfo);

        // RECORD is path,hash,size. Two rows, plus a directory row with no size
        // and the RECORD line itself, which real files also contain.
        File.WriteAllLines(Path.Combine(distInfo, "RECORD"),
        [
            $"{name}/__init__.py,sha256=abc,{bytes / 2}",
            $"{name}/core.py,sha256=def,{bytes - bytes / 2}",
            $"{name}/,,",
            $"{name}-{version}.dist-info/RECORD,,"
        ]);
    }

    private static ProjectArtifact Environment(SandboxDirectory sandbox, string project) => new()
    {
        ProjectPath = Path.Combine(sandbox.Root, project),
        ArtifactPath = Path.Combine(sandbox.Root, project, "venv"),
        ArtifactKind = "venv",
        SizeBytes = 0
    };

    [Fact]
    public async Task Finds_the_same_distribution_in_two_environments()
    {
        using var sandbox = new SandboxDirectory();
        AddDistribution(sandbox, "a", "numpy", "1.26.4", 40_000_000);
        AddDistribution(sandbox, "b", "numpy", "1.26.4", 40_000_000);

        var report = await _analyzer.AnalyseAsync(
            [Environment(sandbox, "a"), Environment(sandbox, "b")]);

        var duplicate = Assert.Single(report.Duplicates);
        Assert.Equal("numpy", duplicate.Name);
        Assert.Equal(2, duplicate.Copies);
        Assert.Equal(40_000_000, duplicate.RecoverableBytes);
    }

    [Fact]
    public async Task Different_versions_are_not_duplicates()
    {
        using var sandbox = new SandboxDirectory();
        AddDistribution(sandbox, "a", "torch", "2.4.0", 2_000_000_000);
        AddDistribution(sandbox, "b", "torch", "2.5.1", 2_000_000_000);

        Assert.Empty((await _analyzer.AnalyseAsync(
            [Environment(sandbox, "a"), Environment(sandbox, "b")])).Duplicates);
    }

    [Fact]
    public async Task Six_copies_of_torch_report_five_as_recoverable()
    {
        // The case this exists for: torch is a two gigabyte install.
        using var sandbox = new SandboxDirectory();
        var projects = new[] { "a", "b", "c", "d", "e", "f" };

        foreach (var project in projects)
            AddDistribution(sandbox, project, "torch", "2.4.0", 2_000_000_000);

        var report = await _analyzer.AnalyseAsync(
            projects.Select(p => Environment(sandbox, p)).ToList());

        var duplicate = Assert.Single(report.Duplicates);
        Assert.Equal(6, duplicate.Copies);
        Assert.Equal(10_000_000_000, duplicate.RecoverableBytes);
    }

    [Fact]
    public async Task The_saving_uses_the_smallest_copy()
    {
        using var sandbox = new SandboxDirectory();
        AddDistribution(sandbox, "a", "pandas", "2.2.0", 10_000_000);
        AddDistribution(sandbox, "b", "pandas", "2.2.0", 90_000_000);

        var duplicate = Assert.Single((await _analyzer.AnalyseAsync(
            [Environment(sandbox, "a"), Environment(sandbox, "b")])).Duplicates);

        Assert.Equal(10_000_000, duplicate.RecoverableBytes);
    }

    [Fact]
    public async Task Rows_without_a_size_are_ignored_rather_than_counted_as_zero_length_names()
    {
        using var sandbox = new SandboxDirectory();
        AddDistribution(sandbox, "a", "click", "8.1.7", 1_000);
        AddDistribution(sandbox, "b", "click", "8.1.7", 1_000);

        var duplicate = Assert.Single((await _analyzer.AnalyseAsync(
            [Environment(sandbox, "a"), Environment(sandbox, "b")])).Duplicates);

        // Exactly the two sized rows, not the directory or RECORD rows.
        Assert.Equal(1_000, duplicate.BytesPerCopy);
    }

    [Fact]
    public async Task A_distribution_without_a_RECORD_is_skipped()
    {
        using var sandbox = new SandboxDirectory();

        foreach (var project in new[] { "a", "b" })
        {
            Directory.CreateDirectory(Path.Combine(
                sandbox.Root, project, "venv", "Lib", "site-packages", "ghost-1.0.0.dist-info"));
        }

        Assert.Empty((await _analyzer.AnalyseAsync(
            [Environment(sandbox, "a"), Environment(sandbox, "b")])).Duplicates);
    }

    [Fact]
    public async Task Handles_the_posix_site_packages_layout()
    {
        using var sandbox = new SandboxDirectory();

        foreach (var project in new[] { "a", "b" })
        {
            var distInfo = Path.Combine(
                sandbox.Root, project, "venv", "lib", "python3.12", "site-packages",
                "requests-2.32.3.dist-info");

            Directory.CreateDirectory(distInfo);
            File.WriteAllLines(Path.Combine(distInfo, "RECORD"), ["requests/__init__.py,sha256=x,5000"]);
        }

        var duplicate = Assert.Single((await _analyzer.AnalyseAsync(
            [Environment(sandbox, "a"), Environment(sandbox, "b")])).Duplicates);

        Assert.Equal("requests", duplicate.Name);
    }

    [Fact]
    public async Task Ignores_artifacts_that_are_not_environments()
    {
        using var sandbox = new SandboxDirectory();
        AddDistribution(sandbox, "a", "numpy", "1.26.4", 1_000);

        var notAnEnvironment = Environment(sandbox, "a") with { ArtifactKind = "node_modules" };

        Assert.Equal(0, (await _analyzer.AnalyseAsync([notAnEnvironment])).EnvironmentsExamined);
    }

    [Fact]
    public async Task Honours_cancellation()
    {
        using var sandbox = new SandboxDirectory();
        AddDistribution(sandbox, "a", "numpy", "1.26.4", 1_000);

        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => _analyzer.AnalyseAsync([Environment(sandbox, "a")], null, cts.Token));
    }

    [Fact]
    public async Task Analysis_changes_nothing_on_disk()
    {
        using var sandbox = new SandboxDirectory();
        AddDistribution(sandbox, "a", "numpy", "1.26.4", 2_000);
        AddDistribution(sandbox, "b", "numpy", "1.26.4", 2_000);

        var before = Directory.GetFiles(sandbox.Root, "*", SearchOption.AllDirectories)
            .Select(f => (f, File.GetLastWriteTimeUtc(f))).Order().ToList();

        await _analyzer.AnalyseAsync([Environment(sandbox, "a"), Environment(sandbox, "b")]);

        var after = Directory.GetFiles(sandbox.Root, "*", SearchOption.AllDirectories)
            .Select(f => (f, File.GetLastWriteTimeUtc(f))).Order().ToList();

        Assert.Equal(before, after);
    }

    [Fact]
    public async Task Environments_uv_made_are_already_shared_and_not_counted()
    {
        using var sandbox = new SandboxDirectory();
        AddDistribution(sandbox, "a", "numpy", "1.26.4", 40_000_000);
        AddDistribution(sandbox, "b", "numpy", "1.26.4", 40_000_000);
        File.WriteAllText(Path.Combine(sandbox.Root, "b", "venv", "pyvenv.cfg"), "home = C:\\Python312\nuv = 0.4.20\n");

        var report = await _analyzer.AnalyseAsync([Environment(sandbox, "a"), Environment(sandbox, "b")]);

        Assert.Empty(report.Duplicates);
        Assert.Equal(1, report.AlreadyShared);
    }
}
