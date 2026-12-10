using DevStorage.App;
using DevStorage.App.ViewModels;
using DevStorage.Core.Analysis;
using DevStorage.Core.Models;
using DevStorage.Core.Scanning;

namespace DevStorage.Tests;

/// <summary>WSL disks on the Free space page, with a fake wsl.exe: WSL is never shut down by a test.</summary>
public sealed class WslPanelTests
{
    private sealed class EmptyScanner : IKnownLocationScanner
    {
        public Task<IReadOnlyList<ScanResult>> ScanAsync(IProgress<ScanProgress>? progress = null, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<ScanResult>>([]);
    }

    private sealed class FakeClipboard : IClipboard { public void SetText(string text) { } }

    private sealed class Answer(bool yes) : IConfirmation
    {
        public bool Confirm(string title, string message) => yes;
    }

    private static (MainViewModel, List<IReadOnlyList<string>>) Build(bool yes, int exitCode = 0)
    {
        var sparse = false;
        var calls = new List<IReadOnlyList<string>>();
        var vm = new MainViewModel(new EmptyScanner(), null, new FakeClipboard(), confirmation: new Answer(yes))
        {
            AutoLoadSections = true,
            OpenUndoWindow = () => new DevStorage.Core.Cleanup.UndoWindow(Path.Combine(Path.GetTempPath(), "sw-undo-empty-" + Environment.ProcessId)),
            ListMoveTargets = () => [],
            ListWsl = () => [new WslDistro("Ubuntu", @"C:\wsl\ext4.vhdx", 40L << 30, sparse)],
            ListDockerDisks = () => [],
            WslRunner = (args, _) =>
            {
                calls.Add(args);
                if (exitCode == 0 && args.Contains("--set-sparse")) sparse = true;
                return Task.FromResult<int?>(exitCode);
            }
        };
        return (vm, calls);
    }

    [Fact]
    public async Task A_wsl_disk_that_never_shrinks_is_offered_and_made_sparse_only_after_yes()
    {
        var (no, noCalls) = Build(yes: false);
        no.Navigate(AppSection.FreeSpace);
        var row = Assert.Single(no.WslRows);
        Assert.True(row.CanMakeSparse);
        await no.MakeWslSparseCommand.ExecuteAsync(row);
        Assert.Empty(noCalls);

        var (vm, calls) = Build(yes: true);
        vm.Navigate(AppSection.FreeSpace);
        await vm.MakeWslSparseCommand.ExecuteAsync(vm.WslRows[0]);

        Assert.Equal([["--shutdown"], ["--manage", "Ubuntu", "--set-sparse", "true"]], calls);
        Assert.False(vm.WslRows[0].CanMakeSparse);
        Assert.Equal("Gives space back to Windows by itself.", vm.WslRows[0].Detail);
        Assert.StartsWith("Ubuntu now gives space back", vm.WslStatus);
    }

    [Fact]
    public async Task A_failure_is_explained_and_the_disk_is_still_offered()
    {
        var (vm, _) = Build(yes: true, exitCode: 1);
        vm.Navigate(AppSection.FreeSpace);
        await vm.MakeWslSparseCommand.ExecuteAsync(vm.WslRows[0]);

        Assert.True(vm.WslRows[0].CanMakeSparse);
        Assert.Contains("wsl --update", vm.WslStatus);
    }
}

public sealed class FolderMovePanelTests
{
    private sealed class EmptyScanner : IKnownLocationScanner
    {
        public Task<IReadOnlyList<ScanResult>> ScanAsync(IProgress<ScanProgress>? progress = null, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<ScanResult>>([]);
    }

    private sealed class FakeClipboard : IClipboard { public void SetText(string text) { } }

