using DevStorage.App;
using DevStorage.App.ViewModels;
using DevStorage.Core.Engine;
using DevStorage.Core.Models;
using DevStorage.Core.Scanning;

namespace DevStorage.Tests;

/// <summary>
/// The Settings screen under an organization's managed policy: managed groups are shown as the
/// policy says and locked, the rest stay the person's, and saving never writes the managed values
/// into the person's own file. The managed policy is a fake; no registry key is read.
/// </summary>
public sealed class ManagedSettingsPanelTests
{
    private const long Gb = PolicySettings.Gigabyte;

    private sealed class EmptyScanner : IKnownLocationScanner
    {
        public Task<IReadOnlyList<ScanResult>> ScanAsync(IProgress<ScanProgress>? progress = null, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<ScanResult>>([]);
    }

    private sealed class FakeClipboard : IClipboard { public void SetText(string text) { } }
    private sealed class FakePicker : IFolderPicker { public string? PickFolder(string title) => null; }
    private sealed class FakeStartup : IStartupRegistration { public bool IsEnabled => false; public string? Set(bool enabled) => null; }

    private static MainViewModel Vm(SandboxDirectory s, ManagedPolicy managed) =>
        new(new EmptyScanner(), clipboard: new FakeClipboard(), folderPicker: new FakePicker())
        {
            PolicyPath = Path.Combine(s.Root, "policy.json"),
            AutoUpdateSettingsPath = Path.Combine(s.Root, "updates.json"),
            ReadManagedPolicy = () => managed,
            Assistants = () => [],
            Startup = new FakeStartup(),
            SettingsDrive = () => new DriveCapacity { Name = "C:\\", TotalBytes = 500 * Gb, FreeBytes = 30 * Gb },
            GradleHome = Path.Combine(s.Root, "no-gradle"),
            DockerConfigPath = Path.Combine(s.Root, "no-docker", "daemon.json"),
            ActionStore = new SystemActionStore(Path.Combine(s.Root, "actions"))
        };

    [Fact]
    public void Nothing_managed_leaves_every_control_editable_and_no_note()
    {
        using var s = new SandboxDirectory();
        var vm = Vm(s, ManagedPolicy.None);
        vm.OpenSettingsCommand.Execute(null);

        Assert.Equal("", vm.SettingsManagedNote);
        Assert.True(vm.AutopilotEditable && vm.AgentSwitchEditable && vm.AgentLimitEditable && vm.AgentActionsEditable && vm.NeverTouchEditable);
        Assert.False(vm.UpdatesManagedByPolicy);
        Assert.True(vm.AutoUpdateEditable);
    }

    [Fact]
    public void Managed_groups_show_the_policy_and_are_locked_while_the_rest_stay_editable()
    {
        using var s = new SandboxDirectory();
        var managed = new ManagedPolicy { MaxUnattendedBytes = 3 * Gb, AllowUnattendedReversible = true, ExcludedPaths = [@"C:\org\keep"] };
        var vm = Vm(s, managed);
        vm.OpenSettingsCommand.Execute(null);

        Assert.Contains("managed by your organization", vm.SettingsManagedNote);
        Assert.True(vm.AgentsManaged);
        Assert.False(vm.AgentSwitchEditable);
        Assert.False(vm.AgentLimitEditable);
        Assert.True(vm.AgentsMayChangeWithoutAsking);
        Assert.Equal("3", vm.AgentLimitText);
        Assert.True(vm.NeverTouchManaged);
        Assert.Equal([@"C:\org\keep"], vm.NeverTouchFolders);
        Assert.True(vm.AutopilotManaged);        // shares the permission the policy sets
        Assert.False(vm.AgentActionsManaged);    // not managed: still the person's
        Assert.True(vm.AgentActionsEditable);
        Assert.Equal("", vm.SettingsFileProblem);
    }

