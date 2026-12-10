using DevStorage.App;
using DevStorage.App.ViewModels;
using DevStorage.Core.Analysis;
using DevStorage.Core.Models;
using DevStorage.Core.Scanning;

namespace DevStorage.Tests;

public sealed class AppsPanelTests
{
    private sealed class EmptyScanner : IKnownLocationScanner
    {
        public Task<IReadOnlyList<ScanResult>> ScanAsync(IProgress<ScanProgress>? progress = null, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<ScanResult>>([]);
    }

    private sealed class FakeClipboard : IClipboard { public void SetText(string text) { } }

    private sealed class Answer(bool yes) : IConfirmation
    {
        public int Asked;
        public bool Confirm(string title, string message) { Asked++; return yes; }
    }

    private static InstalledApp App(string name, long bytes, string? uninstall) =>
        new(name, "Pub", "1.0", bytes, true, null, DateTime.UtcNow.AddDays(-400), null, uninstall, false);

    private static (MainViewModel Vm, List<(string, string)> Started) Build(bool confirm, params InstalledApp[] apps)
    {
        var started = new List<(string, string)>();
        var vm = new MainViewModel(new EmptyScanner(), null, new FakeClipboard(), confirmation: new Answer(confirm))
        {
            ListGames = () => [],
            ListNpm = () => [],
            ListInstalledApps = _ => Task.FromResult<IReadOnlyList<InstalledApp>>(apps),
            AppsSeenPath = Path.Combine(Path.GetTempPath(), "ds-seen-" + Guid.NewGuid().ToString("N") + ".json"),
            LeftoverRoots = [],
            DownloadsFolder = Path.Combine(Path.GetTempPath(), "ds-no-downloads-" + Guid.NewGuid().ToString("N")),   // never the owner's
            StartProgram = (p, a) => { started.Add((p, a)); return true; },
            RunAndWait = (p, a) => { started.Add((p, a)); return Task.FromResult(true); },
            UninstallerExists = _ => true
        };
        return (vm, started);
    }

    [Fact]
    public async Task Games_are_listed_with_apps_and_only_their_launchers_own_uninstall_can_be_opened()
    {
        var started = new List<(string, string)>();
        var vm = new MainViewModel(new EmptyScanner(), null, new FakeClipboard(), confirmation: new Answer(false))
        {
            ListGames = () =>
            [
                new DevStorage.Core.Analysis.InstalledGame(DevStorage.Core.Analysis.GameStore.Steam, "Dota 2", @"D:\Steam\dota", 40L << 30,
                    DateTime.UtcNow.AddDays(-200), "steam://uninstall/570", "Steam"),
                new DevStorage.Core.Analysis.InstalledGame(DevStorage.Core.Analysis.GameStore.Epic, "Fortnite", @"C:\Epic\Fortnite", 25L << 30,
                    null, null, "Epic Games Launcher")
            ],
            ListInstalledApps = _ => Task.FromResult<IReadOnlyList<InstalledApp>>([]),
            ListNpm = () => [],
            AppsSeenPath = Path.Combine(Path.GetTempPath(), "ds-seen-" + Guid.NewGuid().ToString("N") + ".json"),
            LeftoverRoots = [],
            DownloadsFolder = Path.Combine(Path.GetTempPath(), "ds-no-downloads-" + Guid.NewGuid().ToString("N")),
            StartProgram = (p, a) => { started.Add((p, a)); return true; }
        };

        await vm.ListAppsCommand.ExecuteAsync(null);

        Assert.Equal(["Dota 2", "Fortnite"], vm.GameRows.Select(g => g.Name));
        Assert.Equal("Steam · played 6 months ago", vm.GameRows[0].Detail);
        Assert.Equal("Remove with Steam", vm.GameRows[0].RemoveLabel);
        Assert.False(vm.GameRows[1].HasRoute);
        Assert.Equal("Remove it in Epic Games Launcher", vm.GameRows[1].RemoveLabel);
        Assert.StartsWith("2 games take 65.0 GB", vm.GamesStatus);

        vm.RemoveGameCommand.Execute("steam://uninstall/570");
        vm.RemoveGameCommand.Execute(@"C:\Windows\System32\cmd.exe");   // anything else is refused
        Assert.Equal([("steam://uninstall/570", "")], started);
    }

