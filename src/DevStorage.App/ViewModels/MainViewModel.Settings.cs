using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevStorage.Core.Diagnostics;
using DevStorage.Core.Engine;
using DevStorage.Core.Scanning;

namespace DevStorage.App.ViewModels;

/// <summary>
/// Settings: autopilot, what AI agents may do without asking, folders never to
/// touch, and starting in the notification area at sign-in. Replaces editing
/// policy.json by hand. The rules and wording live in <see cref="PolicySettings"/>;
/// this only moves values between it and the screen.
/// </summary>
public sealed partial class MainViewModel
{
    /// <summary>The settings file; replaceable for tests so they never touch the real one.</summary>
    public string PolicyPath { get; init; } = PlanStore.DefaultPolicyPath;

    /// <summary>The organization's managed settings (registry policy keys); replaceable for tests so they never read the real keys.</summary>
    public Func<ManagedPolicy> ReadManagedPolicy { get; init; } = () => ManagedPolicy.Current;

    /// <summary>"Managed by your organization": which groups the person cannot change here.</summary>
    [ObservableProperty] private bool _autopilotManaged;
    [ObservableProperty] private bool _agentsManaged;
    [ObservableProperty] private bool _agentActionsManaged;
    [ObservableProperty] private bool _neverTouchManaged;

    /// <summary>One sentence above the settings when any of them is managed; empty otherwise.</summary>
    [ObservableProperty] private string _settingsManagedNote = "";

    public bool AutopilotEditable => !AutopilotManaged;
    public bool AgentLimitEditable => !AgentsManaged;
    public bool AgentActionsEditable => !AgentActionsManaged;
    public bool NeverTouchEditable => !NeverTouchManaged;

    partial void OnAutopilotManagedChanged(bool value) => OnPropertyChanged(nameof(AutopilotEditable));
    partial void OnAgentsManagedChanged(bool value) { OnPropertyChanged(nameof(AgentLimitEditable)); OnPropertyChanged(nameof(AgentSwitchEditable)); }
    partial void OnAgentActionsManagedChanged(bool value) => OnPropertyChanged(nameof(AgentActionsEditable));
    partial void OnNeverTouchManagedChanged(bool value) => OnPropertyChanged(nameof(NeverTouchEditable));

    /// <summary>Replaceable for tests so they never touch the real registry.</summary>
    public IStartupRegistration Startup { get; init; } =
        DevStorage.Core.StorePackage.IsPackaged ? new StoreStartupRegistration() : new RunKeyStartupRegistration();

    /// <summary>The drive autopilot watches (the one this app is on, as the monitor does).</summary>
    public Func<DriveCapacity?> SettingsDrive { get; init; } =
        () => new DriveCapacityReader().ForPath(AppDomain.CurrentDomain.BaseDirectory);

    [ObservableProperty] private bool _showSettings;
    [ObservableProperty] private bool _autopilotOn;

    /// <summary>What kind of machine this is, read once. Replaceable for tests.</summary>
    public Func<DevStorage.Core.Analysis.MachineProfile> ReadMachine { get; init; } = DevStorage.Core.Analysis.MachineProfile.Read;
    private DevStorage.Core.Analysis.MachineProfile? _machine;
    private DevStorage.Core.Analysis.MachineProfile Machine => _machine ??= ReadMachine();
    [ObservableProperty] private string _autopilotFloorText = "";
    [ObservableProperty] private bool _agentsMayChangeWithoutAsking;
    [ObservableProperty] private string _agentLimitText = "";
    [ObservableProperty] private bool _startAtSignIn;

    /// <summary>"Map with Sparewise" on File Explorer's folder menu; off unless the person turns it on.</summary>
    [ObservableProperty] private bool _explorerMenuOn;

    /// <summary>The Explorer entry's writer; null in the Store copy, where Explorer cannot see it. Replaceable for tests.</summary>
    public ExplorerMenu? Explorer { get; init; } = DevStorage.Core.StorePackage.IsPackaged ? null : new ExplorerMenu();

