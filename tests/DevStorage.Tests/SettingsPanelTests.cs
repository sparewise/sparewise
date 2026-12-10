using DevStorage.Core.Analysis;
using DevStorage.App;
using DevStorage.App.ViewModels;
using DevStorage.Core.Engine;
using DevStorage.Core.Models;
using DevStorage.Core.Scanning;

namespace DevStorage.Tests;

/// <summary>
/// The Settings screen. The settings file is in a sandbox, the sign-in switch
/// and the drive are fakes, so the real file and registry are never touched.
/// </summary>
public sealed class SettingsPanelTests
{
    private const long Gb = PolicySettings.Gigabyte;

    private sealed class EmptyScanner : IKnownLocationScanner
    {
        public Task<IReadOnlyList<ScanResult>> ScanAsync(IProgress<ScanProgress>? progress = null, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<ScanResult>>([]);
    }

    private sealed class FakeClipboard : IClipboard { public void SetText(string text) { } }

    private sealed class FakePicker(string? folder) : IFolderPicker
    {
        public string? PickFolder(string title) => folder;
    }

    private sealed class FakeStartup(string? error = null) : IStartupRegistration
    {
        public bool IsEnabled { get; private set; }
        public int Calls { get; private set; }

        public string? Set(bool enabled)
        {
            Calls++;
            if (error is not null) return error;
            IsEnabled = enabled;
            return null;
        }
    }

    private static MainViewModel Vm(SandboxDirectory s, FakeStartup startup, string? pickedFolder = null, long free = 30 * Gb) =>
        new(new EmptyScanner(), clipboard: new FakeClipboard(), folderPicker: new FakePicker(pickedFolder))
        {
            PolicyPath = Path.Combine(s.Root, "policy.json"),
            Assistants = () => [],   // never the owner's assistant settings
            Startup = startup,
            SettingsDrive = () => new DriveCapacity { Name = "C:\\", TotalBytes = 500 * Gb, FreeBytes = free },
            GradleHome = Path.Combine(s.Root, "no-gradle"),
            DockerConfigPath = Path.Combine(s.Root, "no-docker", "daemon.json"),
            ActionStore = new SystemActionStore(Path.Combine(s.Root, "actions"))   // never the owner's record
        };

    [Fact]
    public void With_no_settings_file_everything_is_off_and_says_so()
    {
        using var s = new SandboxDirectory();
        var vm = Vm(s, new FakeStartup());

        vm.OpenSettingsCommand.Execute(null);

        Assert.True(vm.ShowSettings);
        Assert.False(vm.AutopilotOn);
        Assert.False(vm.AgentsMayChangeWithoutAsking);
        Assert.Contains("Autopilot is off", vm.SettingsExplanation);
        Assert.Equal("", vm.SettingsFileProblem);
    }

    [Fact]
    public void Turning_autopilot_on_and_saving_writes_a_file_the_engine_reads()
    {
        using var s = new SandboxDirectory();
        var startup = new FakeStartup();
        var vm = Vm(s, startup);
        vm.OpenSettingsCommand.Execute(null);

        vm.AutopilotOn = true;
        vm.AutopilotFloorText = "40";
        vm.StartAtSignIn = true;
        vm.SaveSettingsCommand.Execute(null);

        var policy = PlanStore.LoadPolicy(vm.PolicyPath);
        Assert.Equal(40 * Gb, policy.AutopilotFloorBytes);
        Assert.True(policy.AllowUnattendedReversible);
        Assert.True(startup.IsEnabled);
        Assert.StartsWith("Settings saved.", vm.StatusText);
        Assert.Contains("below 40 GB", vm.SettingsExplanation);
    }

    [Fact]
    public void Autopilot_locks_the_agent_switch_on_and_releases_it_back_to_off()
    {
        using var s = new SandboxDirectory();
        var vm = Vm(s, new FakeStartup());
        vm.OpenSettingsCommand.Execute(null);

        vm.AutopilotOn = true;
        Assert.True(vm.AgentsMayChangeWithoutAsking);
        Assert.False(vm.AgentSwitchEditable);

        vm.AutopilotOn = false;
        Assert.False(vm.AgentsMayChangeWithoutAsking);
        Assert.True(vm.AgentSwitchEditable);
    }

    [Fact]
    public void An_agent_choice_made_before_autopilot_survives_turning_autopilot_off()
    {
        using var s = new SandboxDirectory();
        var vm = Vm(s, new FakeStartup());
        vm.OpenSettingsCommand.Execute(null);

        vm.AgentsMayChangeWithoutAsking = true;
        vm.AutopilotOn = true;
        vm.AutopilotOn = false;

        Assert.True(vm.AgentsMayChangeWithoutAsking);
    }