    [Fact]
    public async Task Installers_in_downloads_for_installed_apps_are_shown_and_open_selected_in_explorer()
    {
        using var downloads = new SandboxDirectory();
        downloads.CreateFile("ZoomInstallerFull.exe", 6 * 1024 * 1024);
        downloads.CreateFile("SteamSetup.exe", 6 * 1024 * 1024);   // Steam is not installed
        var started = new List<(string, string)>();
        var vm = new MainViewModel(new EmptyScanner(), null, new FakeClipboard(), confirmation: new Answer(false))
        {
            ListGames = () => [],
            ListNpm = () => [],
            ListInstalledApps = _ => Task.FromResult<IReadOnlyList<InstalledApp>>([App("Zoom Workplace", 300_000_000, null)]),
            AppsSeenPath = Path.Combine(Path.GetTempPath(), "ds-seen-" + Guid.NewGuid().ToString("N") + ".json"),
            LeftoverRoots = [],
            DownloadsFolder = downloads.Root,
            StartProgram = (p, a) => { started.Add((p, a)); return true; }
        };

        await vm.ListAppsCommand.ExecuteAsync(null);

        var row = Assert.Single(vm.UsedInstallerRows);
        Assert.Equal("ZoomInstallerFull.exe", row.AppName);
        Assert.Contains("Zoom Workplace", row.Detail);
        Assert.StartsWith("1 installer in Downloads is for a program you already installed, 6.0 MB", vm.UsedInstallersStatus);

        vm.ShowFileInExplorerCommand.Execute(row.Path);
        Assert.Equal(("explorer.exe", $"/select,\"{row.Path}\""), Assert.Single(started));
        Assert.True(File.Exists(row.Path));   // shown, never removed
    }

    [Fact]
    public async Task Apps_are_listed_largest_first_with_when_they_were_last_used()
    {
        var (vm, _) = Build(false, App("Big game", 50_000_000_000, "\"C:\\g\\unins.exe\""), App("Small tool", 1_000_000, "\"C:\\t\\u.exe\""));

        await vm.ListAppsCommand.ExecuteAsync(null);

        Assert.Equal(["Big game", "Small tool"], vm.AppRows.Select(r => r.Name));
        Assert.Contains("used 1 years ago", vm.AppRows[0].Detail.Replace("13 months", "1 years"));
        Assert.Contains("2 apps", vm.AppsStatus);
        Assert.Contains("Nothing was changed", vm.AppsStatus);
    }

    [Fact]
    public async Task Declining_the_question_starts_nothing()
    {
        var (vm, started) = Build(false, App("Game", 10, "\"C:\\g\\unins.exe\" /x"));
        await vm.ListAppsCommand.ExecuteAsync(null);

        await vm.UninstallAppCommand.ExecuteAsync(vm.AppRows[0]);

        Assert.Empty(started);
    }

    [Fact]
    public async Task Confirming_starts_the_apps_own_uninstaller()
    {
        var (vm, started) = Build(true, App("Game", 10, "\"C:\\g\\unins.exe\" /x"));
        await vm.ListAppsCommand.ExecuteAsync(null);

        await vm.UninstallAppCommand.ExecuteAsync(vm.AppRows[0]);

        Assert.Equal([("C:\\g\\unins.exe", "/x")], started);
        Assert.StartsWith("Game is still installed", vm.AppsStatus);   // the fake list still has it
    }

    [Fact]
    public async Task After_the_uninstaller_finishes_the_list_refreshes_and_the_app_is_gone()
    {
        IReadOnlyList<InstalledApp> installed = [App("Game", 10, "\"C:\\g\\unins.exe\" /x"), App("Editor", 5, "\"C:\\e\\u.exe\"")];
        var vm = new MainViewModel(new EmptyScanner(), null, new FakeClipboard(), confirmation: new Answer(true))
        {
            ListGames = () => [],
            ListNpm = () => [],
            ListInstalledApps = _ => Task.FromResult(installed),
            AppsSeenPath = Path.Combine(Path.GetTempPath(), "ds-seen-" + Guid.NewGuid().ToString("N") + ".json"),
            LeftoverRoots = [],
            DownloadsFolder = Path.Combine(Path.GetTempPath(), "ds-no-downloads-" + Guid.NewGuid().ToString("N")),
            UninstallerExists = _ => true,
            RunAndWait = (_, _) => { installed = [installed[1]]; return Task.FromResult(true); }
        };
        await vm.ListAppsCommand.ExecuteAsync(null);

        await vm.UninstallAppCommand.ExecuteAsync(vm.AppRows[0]);

        Assert.Equal(["Editor"], vm.AppRows.Select(r => r.Name));
        Assert.Equal("Game was uninstalled. Anything it left behind shows under Leftovers.", vm.AppsStatus);
    }