    public bool CanShowExplorerMenu => Explorer is not null;

    // What agents may do without asking besides files (policy.json unattendedActions).
    [ObservableProperty] private bool _agentStartupOff;
    [ObservableProperty] private bool _agentStartupOn;
    [ObservableProperty] private bool _agentCleanJunk;
    [ObservableProperty] private bool _agentNpm;
    [ObservableProperty] private bool _agentWsl;
    [ObservableProperty] private bool _agentCacheUnused;
    [ObservableProperty] private bool _agentModelShare;
    [ObservableProperty] private string? _selectedNeverTouch;

    /// <summary>What these settings will do, in plain sentences.</summary>
    [ObservableProperty] private string _settingsExplanation = "";

    /// <summary>Why the settings cannot be saved yet; empty when they can.</summary>
    [ObservableProperty] private string _settingsProblems = "";

    /// <summary>Why the existing file was not being used, if it was not.</summary>
    [ObservableProperty] private string _settingsFileProblem = "";

    /// <summary>True when the agent switch is held on by autopilot, so the screen disables it.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AgentSwitchEditable))]
    private bool _agentSwitchLocked;

    public bool AgentSwitchEditable => !AgentSwitchLocked && !AgentsManaged;

    public ObservableCollection<string> NeverTouchFolders { get; } = [];

    private bool _loadingSettings;

    /// <summary>What the person chose for agents themselves, apart from autopilot.</summary>
    private bool _agentsOwnChoice;

    [RelayCommand]
    private void OpenSettings()
    {
        _loadingSettings = true;
        try
        {
            var managed = ReadManagedPolicy();
            var (policy, problem) = PolicyFile.Inspect(PolicyPath, managed);
            var settings = PolicySettings.From(policy);

            // Groups the organization manages are shown as they are and locked; the rest stay the person's.
            AutopilotManaged = managed.ManagesAutopilot;
            AgentsManaged = managed.ManagesAgents;
            AgentActionsManaged = managed.ManagesActions;
            NeverTouchManaged = managed.ManagesExcludedPaths;
            SettingsManagedNote = managed.ManagesAnything || managed.ManagesUpdates
                ? Localizer.T("Some of these settings are managed by your organization and cannot be changed here.")
                : "";

            AutopilotOn = settings.AutopilotOn;
            AutopilotFloorText = settings.AutopilotFloorGb.ToString("0.#", CultureInfo.CurrentCulture);
            _agentsOwnChoice = settings.AgentsMayChangeWithoutAsking;
            AgentsMayChangeWithoutAsking = settings.AgentsAllowed;
            AgentLimitText = settings.AgentLimitGb.ToString("0.#", CultureInfo.CurrentCulture);
            NeverTouchFolders.Clear();
            foreach (var folder in settings.NeverTouch) NeverTouchFolders.Add(folder);
            StartAtSignIn = Startup.IsEnabled;
            ExplorerMenuOn = Explorer?.IsEnabled ?? false;
            AgentStartupOff = settings.AgentActions.Contains(SystemActionKind.StartupOff);
            AgentStartupOn = settings.AgentActions.Contains(SystemActionKind.StartupOn);
            AgentCleanJunk = settings.AgentActions.Contains(SystemActionKind.CleanJunk);
            AgentNpm = settings.AgentActions.Contains(SystemActionKind.NpmUninstall);
            AgentWsl = settings.AgentActions.Contains(SystemActionKind.WslSparse);
            AgentCacheUnused = settings.AgentActions.Contains(SystemActionKind.CacheUnused);
            AgentModelShare = settings.AgentActions.Contains(SystemActionKind.ModelShare);
            SettingsFileProblem = managed.Problem is not null
                ? Localizer.F("Your organization's policy could not be used, so nothing runs without you. Ask your IT team to fix it: {0}", managed.Problem)
                : problem is null ? "" : problem + " Saving here writes a new one.";
        }
        finally
        {
            _loadingSettings = false;
        }

        RefreshSettingsText();
        RefreshLimits();
        RefreshAssistants();
        RefreshAgentRuns();
        RefreshAgentPause();
        StartAgentWatch();
        ShowSettings = true;
        Section = AppSection.Settings;
    }