    [Fact]
    public void A_floor_that_is_not_a_number_is_not_saved()
    {
        using var s = new SandboxDirectory();
        var vm = Vm(s, new FakeStartup());
        vm.OpenSettingsCommand.Execute(null);

        vm.AutopilotOn = true;
        vm.AutopilotFloorText = "lots";
        vm.SaveSettingsCommand.Execute(null);

        Assert.False(File.Exists(vm.PolicyPath));
        Assert.Contains("how much free space to keep", vm.SettingsProblems);
    }

    [Fact]
    public void Never_touch_folders_come_from_the_picker_and_are_saved()
    {
        using var s = new SandboxDirectory();
        var keep = s.CreateDirectory("keep");
        var vm = Vm(s, new FakeStartup(), pickedFolder: keep);
        vm.OpenSettingsCommand.Execute(null);

        vm.AddNeverTouchCommand.Execute(null);
        vm.AddNeverTouchCommand.Execute(null);
        vm.SaveSettingsCommand.Execute(null);

        Assert.Equal([keep], vm.NeverTouchFolders);
        Assert.Equal([keep], PlanStore.LoadPolicy(vm.PolicyPath).ExcludedPaths);

        vm.RemoveNeverTouchCommand.Execute(keep);
        vm.SaveSettingsCommand.Execute(null);
        Assert.Empty(PlanStore.LoadPolicy(vm.PolicyPath).ExcludedPaths);
    }

    [Fact]
    public void A_broken_settings_file_is_named_and_replaced_on_save()
    {
        using var s = new SandboxDirectory();
        var vm = Vm(s, new FakeStartup());
        File.WriteAllText(vm.PolicyPath, "{ broken");

        vm.OpenSettingsCommand.Execute(null);
        Assert.Contains("could not be read", vm.SettingsFileProblem);

        vm.SaveSettingsCommand.Execute(null);
        Assert.Null(PolicyFile.Inspect(vm.PolicyPath).Problem);
        Assert.Equal("", vm.SettingsFileProblem);
    }

    [Fact]
    public void A_refused_sign_in_change_is_reported_and_the_switch_shows_the_truth()
    {
        using var s = new SandboxDirectory();
        var vm = Vm(s, new FakeStartup(error: "Windows did not allow it: denied"));
        vm.OpenSettingsCommand.Execute(null);

        vm.StartAtSignIn = true;
        vm.SaveSettingsCommand.Execute(null);

        Assert.False(vm.StartAtSignIn);
        Assert.Contains("was not changed", vm.StatusText);
        Assert.True(File.Exists(vm.PolicyPath));
    }

    [Fact]
    public void The_sign_in_switch_is_only_written_when_it_changes()
    {
        using var s = new SandboxDirectory();
        var startup = new FakeStartup();
        var vm = Vm(s, startup);
        vm.OpenSettingsCommand.Execute(null);

        vm.SaveSettingsCommand.Execute(null);

        Assert.Equal(0, startup.Calls);
    }

    [Fact]
    public void Gradles_setting_is_applied_and_reset_from_settings()
    {
        using var s = new SandboxDirectory();
        var gradleHome = s.CreateDirectory("gradle-home");
        var vm = new MainViewModel(new EmptyScanner(), clipboard: new FakeClipboard(), confirmation: new Yes())
        {
            PolicyPath = Path.Combine(s.Root, "policy.json"),
            Assistants = () => [],   // never the owner's assistant settings
            Startup = new FakeStartup(),
            SettingsDrive = () => null,
            GradleHome = gradleHome,
            DockerConfigPath = Path.Combine(s.Root, "no-docker", "daemon.json"),
            ActionStore = new SystemActionStore(Path.Combine(s.Root, "actions"))   // never the owner's record
        };

        vm.OpenSettingsCommand.Execute(null);
        Assert.Contains("30 days", vm.GradleLimitText);
        Assert.False(vm.CanResetGradleLimit);

        vm.GradleDaysText = "10";
        vm.ApplyGradleLimitCommand.Execute(null);
        Assert.Equal(10, DevStorage.Core.Budgets.GradleRetention.Read(gradleHome).DownloadedDays);
        Assert.Contains("Set here", vm.GradleLimitText);
        Assert.True(vm.CanResetGradleLimit);

        vm.ResetGradleLimitCommand.Execute(null);
        Assert.Equal(DevStorage.Core.Budgets.GradleRetentionState.Defaults, DevStorage.Core.Budgets.GradleRetention.Read(gradleHome).State);
        Assert.Contains("Settings > Docker Engine", vm.DockerLimitText);
    }

