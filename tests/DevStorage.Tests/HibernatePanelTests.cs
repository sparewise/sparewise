using DevStorage.App;
using DevStorage.App.ViewModels;
using DevStorage.Core.Models;
using Xunit;

namespace DevStorage.Tests;

[Collection("GitTracked")]
public sealed class HibernatePanelTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "hibpanel-" + Guid.NewGuid().ToString("N"));
    private string Project => Path.Combine(_root, "old-app");

    public HibernatePanelTests()
    {
        Directory.CreateDirectory(Path.Combine(Project, "src"));
        Directory.CreateDirectory(Path.Combine(Project, "node_modules", "dep"));
        File.WriteAllText(Path.Combine(Project, "package.json"), "{}");
        File.WriteAllText(Path.Combine(Project, "src", "app.js"), "app");
        File.WriteAllText(Path.Combine(Project, "node_modules", "dep", "index.js"), new string('x', 4000));
    }

    public void Dispose() { try { Directory.Delete(_root, true); } catch (IOException) { } }

    private MainViewModel Make(bool yes, Bin bin) =>
        new(new EmptyScanner(), null, new FakeClipboard(), confirmation: new Answer(yes))
        {
            HibernationFolder = Path.Combine(_root, "archives"),
            HibernationRecycler = bin
        };

    private ProjectRowViewModel Row() => new(new ProjectArtifact
    {
        ProjectPath = Project, ArtifactPath = Path.Combine(Project, "node_modules"), ArtifactKind = "node_modules",
        SizeBytes = 4000, ProjectLastChangedUtc = DateTime.UtcNow.AddYears(-1)
    });

    [Fact]
    public async Task Packs_checks_then_moves_the_project_to_the_bin_after_yes()
    {
        var bin = new Bin();
        var vm = Make(yes: true, bin);
        var row = Row();
        Assert.True(row.IsIdleProject);
        vm.Projects.Add(row);

        await vm.HibernateProjectCommand.ExecuteAsync(row);

        Assert.Equal([Project], bin.Recycled);
        Assert.Single(Directory.GetFiles(Path.Combine(_root, "archives"), "*.zip"));
        Assert.Empty(vm.Projects);
        Assert.Contains("Recycle Bin", vm.StatusText);
    }

    [Fact]
    public async Task Restore_puts_a_hibernated_project_back_and_names_the_install_command()
    {
        var vm = Make(yes: true, new Bin());
        var packed = DevStorage.Core.Analysis.ProjectHibernation.Hibernate(Project, Path.Combine(_root, "archives"));
        Directory.Delete(Project, true);
        var listed = Assert.Single(DevStorage.Core.Analysis.ProjectHibernation.ListArchives(Path.Combine(_root, "archives")));
        Assert.Equal(Project, listed.OriginalPath);
        Assert.False(listed.OriginalThere);

        await vm.RestoreProjectCommand.ExecuteAsync(new ReportRowViewModel("1 KB", "old-app", "", null, 0) { RestoreArchive = packed.Archive });

        Assert.True(File.Exists(Path.Combine(Project, "src", "app.js")));
        Assert.Contains("npm install", vm.StatusText);
        await vm.RestoreProjectCommand.ExecuteAsync(new ReportRowViewModel("1 KB", "old-app", "", null, 0) { RestoreArchive = packed.Archive });
        Assert.Contains("already exists", vm.StatusText);
    }

    [Fact]
    public async Task Clearing_idle_project_folders_moves_only_build_output_to_the_bin()
    {
        var bin = new Bin();
        var vm = new MainViewModel(new EmptyScanner(), null, new FakeClipboard(), confirmation: new Answer(true)) { ProjectRecycler = bin };
        vm.Projects.Add(Row());
        Directory.CreateDirectory(Path.Combine(Project, "notes"));
        vm.Projects.Add(new ProjectRowViewModel(new ProjectArtifact
        {
            ProjectPath = Project, ArtifactPath = Path.Combine(Project, "notes"), ArtifactKind = "notes",
            SizeBytes = 10, ProjectLastChangedUtc = DateTime.UtcNow.AddYears(-1)
        }));

        await vm.ClearIdleProjectFoldersCommand.ExecuteAsync(null);

        Assert.Equal([Path.Combine(Project, "node_modules")], bin.Recycled);   // the engine refused the ordinary folder
        Assert.Single(vm.Projects);
        Assert.Contains("left where it is", vm.StatusText);
    }

    [Fact]
    public async Task Smart_Care_offers_idle_project_folders_unticked_and_clears_them_when_ticked()
    {
        var bin = new Bin();
        var vm = new MainViewModel(new EmptyScanner(), null, new FakeClipboard(), confirmation: new Answer(true)) { ProjectRecycler = bin };
        vm.Projects.Add(new ProjectRowViewModel(new ProjectArtifact
        {
            ProjectPath = Project, ArtifactPath = Path.Combine(Project, "node_modules"), ArtifactKind = "node_modules",
            SizeBytes = 200L * 1024 * 1024, ProjectLastChangedUtc = DateTime.UtcNow.AddYears(-1)
        }));
        vm.SmartScanCommand.Execute(null);
        await Task.Delay(200);
        vm.GetType().GetMethod("BuildCare", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(vm, null);

        Assert.True(vm.HasCareProjects);
        Assert.False(vm.CareProjects);           // never ticked at first
        vm.CareProjects = true;
        vm.CareCaches = false; vm.CareJunk = false; vm.CareStartupGone = false;
        await vm.DoCareCommand.ExecuteAsync(null);

        Assert.Equal([Path.Combine(Project, "node_modules")], bin.Recycled);
    }

    [Fact]
    public async Task Smart_Scan_includes_the_projects_folder_chosen_before()
    {
        var remembered = Path.Combine(_root, "projects-folder.txt");
        File.WriteAllText(remembered, _root);
        var vm = new MainViewModel(new EmptyScanner(), null, new FakeClipboard(), confirmation: new Answer(false)) { ProjectsFolderPath = remembered };

        await vm.SmartScanCommand.ExecuteAsync(null);

        Assert.Contains(vm.Projects, p => p.ArtifactPath == Path.Combine(Project, "node_modules"));
    }

    [Fact]
    public async Task Without_a_chosen_folder_Smart_Scan_scans_no_projects()
    {
        var vm = new MainViewModel(new EmptyScanner(), null, new FakeClipboard(), confirmation: new Answer(false)) { ProjectsFolderPath = Path.Combine(_root, "none.txt") };
        await vm.SmartScanCommand.ExecuteAsync(null);
        Assert.Empty(vm.Projects);
    }

    [Fact]
    public void The_engine_rule_checks_the_folder_again()
    {
        var rules = DevStorage.Core.Engine.RemovalRules.Default;
        bool Allowed(string path) => rules.Check(DevStorage.Core.Engine.Removals.ProjectBuildAt(path, 1, "x"), DateTime.UtcNow)!.CanDelete;
        Assert.True(Allowed(Path.Combine(Project, "node_modules")));
        Assert.False(Allowed(Path.Combine(Project, "src")));
        Assert.False(Allowed(Path.Combine(Project, "missing")));
        Directory.CreateDirectory(Path.Combine(Project, ".git"));   // git is only asked inside a repository
        var original = DevStorage.Core.Scanning.GitTracked.PrintsAnything;
        try
        {
            DevStorage.Core.Scanning.GitTracked.PrintsAnything = (_, _) => true;   // committed to git
            Assert.False(Allowed(Path.Combine(Project, "node_modules")));
        }
        finally { DevStorage.Core.Scanning.GitTracked.PrintsAnything = original; }
    }

    [Fact]
    public async Task Saying_no_changes_nothing()
    {
        var bin = new Bin();
        var vm = Make(yes: false, bin);
        await vm.HibernateProjectCommand.ExecuteAsync(Row());
        Assert.Empty(bin.Recycled);
        Assert.False(Directory.Exists(Path.Combine(_root, "archives")));
    }

    private sealed class EmptyScanner : DevStorage.Core.Scanning.IKnownLocationScanner
    {
        public Task<IReadOnlyList<ScanResult>> ScanAsync(IProgress<ScanProgress>? progress = null, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<ScanResult>>([]);
    }

    private sealed class FakeClipboard : IClipboard { public void SetText(string text) { } }

    private sealed class Answer(bool yes) : IConfirmation
    {
        public bool Confirm(string title, string message) => yes;
    }

    private sealed class Bin : DevStorage.Core.Cleanup.IRecycler
    {
        public List<string> Recycled { get; } = [];
        public bool TryRecycle(string path) { Recycled.Add(path); return true; }
    }
}