    [RelayCommand]
    private void CloseSettings()
    {
        ShowSettings = false;
        Section = AppSection.Overview;
    }

    [RelayCommand]
    private void AddNeverTouch()
    {
        var folder = _folderPicker.PickFolder(Localizer.T("Choose a folder Sparewise must never touch"));
        if (string.IsNullOrWhiteSpace(folder)) return;

        var updated = CurrentSettings().WithNeverTouch(folder);
        NeverTouchFolders.Clear();
        foreach (var f in updated.NeverTouch) NeverTouchFolders.Add(f);
        RefreshSettingsText();
    }

    [RelayCommand]
    private void RemoveNeverTouch(string? folder)
    {
        folder ??= SelectedNeverTouch;
        if (folder is null) return;

        NeverTouchFolders.Remove(folder);
        RefreshSettingsText();
    }

    [RelayCommand]
    private void SaveSettings()
    {
        var settings = CurrentSettings();
        var problems = settings.Problems(SettingsDrive()?.TotalBytes, Localizer.F);
        if (problems.Count > 0)
        {
            SettingsProblems = string.Join("\n", problems);
            StatusText = Localizer.T("Settings not saved. See the note in Settings.");
            return;
        }

        if (PolicyFile.Save(PolicyPath, OwnFieldsOnly(settings.ToPolicy())) is { } error)
        {
            SettingsProblems = error;
            StatusText = Localizer.T("Settings not saved.");
            return;
        }

        var startupNote = "";
        if (StartAtSignIn != Startup.IsEnabled)
        {
            if (Startup.Set(StartAtSignIn) is { } startupError)
            {
                StartAtSignIn = Startup.IsEnabled;
                startupNote = " " + Localizer.F("Start in the notification area when I sign in was not changed: {0}", startupError);
            }
            else if (StartAtSignIn)
            {
                startupNote = " " + Localizer.T("Sparewise will start in the notification area the next time you sign in.");
            }
        }

        if (Explorer is not null && ExplorerMenuOn != Explorer.IsEnabled)
        {
            if (Explorer.Set(ExplorerMenuOn, Localizer.T("Map with Sparewise")) is { } menuError)
            {
                ExplorerMenuOn = Explorer.IsEnabled;
                startupNote += " " + Localizer.F("The File Explorer menu was not changed: {0}", menuError);
            }
        }

        SettingsFileProblem = "";
        SettingsProblems = "";
        RefreshSettingsText();
        StatusText = Localizer.T("Settings saved.") + startupNote;
        AppLog.Info($"Settings saved: autopilot {(settings.AutopilotOn ? "on" : "off")}, agents {(settings.AgentsAllowed ? "allowed" : "must ask")}");
    }

    partial void OnAutopilotOnChanged(bool value) => RefreshSettingsText();
    partial void OnAutopilotFloorTextChanged(string value) => RefreshSettingsText();
    partial void OnAgentsMayChangeWithoutAskingChanged(bool value)
    {
        // While autopilot holds the switch, its state is not the person's choice.
        if (!_loadingSettings && !AutopilotOn) _agentsOwnChoice = value;
        RefreshSettingsText();
    }
    partial void OnAgentLimitTextChanged(string value) => RefreshSettingsText();
    partial void OnStartAtSignInChanged(bool value) => RefreshSettingsText();
    partial void OnAgentStartupOffChanged(bool value) => RefreshSettingsText();
    partial void OnAgentStartupOnChanged(bool value) => RefreshSettingsText();
    partial void OnAgentCleanJunkChanged(bool value) => RefreshSettingsText();
    partial void OnAgentNpmChanged(bool value) => RefreshSettingsText();
    partial void OnAgentWslChanged(bool value) => RefreshSettingsText();
    partial void OnAgentCacheUnusedChanged(bool value) => RefreshSettingsText();
    partial void OnAgentModelShareChanged(bool value) => RefreshSettingsText();