    [Fact]
    public async Task An_app_whose_uninstaller_is_already_gone_is_refreshed_away_without_asking()
    {
        IReadOnlyList<InstalledApp> installed = [App("Ollama", 10, "\"C:\\o\\unins000.exe\"")];
        var answer = new Answer(true);
        var ran = new List<string>();
        var vm = new MainViewModel(new EmptyScanner(), null, new FakeClipboard(), confirmation: answer)
        {
            ListGames = () => [],
            ListNpm = () => [],
            ListInstalledApps = _ => Task.FromResult(installed),
            AppsSeenPath = Path.Combine(Path.GetTempPath(), "ds-seen-" + Guid.NewGuid().ToString("N") + ".json"),
            LeftoverRoots = [],
            DownloadsFolder = Path.Combine(Path.GetTempPath(), "ds-no-downloads-" + Guid.NewGuid().ToString("N")),
            UninstallerExists = _ => false,
            RunAndWait = (p, _) => { ran.Add(p); return Task.FromResult(true); }
        };
        await vm.ListAppsCommand.ExecuteAsync(null);
        Assert.StartsWith("Already removed; Windows' list has not caught up · ", vm.AppRows[0].Detail);
        installed = [];   // removed outside the list, as Ollama's own uninstaller did

        await vm.UninstallAppCommand.ExecuteAsync(vm.AppRows[0]);

        Assert.Empty(ran);
        Assert.Equal(0, answer.Asked);
        Assert.Empty(vm.AppRows);
        Assert.Equal("Ollama is already uninstalled; the list is up to date.", vm.AppsStatus);
    }

    [Fact]
    public async Task An_uninstall_command_that_cannot_be_understood_opens_Windows_settings_instead()
    {
        var (vm, started) = Build(true, App("Odd", 10, "rundll32 thing"));
        await vm.ListAppsCommand.ExecuteAsync(null);

        await vm.UninstallAppCommand.ExecuteAsync(vm.AppRows[0]);

        Assert.Equal([("ms-settings:appsfeatures", "")], started);
    }

    [Fact]
    public async Task Uninstall_selected_asks_once_and_runs_each_uninstaller_in_turn()
    {
        var ran = new List<string>();
        var answer = new Answer(true);
        var vm = new MainViewModel(new EmptyScanner(), null, new FakeClipboard(), confirmation: answer)
        {
            ListGames = () => [],
            ListNpm = () => [],
            ListInstalledApps = _ => Task.FromResult<IReadOnlyList<InstalledApp>>(
                [App("Game", 500, "\"C:/g/unins.exe\""), App("Tool", 300, "MsiExec.exe /X{AB}"), App("Odd", 100, "rundll32 x")]),
            AppsSeenPath = Path.Combine(Path.GetTempPath(), "ds-seen-" + Guid.NewGuid().ToString("N") + ".json"),
            LeftoverRoots = [],
            RunAndWait = (p, _) => { ran.Add(p); return Task.FromResult(true); }
        };
        await vm.ListAppsCommand.ExecuteAsync(null);
        foreach (var r in vm.AppRows) r.IsSelected = true;

        await vm.UninstallSelectedCommand.ExecuteAsync(null);

        Assert.Equal(1, answer.Asked);
        Assert.Equal(["C:/g/unins.exe", "msiexec.exe"], ran);
        Assert.Contains("Odd", vm.AppsStatus);
    }

    [Fact]
    public async Task Nothing_runs_when_the_question_is_declined_or_nothing_is_ticked()
    {
        var ran = new List<string>();
        var vm = new MainViewModel(new EmptyScanner(), null, new FakeClipboard(), confirmation: new Answer(false))
        {
            ListGames = () => [],
            ListNpm = () => [],
            ListInstalledApps = _ => Task.FromResult<IReadOnlyList<InstalledApp>>([App("Game", 500, "\"C:/g/unins.exe\"")]),
            AppsSeenPath = Path.Combine(Path.GetTempPath(), "ds-seen-" + Guid.NewGuid().ToString("N") + ".json"),
            LeftoverRoots = [],
            RunAndWait = (p, _) => { ran.Add(p); return Task.FromResult(true); }
        };
        await vm.ListAppsCommand.ExecuteAsync(null);

        await vm.UninstallSelectedCommand.ExecuteAsync(null);   // nothing ticked
        Assert.Contains("Tick the apps", vm.AppsStatus);

        vm.AppRows[0].IsSelected = true;
        await vm.UninstallSelectedCommand.ExecuteAsync(null);   // declined
        Assert.Empty(ran);
    }
}

public sealed class LeftoverPanelTests
{
    private sealed class EmptyScanner : IKnownLocationScanner
    {
        public Task<IReadOnlyList<ScanResult>> ScanAsync(IProgress<ScanProgress>? progress = null, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<ScanResult>>([]);
    }