    [Fact]
    public void Saving_keeps_the_persons_own_values_for_managed_fields()
    {
        using var s = new SandboxDirectory();
        var path = Path.Combine(s.Root, "policy.json");
        Assert.Null(PolicyFile.Save(path, new Policy { AllowUnattendedReversible = false, MaxUnattendedBytes = 7 * Gb, ExcludedPaths = [@"C:\mine"] }));
        var vm = Vm(s, new ManagedPolicy { AllowUnattendedReversible = true, MaxUnattendedBytes = 3 * Gb });
        vm.OpenSettingsCommand.Execute(null);

        vm.AgentCleanJunk = true;   // not managed: the person's change
        vm.SaveSettingsCommand.Execute(null);

        Assert.StartsWith("Settings saved.", vm.StatusText);
        var own = PolicyFile.InspectFile(path).Policy;
        Assert.False(own.AllowUnattendedReversible);          // the file keeps the person's choice
        Assert.Equal(7 * Gb, own.MaxUnattendedBytes);
        Assert.Equal([@"C:\mine"], own.ExcludedPaths);
        Assert.Contains(SystemActionKind.CleanJunk, own.UnattendedActions);

        var effective = PolicyFile.Inspect(path, vm.ReadManagedPolicy()).Policy;
        Assert.True(effective.AllowUnattendedReversible);     // the policy still wins in effect
        Assert.Equal(3 * Gb, effective.MaxUnattendedBytes);
    }

    [Fact]
    public void A_broken_managed_policy_locks_everything_and_says_to_ask_IT()
    {
        using var s = new SandboxDirectory();
        var vm = Vm(s, new ManagedPolicy { Problem = "MaxUnattendedGB must be a number from 1 to 1000000." });
        vm.OpenSettingsCommand.Execute(null);

        Assert.Contains("Ask your IT team", vm.SettingsFileProblem);
        Assert.Contains("MaxUnattendedGB", vm.SettingsFileProblem);
        Assert.False(vm.AutopilotEditable || vm.AgentSwitchEditable || vm.AgentActionsEditable || vm.NeverTouchEditable);
        Assert.False(vm.AutopilotOn);
        Assert.False(vm.AgentsMayChangeWithoutAsking);
    }

    [Fact]
    public void Updates_off_by_policy_show_the_switch_off_and_locked_and_the_persons_choice_is_left_alone()
    {
        using var s = new SandboxDirectory();
        var vm = Vm(s, new ManagedPolicy { AutomaticUpdates = UpdatePolicy.Off });
        vm.LoadAutoUpdatePreference();

        Assert.True(vm.AutoUpdate);                 // the person's own choice, untouched
        Assert.False(vm.AutoUpdateEffective);       // what the switch shows
        Assert.False(vm.AutoUpdateEditable);
        Assert.True(vm.UpdatesManagedByPolicy);

        vm.AutoUpdateEffective = true;              // a locked switch changes nothing
        Assert.True(vm.AutoUpdate);
        Assert.False(vm.AutoUpdateEffective);
    }

    [Fact]
    public void Updates_forced_on_show_on_and_pause_allowed_leaves_the_choice_to_the_person()
    {
        using var s = new SandboxDirectory();
        var on = Vm(s, new ManagedPolicy { AutomaticUpdates = UpdatePolicy.On });
        on.LoadAutoUpdatePreference();
        on.AutoUpdate = false;
        Assert.True(on.AutoUpdateEffective);
        Assert.False(on.AutoUpdateEditable);

        using var s2 = new SandboxDirectory();   // its own updates.json: the first view model just wrote "off" to the shared one
        var pause = Vm(s2, new ManagedPolicy { AutomaticUpdates = UpdatePolicy.PauseAllowed });
        pause.LoadAutoUpdatePreference();
        Assert.True(pause.AutoUpdate);
        Assert.True(pause.AutoUpdateEditable);
        Assert.False(pause.UpdatesManagedByPolicy);
        var seen = new List<string>();
        pause.PropertyChanged += (_, e) => seen.Add(e.PropertyName ?? "");
        pause.AutoUpdateEffective = false;
        Assert.False(pause.AutoUpdate);
        Assert.False(pause.AutoUpdateEffective);
        Assert.Contains(nameof(MainViewModel.AutoUpdateEffective), seen);
    }
}