    /// <summary>
    /// What goes into the person's file: the form, except that fields the organization manages keep
    /// what the file already said. The managed value is shown and enforced, but never written into
    /// the person's own file, so their choice comes back when the policy is lifted.
    /// </summary>
    private Policy OwnFieldsOnly(Policy fromForm)
    {
        var managed = ReadManagedPolicy();
        if (managed.IsEmpty || managed.Problem is not null) return fromForm;
        var own = PolicyFile.InspectFile(PolicyPath).Policy;
        return new Policy
        {
            AllowUnattendedReversible = managed.ManagesAgents || managed.ManagesAutopilot ? own.AllowUnattendedReversible : fromForm.AllowUnattendedReversible,
            MaxUnattendedBytes = managed.ManagesAgents ? own.MaxUnattendedBytes : fromForm.MaxUnattendedBytes,
            AutopilotFloorBytes = managed.ManagesAutopilot ? own.AutopilotFloorBytes : fromForm.AutopilotFloorBytes,
            UnattendedActions = managed.ManagesActions ? own.UnattendedActions : fromForm.UnattendedActions,
            ExcludedPaths = managed.ManagesExcludedPaths ? own.ExcludedPaths : fromForm.ExcludedPaths
        };
    }

    /// <summary>The form as it stands. A box that is not a number reads as NaN, which the checks name.</summary>
    private PolicySettings CurrentSettings() => new()
    {
        AutopilotOn = AutopilotOn,
        AutopilotFloorGb = ParseGb(AutopilotFloorText),
        AgentsMayChangeWithoutAsking = _agentsOwnChoice,
        AgentLimitGb = ParseGb(AgentLimitText),
        NeverTouch = NeverTouchFolders.ToList(),
        AgentActions = AgentActionKinds()
    };

    private HashSet<SystemActionKind> AgentActionKinds()
    {
        var kinds = new HashSet<SystemActionKind>();
        if (AgentStartupOff) kinds.Add(SystemActionKind.StartupOff);
        if (AgentStartupOn) kinds.Add(SystemActionKind.StartupOn);
        if (AgentCleanJunk) kinds.Add(SystemActionKind.CleanJunk);
        // An agent that may uninstall an npm tool may also put it back.
        if (AgentNpm) { kinds.Add(SystemActionKind.NpmUninstall); kinds.Add(SystemActionKind.NpmInstall); }
        if (AgentWsl) kinds.Add(SystemActionKind.WslSparse);
        if (AgentCacheUnused) kinds.Add(SystemActionKind.CacheUnused);
        if (AgentModelShare) kinds.Add(SystemActionKind.ModelShare);
        return kinds;
    }

    private static double ParseGb(string text) =>
        double.TryParse(text?.Trim().TrimEnd('G', 'g', 'B', 'b').Trim(), NumberStyles.Float, CultureInfo.CurrentCulture, out var value)
            ? value
            : double.NaN;

    private void RefreshSettingsText()
    {
        if (_loadingSettings) return;

        // Autopilot needs the agent permission, so the switch shows it on and
        // locked; without autopilot it shows the person's own choice again.
        AgentSwitchLocked = AutopilotOn;
        var shown = AutopilotOn || _agentsOwnChoice;
        if (AgentsMayChangeWithoutAsking != shown)
        {
            AgentsMayChangeWithoutAsking = shown;
            return;   // the change notification refreshes again
        }

        var settings = CurrentSettings();
        var explained = settings.Explain(SettingsDrive()?.FreeBytes, StartAtSignIn, Localizer.F).ToList();
        if (AutopilotOn && Machine.ProfileResetsAtSignOut)
            explained.Add(Localizer.T("This profile is reset at sign-out (a virtual desktop or temporary profile), so autopilot does not run here: anything it shrank would come back next time."));
        SettingsExplanation = string.Join("\n", explained);
        SettingsProblems = string.Join("\n", settings.Problems(SettingsDrive()?.TotalBytes, Localizer.F));
    }
}
