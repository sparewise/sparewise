using DevStorage.Core.Scanning;

namespace DevStorage.Tests;

public sealed class ProjectScannerTests
{
    private readonly ProjectScanner _scanner = new(new DirectorySizer());

    [Fact]
    public async Task Finds_node_modules_and_attributes_it_to_its_project()
    {
        using var sandbox = new SandboxDirectory();
        sandbox.CreateFile(Path.Combine("MyApp", "node_modules", "pkg", "index.js"), 5000);
        sandbox.CreateFile(Path.Combine("MyApp", "src", "main.js"), 100);

        var artifacts = await _scanner.ScanAsync(sandbox.Root);

        var artifact = Assert.Single(artifacts);
        Assert.Equal("node_modules", artifact.ArtifactKind);
        Assert.Equal(5000, artifact.SizeBytes);
        Assert.Equal(Path.Combine(sandbox.Root, "MyApp"), artifact.ProjectPath);
    }

    [Fact]
    public async Task Does_not_double_count_a_nested_artifact()
    {
        // A node_modules inside a node_modules must be counted once, via its parent.
        using var sandbox = new SandboxDirectory();
        sandbox.CreateFile(
            Path.Combine("App", "node_modules", "dep", "node_modules", "inner", "f.js"), 2000);

        var artifacts = await _scanner.ScanAsync(sandbox.Root);

        Assert.Single(artifacts);
        Assert.Equal(2000, artifacts.Sum(a => a.SizeBytes));
    }

    [Fact]
    public async Task Never_reports_a_git_directory()
    {
        // .git is the repository, not a rebuildable artifact.
        using var sandbox = new SandboxDirectory();
        sandbox.CreateFile(Path.Combine("App", ".git", "objects", "abc"), 4000);
        sandbox.CreateFile(Path.Combine("App", "dist", "bundle.js"), 1000);
        sandbox.CreateFile(Path.Combine("App", "package.json"), 10);

        var artifacts = await _scanner.ScanAsync(sandbox.Root);

        Assert.Equal("dist", Assert.Single(artifacts).ArtifactKind);
    }

    [Fact]
    public async Task Finds_artifacts_across_several_projects_sorted_largest_first()
    {
        using var sandbox = new SandboxDirectory();
        sandbox.CreateFile(Path.Combine("Small", "node_modules", "a.js"), 100);
        sandbox.CreateFile(Path.Combine("Large", "node_modules", "b.js"), 9000);
        sandbox.CreateFile(Path.Combine("Rust", "target", "debug", "app"), 4000);
        sandbox.CreateFile(Path.Combine("Rust", "Cargo.toml"), 10);

        var artifacts = await _scanner.ScanAsync(sandbox.Root);

        Assert.Equal(3, artifacts.Count);
        Assert.Equal(9000, artifacts[0].SizeBytes);
        Assert.Equal(100, artifacts[^1].SizeBytes);
    }

    [Fact]
    public async Task Respects_the_depth_limit()
    {
        using var sandbox = new SandboxDirectory();

        var deep = Path.Combine(
            "a", "b", "c", "d", "e", "f", "g", "h", "node_modules", "x.js");
        sandbox.CreateFile(deep, 1000);

        Assert.Empty(await _scanner.ScanAsync(sandbox.Root));
    }

    [Fact]
    public async Task Missing_root_returns_empty_rather_than_throwing()
    {
        using var sandbox = new SandboxDirectory();

        Assert.Empty(await _scanner.ScanAsync(Path.Combine(sandbox.Root, "nope")));
        Assert.Empty(await _scanner.ScanAsync("   "));
    }

    [Fact]
    public async Task Honours_cancellation()
    {
        using var sandbox = new SandboxDirectory();
        for (var i = 0; i < 20; i++)
            sandbox.CreateFile(Path.Combine($"p{i}", "node_modules", "f.js"), 64);

        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => _scanner.ScanAsync(sandbox.Root, null, cts.Token));
    }

    [Fact]
    public async Task Scanning_does_not_modify_anything()
    {
        using var sandbox = new SandboxDirectory();
        sandbox.CreateFile(Path.Combine("App", "node_modules", "keep.js"), 512);

        var before = Directory
            .GetFileSystemEntries(sandbox.Root, "*", SearchOption.AllDirectories).Order().ToList();

        await _scanner.ScanAsync(sandbox.Root);

        var after = Directory
            .GetFileSystemEntries(sandbox.Root, "*", SearchOption.AllDirectories).Order().ToList();

        Assert.Equal(before, after);
    }

    [Fact]
    public async Task A_virtual_environment_with_any_name_is_found_by_its_pyvenv_cfg()
    {
        using var sandbox = new SandboxDirectory();
        sandbox.CreateFile(Path.Combine("Bot", "mylocal", "pyvenv.cfg"), 50);
        sandbox.CreateFile(Path.Combine("Bot", "mylocal", "Lib", "site-packages", "x.py"), 3000);
        sandbox.CreateFile(Path.Combine("Bot", "env", "notes.txt"), 100);     // called env, but not an environment

        var artifacts = await _scanner.ScanAsync(sandbox.Root);

        var venv = Assert.Single(artifacts);
        Assert.Equal("venv", venv.ArtifactKind);
        Assert.Equal(Path.Combine(sandbox.Root, "Bot", "mylocal"), venv.ArtifactPath);
    }
}