    [Theory]
    [InlineData(DevStorage.Core.Budgets.StorageSenseState.On, "Storage Sense is on")]
    [InlineData(DevStorage.Core.Budgets.StorageSenseState.Off, "Storage Sense is off")]
    [InlineData(DevStorage.Core.Budgets.StorageSenseState.NotKnown, "Open it to see whether it is on")]
    public void Storage_Sense_is_described_and_its_own_page_opens(DevStorage.Core.Budgets.StorageSenseState state, string expected)
    {
        using var s = new SandboxDirectory();
        var opened = new List<string>();
        var vm = new MainViewModel(new EmptyScanner(), clipboard: new FakeClipboard(), confirmation: new Yes())
        {
            PolicyPath = Path.Combine(s.Root, "policy.json"),
            Assistants = () => [],   // never the owner's assistant settings
            Startup = new FakeStartup(),
            SettingsDrive = () => null,
            GradleHome = s.CreateDirectory("gradle-home"),
            DockerConfigPath = Path.Combine(s.Root, "no-docker", "daemon.json"),
            ReadStorageSense = () => state,
            StartProgram = (p, _) => { opened.Add(p); return true; }
        };

        vm.OpenSettingsCommand.Execute(null);
        vm.OpenStorageSenseCommand.Execute(null);

        Assert.Contains(expected, vm.StorageSenseText);
        Assert.Equal(["ms-settings:storagesense"], opened);
    }

    [Theory]
    [InlineData(1, DevStorage.Core.Budgets.StorageSenseState.On)]
    [InlineData(0, DevStorage.Core.Budgets.StorageSenseState.Off)]
    [InlineData(null, DevStorage.Core.Budgets.StorageSenseState.NotKnown)]
    [InlineData("1", DevStorage.Core.Budgets.StorageSenseState.NotKnown)]
    public void Storage_Sense_values_are_read_strictly(object? value, DevStorage.Core.Budgets.StorageSenseState expected)
    {
        Assert.Equal(expected, DevStorage.Core.Budgets.StorageSense.FromValue(value));
    }

    [Fact]
    public void Agent_action_boxes_save_to_the_policy_and_npm_brings_its_undo_along()
    {
        using var s = new SandboxDirectory();
        var vm = Vm(s, new FakeStartup());
        vm.OpenSettingsCommand.Execute(null);
        Assert.False(vm.AgentStartupOff);
        Assert.Equal("No agent has changed anything on this computer.", vm.AgentRunsStatus);

        vm.AgentStartupOff = true;
        vm.AgentNpm = true;
        Assert.Contains("turn startup programs off", vm.SettingsExplanation);
        vm.SaveSettingsCommand.Execute(null);

        var (policy, problem) = PolicyFile.Inspect(Path.Combine(s.Root, "policy.json"));
        Assert.Null(problem);
        Assert.Equal(new HashSet<SystemActionKind> { SystemActionKind.StartupOff, SystemActionKind.NpmUninstall, SystemActionKind.NpmInstall },
            policy.UnattendedActions);

        var again = Vm(s, new FakeStartup());
        again.OpenSettingsCommand.Execute(null);
        Assert.True(again.AgentStartupOff && again.AgentNpm && !again.AgentCleanJunk);
    }

    private sealed class OnePc : ISystemActionHost
    {
        public StartupState State = StartupState.On;
        public List<string> Done = [];
        public IReadOnlyList<DevStorage.Core.Analysis.StartupApp> Startup() =>
            [new("Discord", "d.exe", "Run", false, State) { ApprovedList = "Run", ApprovedName = "Discord" }];
        public bool SwitchStartup(DevStorage.Core.Analysis.StartupApp app, bool on) { Done.Add(on ? "on" : "off"); State = on ? StartupState.On : StartupState.Off; return true; }
        public IReadOnlyList<DevStorage.Core.Cleanup.JunkFile> Junk() => [];
        public DevStorage.Core.Cleanup.JunkCleanResult CleanJunk(IReadOnlyList<DevStorage.Core.Cleanup.JunkFile> files) => new(0, 0, 0);
        public IReadOnlyList<DevStorage.Core.Analysis.NpmGlobal> Npm() => [];
        public Task<bool> NpmUninstall(DevStorage.Core.Analysis.NpmGlobal package) => Task.FromResult(false);
        public Task<bool> NpmInstall(string nameAtVersion) => Task.FromResult(false);
        public IReadOnlyList<DevStorage.Core.Analysis.WslDistro> Wsl() => [];
        public Task<bool> WslSparse(string name) => Task.FromResult(false);
    }

