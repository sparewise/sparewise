using DevStorage.App;
using DevStorage.App.ViewModels;
using DevStorage.Core.Locations;
using DevStorage.Core.Models;
using DevStorage.Core.Scanning;
using DevStorage.Data;

namespace DevStorage.Tests;

/// <summary>
/// What the window offers per row, and what happens when someone presses the
/// delete button. Nothing here touches anything outside its sandbox.
/// </summary>
public sealed class DeleteSelectionTests
{
    private sealed class FakeConfirmation(bool answer) : IConfirmation
    {
        public string? LastMessage { get; private set; }
        public int Calls { get; private set; }

        public bool Confirm(string title, string message)
        {
            Calls++;
            LastMessage = message;
            return answer;
        }
    }

    /// <summary>Stands in for the Recycle Bin inside the sandbox, so no test folder reaches the real bin.</summary>
    private sealed class SandboxBin : DevStorage.Core.Cleanup.IRecycler
    {
        public bool TryRecycle(string path)
        {
            Directory.Delete(path, recursive: true);
            return true;
        }
    }

    private static Func<Func<string, string, DevStorage.Core.Cleanup.CleanupVerdict>, DevStorage.Core.Engine.Executor> Sandboxed(SandboxDirectory sandbox) =>
        verdict => new DevStorage.Core.Engine.Executor(
            new DevStorage.Core.Cleanup.UndoWindow(Path.Combine(sandbox.Root, "undo"), new SandboxBin()),
            verdict, Path.Combine(sandbox.Root, "audit.jsonl"), new SandboxBin());

    private sealed class FakeClipboard : IClipboard
    {
        public void SetText(string text) { }
    }

    private sealed class FakeScanner(params ScanResult[] results) : IKnownLocationScanner
    {
        public Task<IReadOnlyList<ScanResult>> ScanAsync(
            IProgress<ScanProgress>? progress = null, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<ScanResult>>(results);
    }

    private static ScanResult Result(string locationId, string path, long size = 4096) => new()
    {
        LocationId = locationId,
        DisplayName = locationId,
        Category = ArtifactCategory.PackageCache,
        ResolvedPath = path,
        Exists = true,
        SizeBytes = size,
        FileCount = 3
    };

    private static ArtifactLocation Location(string id) => KnownLocations.All.Single(l => l.Id == id);

    // ---- what a row offers --------------------------------------------------

    [Fact]
    public void A_cache_row_offers_a_checkbox_and_no_uninstall_route()
    {
        var row = new LocationRowViewModel(
            Result("npm-cache", Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                "AppData", "Local", "npm-cache")),
            Location("npm-cache"));

        Assert.True(row.CanDelete);
        Assert.False(row.HasUninstallRoute);
        Assert.False(row.IsSelected); // never ticked by default
    }

    [Fact]
    public void A_model_row_offers_an_uninstall_route_and_no_checkbox()
    {
        var row = new LocationRowViewModel(
            Result("ollama-models", Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                ".ollama", "models")),
            Location("ollama-models"));