    private sealed class FakeClipboard : IClipboard { public void SetText(string text) { } }

    private static InstalledApp App(string name) => new(name, null, "1", 10, false, null, null, null, "\"C:/u.exe\"", false);

    [Fact]
    public async Task A_folder_left_by_an_app_uninstalled_since_last_time_is_shown_and_kept()
    {
        using var s = new SandboxDirectory();
        var leftover = s.CreateFile("Roaming/Old Game/save.dat", 2000);
        s.AgeAll(TimeSpan.FromDays(90));
        IReadOnlyList<InstalledApp> installed = [App("Old Game"), App("Editor")];
        var vm = new MainViewModel(new EmptyScanner(), null, new FakeClipboard())
        {
            ListGames = () => [],
            ListNpm = () => [],
            ListInstalledApps = _ => Task.FromResult(installed),
            AppsSeenPath = Path.Combine(s.Root, "seen.json"),
            LeftoverRoots = [Path.Combine(s.Root, "Roaming")]
        };

        await vm.ListAppsCommand.ExecuteAsync(null);
        Assert.Empty(vm.LeftoverRows);
        Assert.Contains("remembered", vm.LeftoversStatus);

        installed = [App("Editor")];   // Old Game was uninstalled
        await vm.ListAppsCommand.ExecuteAsync(null);

        var row = Assert.Single(vm.LeftoverRows);
        Assert.Equal("Old Game", row.AppName);
        Assert.True(File.Exists(leftover));
        Assert.Contains("nothing was changed", vm.LeftoversStatus);
    }

    private sealed class Answer(bool yes) : IConfirmation
    {
        public int Asked { get; private set; }
        public bool Confirm(string title, string message) { Asked++; return yes; }
    }

    /// <summary>Removes the generated folder for real, as the Recycle Bin would move it.</summary>
    private sealed class GeneratedBin : DevStorage.Core.Cleanup.IRecycler
    {
        public bool TryRecycle(string path) { Directory.Delete(path, recursive: true); return true; }
    }

    [Fact]
    public async Task A_leftover_folder_goes_to_the_Recycle_Bin_only_after_saying_yes()
    {
        using var s = new SandboxDirectory();
        var leftover = s.CreateFile("Roaming/Old Game/save.dat", 2000);
        s.AgeAll(TimeSpan.FromDays(90));
        IReadOnlyList<InstalledApp> installed = [App("Old Game"), App("Editor")];
        var answer = new Answer(false);
        var vm = new MainViewModel(new EmptyScanner(), null, new FakeClipboard(), confirmation: answer)
        {
            ListGames = () => [],
            ListNpm = () => [],
            ListInstalledApps = _ => Task.FromResult(installed),
            AppsSeenPath = Path.Combine(s.Root, "seen.json"),
            LeftoverRoots = [Path.Combine(s.Root, "Roaming")],
            LeftoverRecycler = new GeneratedBin()
        };
        await vm.ListAppsCommand.ExecuteAsync(null);
        installed = [App("Editor")];
        await vm.ListAppsCommand.ExecuteAsync(null);
        var row = Assert.Single(vm.LeftoverRows);

        await vm.RemoveLeftoverCommand.ExecuteAsync(row);   // declined
        Assert.True(File.Exists(leftover));
        Assert.Single(vm.LeftoverRows);

        var yes = new MainViewModel(new EmptyScanner(), null, new FakeClipboard(), confirmation: new Answer(true))
        {
            ListGames = () => [],
            ListNpm = () => [],
            ListInstalledApps = _ => Task.FromResult(installed),
            LeftoverRoots = [Path.Combine(s.Root, "Roaming")],   // the engine's leftover rule only allows these folders
            LeftoverRecycler = new GeneratedBin()
        };
        await yes.RemoveLeftoverCommand.ExecuteAsync(row);
        Assert.False(Directory.Exists(Path.Combine(s.Root, "Roaming", "Old Game")));
        Assert.StartsWith("Moved ", yes.LeftoversStatus);

        // Gone already (removed elsewhere): said, not crashed.
        await yes.RemoveLeftoverCommand.ExecuteAsync(row);
        Assert.Contains("could not be moved", yes.LeftoversStatus);
    }
}

public sealed class StartupPanelTests
{
    private sealed class Answer(bool yes) : IConfirmation
    {
        public bool Confirm(string title, string message) => yes;
    }