    [Fact]
    public async Task Changes_made_by_agents_are_listed_with_who_and_why_and_undone_from_Settings()
    {
        using var s = new SandboxDirectory();
        var pc = new OnePc();
        var store = new SystemActionStore(Path.Combine(s.Root, "actions"));
        var (plan, _) = SystemActions.Plan(["startup-off:Discord"], pc);
        await SystemActions.ApplyAsync(plan!, Policy.Default with { UnattendedActions = new HashSet<SystemActionKind> { SystemActionKind.StartupOff } },
            false, pc, store, "Claude Code", "Faster sign-in");

        var vm = new MainViewModel(new EmptyScanner(), clipboard: new FakeClipboard(), confirmation: new Yes())
        {
            PolicyPath = Path.Combine(s.Root, "policy.json"),
            Assistants = () => [],
            Startup = new FakeStartup(),
            GradleHome = Path.Combine(s.Root, "no-gradle"),
            DockerConfigPath = Path.Combine(s.Root, "no-docker", "daemon.json"),
            ActionStore = store,
            ActionHost = pc
        };
        vm.OpenSettingsCommand.Execute(null);

        var row = Assert.Single(vm.AgentRunRows);
        Assert.EndsWith("by Claude Code", row.Title);
        Assert.Contains("Why: Faster sign-in", row.Detail);
        Assert.Contains("Discord no longer starts at sign-in", row.Detail);
        Assert.True(row.CanUndo);

        await vm.UndoAgentRunCommand.ExecuteAsync(row);

        Assert.Equal(["off", "on"], pc.Done);
        Assert.Equal(2, vm.AgentRunRows.Count);
        Assert.Equal("Put back. The undo is listed above as its own change.", vm.AgentRunsStatus);
    }

    private sealed class Yes : IConfirmation
    {
        public bool Confirm(string title, string message) => true;
    }

    [Fact]
    public void Assistants_are_listed_connected_after_yes_and_untouched_after_no()
    {
        using var s = new SandboxDirectory();
        var known = DevStorage.Core.Engine.AssistantConnect.Known(Path.Combine(s.Root, "Roaming"), Path.Combine(s.Root, "Profile"));
        Directory.CreateDirectory(Path.GetDirectoryName(known[0].ConfigPath)!);   // Claude installed; Cursor and VS Code not
        var cli = s.CreateFile("app/sparewise.exe", 10);
        MainViewModel Vm(bool yes) => new(new EmptyScanner(), clipboard: new FakeClipboard(), confirmation: yes ? new Yes() : new No())
        {
            PolicyPath = Path.Combine(s.Root, "policy.json"),
            Assistants = () => known,
            CliPath = cli,
            Startup = new FakeStartup(),
            SettingsDrive = () => null,
            GradleHome = Path.Combine(s.Root, "no-gradle"),
            DockerConfigPath = Path.Combine(s.Root, "no-docker", "daemon.json"),
            ActionStore = new SystemActionStore(Path.Combine(s.Root, "actions"))   // never the owner's record
        };

        var declined = Vm(false);
        declined.OpenSettingsCommand.Execute(null);
        Assert.Equal(["Not connected.", "Not installed on this PC.", "Not installed on this PC."], declined.AssistantRows.Select(r => r.StateText));
        Assert.False(declined.AssistantRows[1].CanAct);
        declined.ToggleAssistantCommand.Execute(declined.AssistantRows[0]);
        Assert.False(File.Exists(known[0].ConfigPath));                  // "no" writes nothing

        var vm = Vm(true);
        vm.OpenSettingsCommand.Execute(null);
        vm.ToggleAssistantCommand.Execute(vm.AssistantRows[0]);
        Assert.Contains("\"sparewise\"", File.ReadAllText(known[0].ConfigPath));
        Assert.Equal("Connected: it can use Sparewise.", vm.AssistantRows[0].StateText);
        Assert.Equal("Disconnect", vm.AssistantRows[0].ActionLabel);
    }

    private sealed class No : IConfirmation
    {
        public bool Confirm(string title, string message) => false;
    }
}
