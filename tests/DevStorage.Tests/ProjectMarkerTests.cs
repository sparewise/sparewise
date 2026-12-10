using DevStorage.Core.Scanning;

namespace DevStorage.Tests;

/// <summary>
/// A folder is a build output only beside the project file of the tool that
/// makes it. "build" or "dist" holding someone's own work must never be
/// offered as rebuildable.
/// </summary>
public sealed class ProjectMarkerTests
{
    private readonly ProjectScanner _scanner = new();

    [Fact]
    public async Task A_folder_named_like_build_output_without_its_project_file_is_not_offered()
    {
        using var s = new SandboxDirectory();
        s.CreateFile(Path.Combine("Essays", "build", "final-draft.docx"), 3000);
        s.CreateFile(Path.Combine("Photos", "dist", "holiday.jpg"), 3000);
        s.CreateFile(Path.Combine("Music", "target", "song.mp3"), 3000);
        s.CreateFile(Path.Combine("Scripts", "bin", "tool.ps1"), 3000);
        s.CreateFile(Path.Combine("Notes", "venv", "notes.txt"), 3000);

        Assert.Empty(await _scanner.ScanAsync(s.Root));
    }

    [Theory]
    [InlineData("target", "Cargo.toml")]
    [InlineData("target", "pom.xml")]
    [InlineData("build", "build.gradle")]
    [InlineData("build", "CMakeLists.txt")]
    [InlineData("dist", "pyproject.toml")]
    [InlineData("bin", "App.csproj")]
    [InlineData("obj", "App.fsproj")]
    [InlineData(".dart_tool", "pubspec.yaml")]
    [InlineData("Pods", "Podfile")]
    [InlineData(".terraform", "main.tf")]
    public async Task Build_output_beside_its_project_file_is_found(string folder, string projectFile)
    {
        using var s = new SandboxDirectory();
        s.CreateFile(Path.Combine("App", folder, "out.bin"), 2000);
        s.CreateFile(Path.Combine("App", projectFile), 10);

        var found = Assert.Single(await _scanner.ScanAsync(s.Root));
        Assert.Equal(folder, found.ArtifactKind);
    }

    [Fact]
    public async Task A_virtual_environment_is_recognised_by_the_file_venv_writes()
    {
        using var s = new SandboxDirectory();
        s.CreateFile(Path.Combine("App", ".venv", "pyvenv.cfg"), 10);
        s.CreateFile(Path.Combine("App", ".venv", "Lib", "site-packages", "x.py"), 2000);

        Assert.Equal(".venv", Assert.Single(await _scanner.ScanAsync(s.Root)).ArtifactKind);
    }

    [Fact]
    public async Task A_folder_that_is_not_build_output_is_still_searched_inside()
    {
        using var s = new SandboxDirectory();
        s.CreateFile(Path.Combine("Work", "build", "site", "node_modules", "a.js"), 2000);

        var found = Assert.Single(await _scanner.ScanAsync(s.Root));
        Assert.Equal("node_modules", found.ArtifactKind);
    }

    [Fact]
    public async Task A_project_s_last_change_ignores_its_build_output_and_git()
    {
        using var s = new SandboxDirectory();
        var source = s.CreateFile(Path.Combine("App", "src", "main.rs"), 10);
        s.CreateFile(Path.Combine("App", "Cargo.toml"), 10);
        var built = s.CreateFile(Path.Combine("App", "target", "debug", "app.exe"), 2000);
        var git = s.CreateFile(Path.Combine("App", ".git", "index"), 10);

        var old = new DateTime(2025, 1, 15, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(source, old);
        File.SetLastWriteTimeUtc(Path.Combine(s.Root, "App", "Cargo.toml"), old.AddDays(-1));
        File.SetLastWriteTimeUtc(built, DateTime.UtcNow);
        File.SetLastWriteTimeUtc(git, DateTime.UtcNow);

        var found = Assert.Single(await _scanner.ScanAsync(s.Root));

        Assert.Equal(old, found.ProjectLastChangedUtc);
    }
}
