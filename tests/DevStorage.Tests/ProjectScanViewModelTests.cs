using DevStorage.App;
using DevStorage.App.ViewModels;
using DevStorage.Core.Models;
using DevStorage.Core.Scanning;

namespace DevStorage.Tests;

public sealed class ProjectScanViewModelTests
{
    private sealed class FakeFolderPicker(string? folder) : IFolderPicker
    {
        public int TimesCalled { get; private set; }

        public string? PickFolder(string title)
        {
            TimesCalled++;
            return folder;
        }
    }

    private sealed class FakeClipboard : IClipboard
    {
        public List<string> Copied { get; } = [];
        public void SetText(string text) => Copied.Add(text);
    }

    private sealed class EmptyScanner : IKnownLocationScanner
    {
        public Task<IReadOnlyList<ScanResult>> ScanAsync(
            IProgress<ScanProgress>? progress = null, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<ScanResult>>([]);
    }

    private static MainViewModel ViewModelFor(
        string? pickedFolder, IClipboard? clipboard = null) =>
        new(new EmptyScanner(), null, clipboard ?? new FakeClipboard(),
            new ProjectScanner(new DevStorage.Core.Scanning.DirectorySizer()), new FakeFolderPicker(pickedFolder));

    [Fact]
    public async Task Lists_project_artifacts_largest_first()
    {
        using var sandbox = new SandboxDirectory();
        sandbox.CreateFile(Path.Combine("Small", "node_modules", "a.js"), 1_000);
        sandbox.CreateFile(Path.Combine("Big", "node_modules", "b.js"), 8_000);

        var vm = ViewModelFor(sandbox.Root);
        await vm.ScanProjectsCommand.ExecuteAsync(null);

        Assert.Equal(2, vm.Projects.Count);
        Assert.Equal("Big", vm.Projects[0].ProjectName);
        Assert.Contains("8.8 KB", vm.ProjectsSummary);
        Assert.True(vm.HasProjects);
    }

    [Fact]
    public async Task Cancelling_the_folder_dialog_does_nothing()
    {
        var vm = ViewModelFor(null);

        await vm.ScanProjectsCommand.ExecuteAsync(null);

        Assert.Empty(vm.Projects);
        Assert.False(vm.HasProjects);
        Assert.False(vm.IsScanning);
    }

    [Fact]
    public async Task An_empty_folder_says_so_rather_than_showing_nothing()
    {
        using var sandbox = new SandboxDirectory();
        sandbox.CreateFile(Path.Combine("JustCode", "main.js"), 100);

        var vm = ViewModelFor(sandbox.Root);
        await vm.ScanProjectsCommand.ExecuteAsync(null);

        Assert.Empty(vm.Projects);
        Assert.Contains("No build or dependency directories", vm.ProjectsSummary);
        Assert.True(vm.HasProjects);
    }

    [Fact]
    public async Task Copied_command_targets_the_artifact_not_the_project()
    {
        // Copying a command that deletes the whole project would be catastrophic.
        using var sandbox = new SandboxDirectory();
        sandbox.CreateFile(Path.Combine("App", "node_modules", "a.js"), 500);

        var clipboard = new FakeClipboard();
        var vm = ViewModelFor(sandbox.Root, clipboard);
        await vm.ScanProjectsCommand.ExecuteAsync(null);

        vm.CopyTextCommand.Execute(vm.Projects[0].CleanupCommand);

        var copied = Assert.Single(clipboard.Copied);
        Assert.Contains("node_modules", copied);
        Assert.EndsWith("node_modules\"", copied);
        Assert.StartsWith("rmdir /s /q \"", copied);
    }

    [Fact]
    public async Task Rescanning_replaces_the_previous_results()
    {
        using var sandbox = new SandboxDirectory();
        sandbox.CreateFile(Path.Combine("App", "node_modules", "a.js"), 500);

        var vm = ViewModelFor(sandbox.Root);
        await vm.ScanProjectsCommand.ExecuteAsync(null);
        await vm.ScanProjectsCommand.ExecuteAsync(null);

        Assert.Single(vm.Projects);
    }

    private static void RestoredProject(SandboxDirectory s, string name, string packages, params string[] paths)
    {
        var json = System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["version"] = 4,
            ["libraries"] = paths.ToDictionary(p => p, p => new Dictionary<string, string> { ["type"] = "package", ["path"] = p }),
            ["packageFolders"] = new Dictionary<string, object> { [packages + Path.DirectorySeparatorChar] = new { } }
        });
        var obj = s.CreateDirectory(Path.Combine("code", name, "obj"));
        File.WriteAllText(Path.Combine(obj, "project.assets.json"), json);
    }

    [Fact]
    public async Task Unused_NuGet_versions_are_reported_when_projects_are_found()
    {
        using var s = new SandboxDirectory();
        var packages = Path.Combine(s.Root, "packages");
        s.CreateFile(Path.Combine("packages", "used", "1.0.0", "used.nupkg"), 2048);
        s.CreateFile(Path.Combine("packages", "stale", "1.0.0", "stale.nupkg"), 4096);
        RestoredProject(s, "api", packages, "used/1.0.0");

        var vm = new MainViewModel(new EmptyScanner(), null, new FakeClipboard(), new ProjectScanner(new DevStorage.Core.Scanning.DirectorySizer()),
            new FakeFolderPicker(Path.Combine(s.Root, "code"))) { NuGetPackagesFolder = packages };
        await vm.ScanProjectsCommand.ExecuteAsync(null);

        Assert.Contains("NuGet: 1 cached package versions", vm.ProjectsSummary);
        Assert.Contains("--nuget-projects", vm.ProjectsSummary);
    }

    [Fact]
    public async Task Without_dotnet_projects_no_NuGet_claim_is_made()
    {
        using var s = new SandboxDirectory();
        var packages = Path.Combine(s.Root, "packages");
        s.CreateFile(Path.Combine("packages", "anything", "1.0.0", "a.nupkg"), 2048);
        s.CreateFile(Path.Combine("code", "web", "node_modules", "x.js"), 1000);

        var vm = new MainViewModel(new EmptyScanner(), null, new FakeClipboard(), new ProjectScanner(new DevStorage.Core.Scanning.DirectorySizer()),
            new FakeFolderPicker(Path.Combine(s.Root, "code"))) { NuGetPackagesFolder = packages };
        await vm.ScanProjectsCommand.ExecuteAsync(null);

        Assert.DoesNotContain("NuGet", vm.ProjectsSummary);
    }
}
