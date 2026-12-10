using DevStorage.Core.Scanning;

namespace DevStorage.Tests;

public sealed class ProjectArtifactNameTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "pan-" + Guid.NewGuid().ToString("N"));

    public ProjectArtifactNameTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Folder(string name)
    {
        var path = Path.Combine(_root, name);
        Directory.CreateDirectory(path);
        return path;
    }

    [Fact]
    public void A_clion_build_folder_counts_only_beside_CMakeLists()
    {
        var build = Folder("cmake-build-debug");
        Assert.False(ProjectScanner.IsArtifact(build, _root));

        File.WriteAllText(Path.Combine(_root, "CMakeLists.txt"), "project(x)");
        Assert.True(ProjectScanner.IsArtifact(build, _root));
    }

    [Fact]
    public void Vendor_counts_only_for_composer_not_go()
    {
        var vendor = Folder("vendor");
        File.WriteAllText(Path.Combine(_root, "go.mod"), "module x");
        Assert.False(ProjectScanner.IsArtifact(vendor, _root));

        File.WriteAllText(Path.Combine(_root, "composer.json"), "{}");
        Assert.True(ProjectScanner.IsArtifact(vendor, _root));
    }

    [Theory]
    [InlineData(".pytest_cache")]
    [InlineData(".mypy_cache")]
    [InlineData(".ruff_cache")]
    public void Python_tool_caches_are_artifacts(string name) =>
        Assert.True(ProjectScanner.IsArtifact(Folder(name), _root));
}

public sealed class ProjectActivityTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "act-" + Guid.NewGuid().ToString("N"));

    public ProjectActivityTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void A_recent_git_commit_counts_as_activity_even_when_the_files_are_old()
    {
        var old = new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var file = Path.Combine(_root, "Program.cs");
        File.WriteAllText(file, "x");
        File.SetLastWriteTimeUtc(file, old);
        var log = Path.Combine(_root, ".git", "logs", "HEAD");
        Directory.CreateDirectory(Path.GetDirectoryName(log)!);
        File.WriteAllText(log, "commit");
        var commit = new DateTime(2026, 9, 30, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(log, commit);

        Assert.Equal(commit, DevStorage.Core.Scanning.ProjectScanner.ProjectLastChanged(_root));
    }
}

public sealed class ClusterRoundingTests
{
    [Theory]
    [InlineData(500, 4096, 500)]      // small enough to live in the file table
    [InlineData(1000, 4096, 4096)]
    [InlineData(4096, 4096, 4096)]
    [InlineData(4097, 4096, 8192)]
    [InlineData(10_000, 0, 10_000)]   // cluster size unknown: as it is
    public void Files_take_whole_clusters(long length, long cluster, long onDisk) =>
        Assert.Equal(onDisk, DevStorage.Core.Scanning.DirectorySizer.OnClusters(length, cluster));
}

public sealed class ProjectSizeOnDiskTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "pod-" + Guid.NewGuid().ToString("N"));

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public async Task Build_output_is_counted_as_the_space_it_takes_on_disk()
    {
        var modules = Path.Combine(_root, "app", "node_modules");
        Directory.CreateDirectory(modules);
        File.WriteAllText(Path.Combine(_root, "app", "package.json"), "{}");
        for (var i = 0; i < 10; i++) File.WriteAllBytes(Path.Combine(modules, $"f{i}.js"), new byte[1000]);

        var found = Assert.Single(await new DevStorage.Core.Scanning.ProjectScanner().ScanAsync(_root));

        var cluster = DevStorage.Core.Scanning.DirectorySizer.ClusterSize(_root);
        Assert.Equal(10 * DevStorage.Core.Scanning.DirectorySizer.OnClusters(1000, cluster), found.SizeBytes);
    }
}