    private sealed class EmptyScanner : IKnownLocationScanner
    {
        public Task<IReadOnlyList<ScanResult>> ScanAsync(IProgress<ScanProgress>? progress = null, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<ScanResult>>([]);
    }

    private sealed class FakeClipboard : IClipboard { public void SetText(string text) { } }

    [Fact]
    public async Task Startup_apps_are_listed_with_their_state_and_settings_opens_Windows_page()
    {
        var started = new List<string>();
        var vm = new MainViewModel(new EmptyScanner(), null, new FakeClipboard())
        {
            ReadStartupApps = _ => Task.FromResult<IReadOnlyList<StartupApp>>(
            [
                new("Chat", "C:/chat.exe", "Run", false, StartupState.On) { ApprovedList = "Run", ApprovedName = "Chat" },
                new("Updater", "C:/up.exe", "Run (all users)", true, StartupState.Off),
                new("Odd", "C:/odd.exe", "Run", false, StartupState.Unknown)
            ]),
            StartProgram = (p, _) => { started.Add(p); return true; }
        };

        await vm.ListStartupAppsCommand.ExecuteAsync(null);
        vm.OpenStartupSettingsCommand.Execute(null);

        Assert.Equal(["Starts at sign-in", "Turned off", "State not known"], vm.StartupRows.Select(r => r.State));
        Assert.Contains("1 program starts", vm.StartupStatus);
        Assert.Contains("turning it back on undoes it", vm.StartupStatus);
        Assert.Equal(["ms-settings:startupapps"], started);
        // Only your own, readable entries get a switch.
        Assert.Equal([true, false, false], vm.StartupRows.Select(r => r.CanSwitch));
    }

    /// <summary>The on/off records in memory, read back like Windows would.</summary>
    private sealed class FakeApproved : DevStorage.Core.Analysis.IStartupSwitch
    {
        public Dictionary<string, byte[]> Records { get; } = [];
        public void Write(string list, string name, byte[] record) => Records[list + "|" + name] = record;
        public StartupState StateOf(string list, string name) =>
            StartupApps.StateFrom(Records.TryGetValue(list + "|" + name, out var r) ? r : null);
    }

    /// <summary>Scheduled tasks in memory; one belongs to the system and refuses, as a real one would.</summary>
    private sealed class FakeTasks : DevStorage.Core.Analysis.ITaskScheduler
    {
        public Dictionary<string, bool> Enabled { get; } = new() { [@"\Vendor\Updater"] = true, [@"\SystemThing"] = true };
        public IReadOnlyList<DevStorage.Core.Analysis.StartupTask> ListStartupTasks() =>
            Enabled.Select(e => new DevStorage.Core.Analysis.StartupTask(e.Key.Split('\\')[^1], e.Key, "C:/u.exe", e.Value, false)).ToList();
        public bool SetEnabled(string path, bool enabled)
        {
            if (path == @"\SystemThing") return false;
            Enabled[path] = enabled;
            return true;
        }
    }