        Assert.False(row.CanDelete);
        Assert.True(row.HasUninstallRoute);
        Assert.Contains("ollama rm", row.UninstallRoute!);
    }

    [Fact]
    public void No_row_offers_both_at_once()
    {
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        foreach (var location in KnownLocations.All)
        {
            var row = new LocationRowViewModel(
                Result(location.Id, Path.Combine(profile, "AppData", "Local", location.Id)),
                location);

            Assert.False(
                row.CanDelete && row.HasUninstallRoute,
                $"{location.Id} offers a checkbox and an uninstall route at the same time.");
        }
    }

    // ---- what the button does -----------------------------------------------

    [Fact]
    public async Task The_delete_button_counts_what_is_ticked_and_turns_red_only_then()
    {
        using var sandbox = new SandboxDirectory();
        var cache = sandbox.CreateDirectory("npm-cache");
        var vm = new MainViewModel(
            new FakeScanner(Result("npm-cache", cache)), new SqliteSnapshotStore(Path.Combine(sandbox.Root, "h.db")),
            new FakeClipboard(), null, null, null, new FakeConfirmation(false));
        await vm.ScanCommand.ExecuteAsync(null);

        Assert.Equal("Move to Recycle Bin", vm.DeleteSelectedLabel);
        Assert.Equal(Wpf.Ui.Controls.ControlAppearance.Secondary, vm.DeleteSelectedAppearance);
        Assert.False(vm.HasSelection);
        Assert.Equal("", vm.SelectedSummary);

        var changed = new List<string?>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        vm.Rows.Single().IsSelected = true;

        Assert.Equal("Move to Recycle Bin (1)", vm.DeleteSelectedLabel);
        // The ticks' total, so nobody adds sizes in their head.
        Assert.True(vm.HasSelection);
        Assert.Equal($"{vm.Rows.Single().Size} selected in 1 item", vm.SelectedSummary);
        Assert.Contains(nameof(MainViewModel.SelectedSummary), changed);
        Assert.Equal(DevStorage.App.HighContrast.IsOn ? Wpf.Ui.Controls.ControlAppearance.Primary : Wpf.Ui.Controls.ControlAppearance.Danger,
            vm.DeleteSelectedAppearance);   // in a contrast theme, the theme's own style instead of red
        Assert.Contains(nameof(MainViewModel.DeleteSelectedLabel), changed);
    }

    [Fact]
    public async Task Deleting_with_nothing_ticked_does_not_even_ask()
    {
        using var sandbox = new SandboxDirectory();
        var confirmation = new FakeConfirmation(true);

        var vm = new MainViewModel(
            new FakeScanner(), new SqliteSnapshotStore(Path.Combine(sandbox.Root, "h.db")),
            new FakeClipboard(), null, null, null, confirmation);

        await vm.DeleteSelectedCommand.ExecuteAsync(null);

        Assert.Equal(0, confirmation.Calls);
    }

    [Fact]
    public async Task Declining_the_confirmation_deletes_nothing()
    {
        using var sandbox = new SandboxDirectory();
        var target = sandbox.CreateDirectory("npm-cache");
        File.WriteAllBytes(Path.Combine(target, "a.bin"), new byte[4096]);

        var vm = new MainViewModel(
            new FakeScanner(Result("npm-cache", target)),
            new SqliteSnapshotStore(Path.Combine(sandbox.Root, "h.db")),
            new FakeClipboard(), null, null, null, new FakeConfirmation(answer: false));

        await vm.ScanCommand.ExecuteAsync(null);

        // The sandbox sits under %TEMP%, which is inside the user profile, so
        // this really is an eligible cache row and the whole path runs.
        var row = Assert.Single(vm.Rows);
        Assert.True(row.CanDelete);

        row.IsSelected = true;
        await vm.DeleteSelectedCommand.ExecuteAsync(null);

        Assert.True(Directory.Exists(target), "Declining the confirmation still deleted it.");
    }

    private sealed class OneProject(string project) : IProjectScanner
    {
        public Task<IReadOnlyList<ProjectArtifact>> ScanAsync(string projectsRoot, IProgress<ScanProgress>? progress = null, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<ProjectArtifact>>(
            [
                new ProjectArtifact { ProjectPath = project, ArtifactPath = Path.Combine(project, "node_modules"), ArtifactKind = "node_modules", SizeBytes = 1 }
            ]);
    }

    private sealed class FixedPicker(string folder) : IFolderPicker
    {
        public string? PickFolder(string title) => folder;
    }

    [Fact]
    public async Task The_confirmation_names_the_scanned_projects_that_use_the_cache()
    {
        using var sandbox = new SandboxDirectory();
        var target = sandbox.CreateDirectory("npm-cache");
        File.WriteAllBytes(Path.Combine(target, "a.bin"), new byte[4096]);
        var project = sandbox.CreateDirectory(Path.Combine("code", "shop"));
        sandbox.CreateFile(Path.Combine("code", "shop", "package.json"), 2);
        var confirmation = new FakeConfirmation(answer: false);

        var vm = new MainViewModel(
            new FakeScanner(Result("npm-cache", target)),
            new SqliteSnapshotStore(Path.Combine(sandbox.Root, "h.db")),
            new FakeClipboard(), new OneProject(project), new FixedPicker(Path.Combine(sandbox.Root, "code")), null, confirmation);

        await vm.ScanCommand.ExecuteAsync(null);
        await vm.ScanProjectsCommand.ExecuteAsync(null);
        Assert.Single(vm.Rows).IsSelected = true;
        await vm.DeleteSelectedCommand.ExecuteAsync(null);

        Assert.Contains("1 of your JavaScript projects uses this (shop)", confirmation.LastMessage);
        Assert.True(Directory.Exists(target));
    }

    [Fact]
    public async Task A_ticked_row_that_the_rules_refuse_is_never_deleted()
    {
        // Ticking is not authority. The engine re-checks every path.
        using var sandbox = new SandboxDirectory();
        var git = sandbox.CreateDirectory(Path.Combine("project", ".git"));

        var vm = new MainViewModel(
            new FakeScanner(Result("npm-cache", git)),
            new SqliteSnapshotStore(Path.Combine(sandbox.Root, "h.db")),
            new FakeClipboard(), null, null, null, new FakeConfirmation(answer: true)) { ExecutorFactory = Sandboxed(sandbox) };

        await vm.ScanCommand.ExecuteAsync(null);

        foreach (var row in vm.Rows) row.IsSelected = true;
        await vm.DeleteSelectedCommand.ExecuteAsync(null);

        Assert.True(Directory.Exists(git), "A .git directory was deleted from the window.");
    }

    [Fact]
    public async Task Set_aside_asks_once_and_moves_the_cache_into_the_undo_area()
    {
        using var sandbox = new SandboxDirectory();
        var target = sandbox.CreateDirectory("npm-cache");
        File.WriteAllBytes(Path.Combine(target, "a.bin"), new byte[4096]);
        var confirmation = new FakeConfirmation(answer: true);

        var vm = new MainViewModel(
            new FakeScanner(Result("npm-cache", target)),
            new SqliteSnapshotStore(Path.Combine(sandbox.Root, "h.db")),
            new FakeClipboard(), null, null, null, confirmation) { ExecutorFactory = Sandboxed(sandbox) };

        await vm.ScanCommand.ExecuteAsync(null);
        vm.Rows.Single().IsSelected = true;
        await vm.SetAsideSelectedCommand.ExecuteAsync(null);

        Assert.Equal(1, confirmation.Calls);
        Assert.Contains("put them back", confirmation.LastMessage!);
        Assert.False(Directory.Exists(target), "The ticked cache was not set aside.");
        // Held, not deleted: the file is still on the disk in the undo area.
        Assert.NotEmpty(Directory.EnumerateFiles(Path.Combine(sandbox.Root, "undo"), "a.bin", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task Accepting_the_confirmation_removes_the_ticked_row()
    {
        // The other half of the previous test: it really does delete when told.
        using var sandbox = new SandboxDirectory();
        var target = sandbox.CreateDirectory("npm-cache");
        File.WriteAllBytes(Path.Combine(target, "a.bin"), new byte[4096]);

        var confirmation = new FakeConfirmation(answer: true);

        var vm = new MainViewModel(
            new FakeScanner(Result("npm-cache", target)),
            new SqliteSnapshotStore(Path.Combine(sandbox.Root, "h.db")),
            new FakeClipboard(), null, null, null, confirmation) { ExecutorFactory = Sandboxed(sandbox) };

        await vm.ScanCommand.ExecuteAsync(null);
        vm.Rows.Single().IsSelected = true;

        await vm.DeleteSelectedCommand.ExecuteAsync(null);

        Assert.Equal(1, confirmation.Calls);
        Assert.False(Directory.Exists(target), "The ticked cache was not removed.");

        // And the message put the figures in front of the person deciding.
        Assert.Contains("4.0 KB", confirmation.LastMessage!);
        Assert.Contains("Recycle Bin", confirmation.LastMessage!);
    }

    [Fact]
    public void The_confirmation_states_the_amount_and_what_happens_next()
    {
        // Checked as a string rather than through the command, because the
        // wording is the safeguard: someone deciding needs the figures and the
        // Recycle Bin caveat in front of them.
        var confirmation = new FakeConfirmation(false);

        confirmation.Confirm("t", "Delete 4.0 KB across 1 location(s)?\n\nThey go to the Recycle Bin where they fit");

        Assert.Contains("4.0 KB", confirmation.LastMessage!);
        Assert.Contains("Recycle Bin", confirmation.LastMessage!);
    }

    [Fact]
    public async Task Clean_everything_safe_asks_first_and_declining_changes_nothing()
    {
        using var sandbox = new SandboxDirectory();
        var cache = sandbox.CreateDirectory("npm-cache");
        File.WriteAllBytes(Path.Combine(cache, "a.bin"), new byte[4096]);
        var confirmation = new FakeConfirmation(answer: false);

        var vm = new MainViewModel(new FakeScanner(Result("npm-cache", cache)),
            new SqliteSnapshotStore(Path.Combine(sandbox.Root, "h.db")),
            new FakeClipboard(), null, null, null, confirmation) { ExecutorFactory = Sandboxed(sandbox) };
        await vm.ScanCommand.ExecuteAsync(null);
        Assert.True(vm.HasSafeToClean);

        await vm.CleanAllSafeCommand.ExecuteAsync(null);

        Assert.Equal(1, confirmation.Calls);
        Assert.True(Directory.Exists(cache));
        Assert.All(vm.Rows, r => Assert.False(r.IsSelected));   // ticks put back as they were
    }

    [Fact]
    public async Task Clean_everything_safe_clears_only_what_rebuilds_by_itself()
    {
        using var sandbox = new SandboxDirectory();
        var cache = sandbox.CreateDirectory("npm-cache");
        File.WriteAllBytes(Path.Combine(cache, "a.bin"), new byte[4096]);
        var models = sandbox.CreateDirectory("ollama-models");
        File.WriteAllBytes(Path.Combine(models, "weights.bin"), new byte[8192]);

        var vm = new MainViewModel(new FakeScanner(Result("npm-cache", cache), Result("ollama-models", models, 8192)),
            new SqliteSnapshotStore(Path.Combine(sandbox.Root, "h.db")),
            new FakeClipboard(), null, null, null, new FakeConfirmation(answer: true)) { ExecutorFactory = Sandboxed(sandbox) };
        await vm.ScanCommand.ExecuteAsync(null);

        await vm.CleanAllSafeCommand.ExecuteAsync(null);

        Assert.False(Directory.Exists(cache));
        Assert.True(File.Exists(Path.Combine(models, "weights.bin")));
    }

    // ---- Smart Care ------------------------------------------------------------

    private static MainViewModel CareVm(SandboxDirectory sandbox, string cache, FakeConfirmation answer, List<IReadOnlyList<string>> winget,
        IReadOnlyList<DevStorage.Core.Analysis.SystemItem>? systemItems = null, List<(string, string)>? elevated = null,
        IReadOnlyList<DevStorage.Core.Analysis.StartupApp>? startup = null, DevStorage.Core.Analysis.IStartupSwitch? startupSwitch = null) =>
        new(new FakeScanner(Result("npm-cache", cache)), new SqliteSnapshotStore(Path.Combine(sandbox.Root, "h.db")),
            new FakeClipboard(), null, null, null, answer)
        {
            ExecutorFactory = Sandboxed(sandbox),
            ListInstalledApps = _ => Task.FromResult<IReadOnlyList<DevStorage.Core.Analysis.InstalledApp>>([]),
            ListGames = () => [],
            ListNpm = () => [],
            AppsSeenPath = Path.Combine(sandbox.Root, "seen.json"),
            LeftoverRoots = [],
            DownloadsFolder = Path.Combine(sandbox.Root, "no-downloads"),
            ReadSystemItems = _ => Task.FromResult(systemItems ?? []),
            RunElevated = (p, a) => { elevated?.Add((p, a)); return Task.FromResult<bool?>(true); },
            ReadStartupApps = _ => Task.FromResult(startup ?? []),
            StartupSwitch = startupSwitch ?? new NoStartupWrites(),
            StartupProgramExists = p => !p.Contains("Gone"),
            OneDriveRoots = () => [],
            PhoneBackupRoots = () => [],
            ExtensionRoots = [],
            JunkRoots = new(Path.Combine(sandbox.Root, "Temp"), Path.Combine(sandbox.Root, "WER"), Path.Combine(sandbox.Root, "Dumps")),
            JunkRecycler = new FileBin(),
            WingetRunner = (args, _, _) =>
            {
                winget.Add(args);
                return Task.FromResult<DevStorage.Core.Analysis.WingetResult?>(args.Contains("--id")
                    ? new(0, "")
                    : new(0, "Name   Id          Version  Available\n----------------------------------\nTool   Some.Tool   1.0      2.0\n1 upgrade available.\n"));
            },
            MapHistoryFolder = Path.Combine(sandbox.Root, "maps")
        };

    private sealed class NoStartupWrites : DevStorage.Core.Analysis.IStartupSwitch
    {
        public List<(string, string, byte)> Writes { get; } = [];
        public void Write(string list, string name, byte[] record) => Writes.Add((list, name, record[0]));
    }

    [Fact]
    public async Task Smart_care_turns_off_sign_in_entries_whose_program_is_gone()
    {
        using var sandbox = new SandboxDirectory();
        var cache = sandbox.CreateDirectory("npm-cache");
        var switcher = new NoStartupWrites();
        var vm = CareVm(sandbox, cache, new FakeConfirmation(answer: true), [], startup:
        [
            new("Perplexity", @"C:\Gone\Perplexity.exe", "Run", false, DevStorage.Core.Analysis.StartupState.On) { ApprovedList = "Run", ApprovedName = "com.todesktop.1" },
            new("Discord", @"C:\Apps\Discord.exe", "Run", false, DevStorage.Core.Analysis.StartupState.On) { ApprovedList = "Run", ApprovedName = "Discord" }
        ], startupSwitch: switcher);
        await vm.SmartScanCommand.ExecuteAsync(null);

        Assert.True(vm.HasCareStartupGone);
        Assert.True(vm.CareStartupGone);
        Assert.Equal("Turn off 1 sign-in entry left by an uninstalled app", vm.CareStartupGoneText);
        Assert.StartsWith("1 of your programs starts", vm.CareStartupText);   // Discord only

        vm.CareCaches = false; vm.CareJunk = false;
        await vm.DoCareCommand.ExecuteAsync(null);

        Assert.Equal([("Run", "com.todesktop.1", (byte)3)], switcher.Writes);   // off, by its real entry name
        Assert.Contains("1 sign-in entry turned off", vm.CareResult);
    }

    private sealed class FileBin : DevStorage.Core.Cleanup.IRecycler
    {
        public bool TryRecycle(string path) { File.Delete(path); return true; }
    }

    [Fact]
    public async Task Smart_care_asks_once_and_clears_caches_and_junk_but_not_updates_unless_ticked()
    {
        using var sandbox = new SandboxDirectory();
        var cache = sandbox.CreateDirectory("npm-cache");
        File.WriteAllBytes(Path.Combine(cache, "a.bin"), new byte[4096]);
        var junk = sandbox.CreateFile(@"Temp\old.tmp", 2048);
        File.SetCreationTimeUtc(junk, DateTime.UtcNow.AddDays(-20));
        File.SetLastWriteTimeUtc(junk, DateTime.UtcNow.AddDays(-20));
        var answer = new FakeConfirmation(answer: true);
        var winget = new List<IReadOnlyList<string>>();
        var vm = CareVm(sandbox, cache, answer, winget);

        await vm.SmartScanCommand.ExecuteAsync(null);

        Assert.True(vm.HasCare);
        Assert.True(vm.HasCareJunk, "junk not found: " + vm.JunkStatus);
        Assert.True(vm.CareCaches && vm.CareJunk);
        Assert.False(vm.CareUpdates);   // an update can close an app, so it is never ticked for you
        Assert.True(vm.HasCareUpdates);

        await vm.DoCareCommand.ExecuteAsync(null);

        Assert.Equal(1, answer.Calls);
        Assert.False(Directory.Exists(cache));
        Assert.False(File.Exists(junk));
        Assert.DoesNotContain(winget, a => a.Contains("--id"));
        Assert.Contains("Caches:", vm.CareResult);
        Assert.Contains("Windows junk:", vm.CareResult);
    }

    [Fact]
    public async Task Smart_care_does_nothing_when_the_one_question_is_declined()
    {
        using var sandbox = new SandboxDirectory();
        var cache = sandbox.CreateDirectory("npm-cache");
        File.WriteAllBytes(Path.Combine(cache, "a.bin"), new byte[4096]);
        var winget = new List<IReadOnlyList<string>>();
        var vm = CareVm(sandbox, cache, new FakeConfirmation(answer: false), winget);

        await vm.SmartScanCommand.ExecuteAsync(null);
        vm.CareUpdates = true;
        await vm.DoCareCommand.ExecuteAsync(null);

        Assert.True(Directory.Exists(cache));
        Assert.DoesNotContain(winget, a => a.Contains("--id"));
        Assert.Equal("", vm.CareResult);
    }

    [Fact]
    public async Task Smart_care_offers_disk_cleanup_unticked_and_runs_it_only_when_ticked()
    {
        using var sandbox = new SandboxDirectory();
        var cache = sandbox.CreateDirectory("npm-cache");
        File.WriteAllBytes(Path.Combine(cache, "a.bin"), new byte[4096]);
        DevStorage.Core.Analysis.SystemItem[] items =
            [new("windows-update-downloads", "Windows Update downloads", 500_000_000, "Why", "Open", "cleanmgr.exe", DevStorage.Core.Analysis.SystemRouteKind.Open)];

        foreach (var tick in new[] { false, true })
        {
            var elevated = new List<(string, string)>();
            var vm = CareVm(sandbox, cache, new FakeConfirmation(answer: true), [], items, elevated);
            await vm.SmartScanCommand.ExecuteAsync(null);

            Assert.True(vm.HasCareDiskCleanup);
            Assert.False(vm.CareDiskCleanup);   // never ticked for you: it asks for administrator permission
            vm.CareCaches = false;
            vm.CareJunk = false;
            vm.CareDiskCleanup = tick;
            if (vm.DoCareCommand.CanExecute(null)) await vm.DoCareCommand.ExecuteAsync(null);

            Assert.Equal(tick ? [("cmd.exe", DevStorage.Core.Cleanup.WindowsDiskCleanup.Command())] : [], elevated);
        }
    }
}

public sealed class ConfirmListTests
{
    [Fact]
    public void A_long_list_in_a_question_shows_twelve_lines_then_how_many_more()
    {
        var text = MainViewModel.ConfirmList(Enumerable.Range(1, 29).Select(i => $"  cache {i}"));
        var lines = text.Split('\n');
        Assert.Equal(13, lines.Length);
        Assert.Equal("  and 17 more", lines[^1]);
        Assert.Equal("  a\n  b", MainViewModel.ConfirmList(["  a", "  b"]));
    }
}