    [Fact]
    public async Task Opening_Free_space_suggests_moving_a_big_folder_and_opens_its_own_Properties()
    {
        var opened = new List<(string, string)>();
        var measured = 0;
        var vm = new MainViewModel(new EmptyScanner(), null, new FakeClipboard())
        {
            AutoLoadSections = true,
            OpenUndoWindow = () => new DevStorage.Core.Cleanup.UndoWindow(Path.Combine(Path.GetTempPath(), "sw-undo-empty-" + Environment.ProcessId)),
            ListWsl = () => [],
            SystemRoot = @"C:\",
            ListMoveTargets = () => [new(@"C:\", 5L << 30, false), new(@"D:\", 100L << 30, true)],
            ListPersonalFolders = () => { measured++; return Task.FromResult<IReadOnlyList<(string, string, long)>>([("Pictures", @"C:\Users\u\Pictures", 40L << 30)]); },
            OpenProperties = p => { opened.Add((p, "properties")); return true; }
        };

        vm.Navigate(AppSection.FreeSpace);
        await Task.Delay(100);

        var row = Assert.Single(vm.FolderMoveRows);
        Assert.Equal("40.0 GB · to the card or USB drive D: (100.0 GB free)", row.Detail);
        Assert.StartsWith("In the window that opens, choose the Location tab", vm.FolderMoveStatus);
        vm.OpenFolderLocationCommand.Execute(row);
        Assert.Equal([(@"C:\Users\u\Pictures", "properties")], opened);
        Assert.Equal(1, measured);
    }

    [Fact]
    public async Task With_no_second_drive_folders_are_not_even_measured()
    {
        var measured = 0;
        var vm = new MainViewModel(new EmptyScanner(), null, new FakeClipboard())
        {
            AutoLoadSections = true,
            OpenUndoWindow = () => new DevStorage.Core.Cleanup.UndoWindow(Path.Combine(Path.GetTempPath(), "sw-undo-empty-" + Environment.ProcessId)),
            ListWsl = () => [],
            SystemRoot = @"C:\",
            ListMoveTargets = () => [new(@"C:\", 5L << 30, false)],
            ListPersonalFolders = () => { measured++; return Task.FromResult<IReadOnlyList<(string, string, long)>>([]); }
        };
        vm.Navigate(AppSection.FreeSpace);
        await Task.Delay(100);
        Assert.False(vm.HasFolderMoves);
        Assert.Equal(0, measured);
    }
}

/// <summary>Docker's disk on the Free space page: fake disk list, fake wsl.exe and fake administrator prompt.</summary>
public sealed class DockerDiskPanelTests
{
    private sealed class EmptyScanner : IKnownLocationScanner
    {
        public Task<IReadOnlyList<ScanResult>> ScanAsync(IProgress<ScanProgress>? progress = null, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<ScanResult>>([]);
    }

    private sealed class FakeClipboard : IClipboard { public void SetText(string text) { } }

    private sealed class Answer(bool yes) : IConfirmation
    {
        public bool Confirm(string title, string message) => yes;
    }

    private sealed class Elevated
    {
        public List<(string Program, string Arguments)> Calls { get; } = [];
        public bool? Result { get; init; } = true;
        public Task<bool?> Run(string program, string arguments) { Calls.Add((program, arguments)); return Task.FromResult(Result); }
    }

    private const long GB = 1L << 30;

    private static (MainViewModel Vm, List<IReadOnlyList<string>> Wsl, Elevated Admin) Docker(SandboxDirectory s, bool yes, IReadOnlyList<string> running,
        long usedBytes = 20 * GB, long reclaimableBytes = 0, bool knowUsage = true)
    {
        var root = Path.Combine(s.Root, "Docker", "wsl");
        var disk = s.CreateFile(Path.Combine("Docker", "wsl", "disk", "docker_data.vhdx"), 1000);
        var wsl = new List<IReadOnlyList<string>>();
        var admin = new Elevated();
        var vm = new MainViewModel(new EmptyScanner(), null, new FakeClipboard(), confirmation: new Answer(yes))
        {
            AutoLoadSections = true,
            OpenUndoWindow = () => new DevStorage.Core.Cleanup.UndoWindow(Path.Combine(Path.GetTempPath(), "sw-undo-empty-" + Environment.ProcessId)),
            ListMoveTargets = () => [],
            ListWsl = () => [],
            ListDockerDisks = () => [new DockerDiskFile(disk, 77L << 30)],
            DockerWslRoot = root,
            RunningDocker = () => running,
            // Docker's own figures, as "docker system df" gives them; saved in the sandbox, never the app's folder.
            ReadDockerReport = () => new DockerReport(true, [new DockerUsage("Images", 3, 1, usedBytes, reclaimableBytes)], null),
            DockerUsageFile = Path.Combine(s.Root, "docker-usage.json"),
            RunElevated = admin.Run,
            WslRunner = (args, _) => { wsl.Add(args); return Task.FromResult<int?>(0); }
        };
        if (knowUsage && running.Count == 0)
            DevStorage.Core.Analysis.DockerDisk.SaveUsage(Path.Combine(s.Root, "docker-usage.json"),
                new DockerUsageSnapshot(DateTime.UtcNow, usedBytes, reclaimableBytes));
        return (vm, wsl, admin);
    }

    [Fact]
    public void The_row_says_how_much_is_empty_and_offers_compacting_only_when_it_is_worth_it()
    {
        using (var s = new SandboxDirectory())
        {
            var (vm, _, _) = Docker(s, yes: true, running: [], usedBytes: 20 * GB, reclaimableBytes: 9 * GB);
            vm.Navigate(AppSection.FreeSpace);
            var row = Assert.Single(vm.WslRows);
            Assert.True(row.CanCompactDocker);
            Assert.Contains("57.0 GB of it is empty space", row.Detail);   // 77 GB file, 20 GB used
            Assert.Contains("docker system prune can free 9.0 GB more", row.Detail);
        }

        using (var s = new SandboxDirectory())
        {
            var (full, _, _) = Docker(s, yes: true, running: [], usedBytes: 76 * GB);
            full.Navigate(AppSection.FreeSpace);
            Assert.False(Assert.Single(full.WslRows).CanCompactDocker);      // nothing worth a compaction: no button
        }

        using (var s = new SandboxDirectory())
        {
            var (unknown, _, _) = Docker(s, yes: true, running: [], knowUsage: false);
            unknown.Navigate(AppSection.FreeSpace);
            var row = Assert.Single(unknown.WslRows);
            Assert.True(row.CanCompactDocker);                              // not known yet: the person's choice
            Assert.StartsWith("Start Docker Desktop once", row.Detail);
        }
    }

    [Fact]
    public void Dockers_figures_are_read_while_it_runs_and_kept_for_when_it_is_stopped()
    {
        using var s = new SandboxDirectory();
        var (vm, _, _) = Docker(s, yes: true, running: ["Docker Desktop"], usedBytes: 30 * GB, knowUsage: false);
        vm.Navigate(AppSection.FreeSpace);

        var kept = DevStorage.Core.Analysis.DockerDisk.LoadUsage(Path.Combine(s.Root, "docker-usage.json"), DateTime.UtcNow);
        Assert.Equal(30 * GB, kept!.UsedBytes);
        Assert.Null(DevStorage.Core.Analysis.DockerDisk.LoadUsage(Path.Combine(s.Root, "docker-usage.json"), DateTime.UtcNow.AddDays(8)));
    }

    [Fact]
    public async Task Dockers_disk_is_offered_and_never_compacted_while_Docker_runs_or_without_a_yes()
    {
        using var s = new SandboxDirectory();

        var (running, runningWsl, runningAdmin) = Docker(s, yes: true, running: ["Docker Desktop"]);
        running.Navigate(AppSection.FreeSpace);
        var row = Assert.Single(running.WslRows);
        Assert.True(row.CanCompactDocker);
        Assert.False(row.CanMakeSparse);
        await running.CompactDockerDiskCommand.ExecuteAsync(row);
        Assert.Empty(runningWsl);
        Assert.Empty(runningAdmin.Calls);
        Assert.StartsWith("Quit Docker Desktop first", running.WslStatus);

        var (no, noWsl, noAdmin) = Docker(s, yes: false, running: []);
        no.Navigate(AppSection.FreeSpace);
        await no.CompactDockerDiskCommand.ExecuteAsync(no.WslRows[0]);
        Assert.Empty(noWsl);
        Assert.Empty(noAdmin.Calls);
    }

    [Fact]
    public async Task After_a_yes_WSL_is_shut_down_then_diskpart_runs_its_script_as_administrator()
    {
        using var s = new SandboxDirectory();
        var (vm, wsl, admin) = Docker(s, yes: true, running: []);
        vm.Navigate(AppSection.FreeSpace);

        await vm.CompactDockerDiskCommand.ExecuteAsync(vm.WslRows[0]);

        Assert.Equal([["--shutdown"]], wsl);
        var (program, arguments) = Assert.Single(admin.Calls);
        Assert.Equal("diskpart.exe", program);
        Assert.StartsWith("/s \"", arguments);
        Assert.False(File.Exists(arguments[4..^1]));     // the script file is removed afterwards
        Assert.Contains("no empty space", vm.WslStatus); // the generated file did not shrink
    }
}