    [Fact]
    public async Task Startup_entries_whose_program_is_gone_are_marked_and_counted()
    {
        var vm = new MainViewModel(new EmptyScanner(), null, new FakeClipboard(), confirmation: new Answer(false))
        {
            StartupProgramExists = p => !p.Contains("Gone"),
            ReadStartupApps = _ => Task.FromResult<IReadOnlyList<StartupApp>>(
            [
                new("Old app", @"""C:\Gone\old.exe"" --tray", "Run", false, StartupState.On) { ApprovedList = "Run", ApprovedName = "Old app" },
                new("Chat", @"""C:\Apps\chat.exe""", "Run", false, StartupState.On) { ApprovedList = "Run", ApprovedName = "Chat" }
            ])
        };
        await vm.ListStartupAppsCommand.ExecuteAsync(null);

        Assert.StartsWith("Its program is no longer on this PC · ", vm.StartupRows.Single(r => r.Name == "Old app").Detail);
        Assert.DoesNotContain("no longer on this PC", vm.StartupRows.Single(r => r.Name == "Chat").Detail);
        Assert.EndsWith("1 of them points to a program that is no longer on this PC; turn it off.", vm.StartupStatus);
    }

    [Fact]
    public async Task An_all_users_task_is_switched_by_schtasks_after_administrator_permission()
    {
        var tasks = new FakeTasks();
        var elevated = new List<(string, string)>();
        var vm = new MainViewModel(new EmptyScanner(), null, new FakeClipboard(), confirmation: new Answer(true))
        {
            TaskScheduler = tasks,
            StartupProgramExists = _ => true,
            ReadStartupApps = _ => Task.FromResult(StartupApps.FromTasks(tasks)),
            RunElevated = (p, a) => { elevated.Add((p, a)); return Task.FromResult<bool?>(true); }
        };
        await vm.ListStartupAppsCommand.ExecuteAsync(null);

        await vm.SwitchStartupCommand.ExecuteAsync(vm.StartupRows.Single(r => r.Name == "SystemThing"));

        Assert.Equal([("schtasks.exe", "/Change /TN \"\\SystemThing\" /DISABLE")], elevated);
        Assert.StartsWith("SystemThing will no longer start", vm.StartupStatus);
    }

    [Fact]
    public async Task A_scheduled_task_can_be_switched_off_and_on_and_a_system_one_is_explained()
    {
        var tasks = new FakeTasks();
        var vm = new MainViewModel(new EmptyScanner(), null, new FakeClipboard(), confirmation: new Answer(false))
        {
            TaskScheduler = tasks,
            StartupProgramExists = _ => true,
            ReadStartupApps = _ => Task.FromResult(StartupApps.FromTasks(tasks))
        };
        await vm.ListStartupAppsCommand.ExecuteAsync(null);
        var updater = vm.StartupRows.Single(r => r.Name == "Updater");
        Assert.True(updater.CanSwitch && updater.IsOn);
        Assert.StartsWith("Scheduled task", updater.Detail);

        await vm.SwitchStartupCommand.ExecuteAsync(updater);
        Assert.False(tasks.Enabled[@"\Vendor\Updater"]);
        Assert.False(vm.StartupRows.Single(r => r.Name == "Updater").IsOn);

        await vm.SwitchStartupCommand.ExecuteAsync(vm.StartupRows.Single(r => r.Name == "Updater"));
        Assert.True(tasks.Enabled[@"\Vendor\Updater"]);

        await vm.SwitchStartupCommand.ExecuteAsync(vm.StartupRows.Single(r => r.Name == "SystemThing"));
        Assert.True(tasks.Enabled[@"\SystemThing"]);
        Assert.Contains("An administrator can change it in Task Scheduler", vm.StartupStatus);
    }

    [Fact]
    public async Task A_switch_turns_your_own_startup_program_off_and_back_on_and_never_an_all_users_one()
    {
        var approved = new FakeApproved();
        var vm = new MainViewModel(new EmptyScanner(), null, new FakeClipboard())
        {
            StartupSwitch = approved,
            ReadStartupApps = _ => Task.FromResult<IReadOnlyList<StartupApp>>(
            [
                new StartupApp("Chat", "C:/chat.exe", "Run", false, approved.StateOf("Run", "Chat")) { ApprovedList = "Run", ApprovedName = "Chat" },
                new StartupApp("Updater", "C:/up.exe", "Run (all users)", true, StartupState.On) { ApprovedList = "Run", ApprovedName = "Updater" }
            ])
        };
        await vm.ListStartupAppsCommand.ExecuteAsync(null);

        await vm.SwitchStartupCommand.ExecuteAsync(vm.StartupRows[0]);
        Assert.Equal(StartupState.Off, approved.StateOf("Run", "Chat"));
        Assert.False(vm.StartupRows[0].IsOn);
        Assert.Equal("Chat will no longer start when you sign in. Nothing was removed; switch it back on any time.", vm.StartupStatus);

        await vm.SwitchStartupCommand.ExecuteAsync(vm.StartupRows[0]);
        Assert.Equal(StartupState.On, approved.StateOf("Run", "Chat"));
        Assert.True(vm.StartupRows[0].IsOn);

        await vm.SwitchStartupCommand.ExecuteAsync(vm.StartupRows[1]);
        Assert.DoesNotContain("Run|Updater", approved.Records.Keys);
        Assert.Equal("Updater could not be switched here. Change it in Windows' Startup apps.", vm.StartupStatus);
    }
}
