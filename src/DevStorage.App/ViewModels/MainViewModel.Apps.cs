using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevStorage.Core.Analysis;
using DevStorage.Core.Diagnostics;

namespace DevStorage.App.ViewModels;

/// <summary>One installed app in the list.</summary>
public sealed partial class AppRowViewModel(InstalledApp app, string size, double share, string detail) : ObservableObject
{
    /// <summary>What a screen reader says for this row.</summary>
    public override string ToString() => Name + ", " + Size;

    public InstalledApp App { get; } = app;
    public string Size { get; } = size;
    public double Share { get; } = share;
    public string Detail { get; } = detail;
    /// <summary>Set when another installed app has the same name (two versions both registered): the version tells them apart.</summary>
    public bool ShowVersion { get; set; }
    public string Name => ShowVersion && !string.IsNullOrWhiteSpace(App.Version) ? $"{App.Name} {App.Version}" : App.Name;

    /// <summary>Ticked for Uninstall selected.</summary>
    [ObservableProperty] private bool _isSelected;
    public string AccessibleName => $"{Name}, {Size}. {Detail}";

    /// <summary>What a screen reader says for this row's Uninstall button.</summary>
    public string UninstallName => Localizer.F("Uninstall {0}", Name);
    public string SelectName => Localizer.F("Select {0}", Name);
}

/// <summary>
/// Installed apps by size and last use, with each app's own uninstaller, like
/// CleanMyMac's or Revo's lists. Removing an app is always the person's choice,
/// confirmed here and then again by the app's own uninstaller.
/// </summary>
public sealed partial class MainViewModel
{
    public ObservableCollection<AppRowViewModel> AppRows { get; } = [];

    [ObservableProperty] private bool _isListingApps;
    [ObservableProperty] private string _appsStatus = Localizer.T("Choose List apps to see installed programs by size and when you last used them. Nothing is changed.");

    /// <summary>Starts a program; replaceable so tests never launch anything.</summary>
    public Func<string, string, bool> StartProgram { get; init; } = (program, arguments) =>
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(program, arguments) { UseShellExecute = true });
            return true;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            AppLog.Error("Could not start " + program, ex);
            return false;
        }
    };

    /// <summary>Where the list comes from; replaceable for tests.</summary>
    public Func<CancellationToken, Task<IReadOnlyList<InstalledApp>>> ListInstalledApps { get; init; } = InstalledApps.ListAsync;

    private bool CanListApps() => !IsListingApps;
    partial void OnIsListingAppsChanged(bool value) => ListAppsCommand.NotifyCanExecuteChanged();

    [RelayCommand(CanExecute = nameof(CanListApps))]
    private async Task ListAppsAsync()
    {
        IsListingApps = true;
        AppsStatus = Localizer.T("Listing installed apps...");
        try
        {
            var started = DateTime.UtcNow;
            var apps = await ListInstalledApps(CancellationToken.None);
            var largest = apps.Count > 0 ? apps.Max(a => a.SizeBytes) : 0;

            AppRows.Clear();
            foreach (var a in apps)
                AppRows.Add(new AppRowViewModel(a, a.SizeBytes > 0 ? LocationRowViewModel.FormatSize(a.SizeBytes) : "—",
                    largest > 0 ? a.SizeBytes * 100.0 / largest : 0,
                    (UninstallerGone(a) ? Localizer.T("Already removed; Windows' list has not caught up") + " · " : "") + Describe(a)));
            foreach (var same in AppRows.GroupBy(r => r.App.Name, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
                foreach (var row in same) row.ShowVersion = true;

            // The list is what people wait for: say so now, not after the other tabs are filled.
            var total = LocationRowViewModel.FormatSize(apps.Sum(a => a.SizeBytes));
            AppsStatus = Localizer.F("{0} apps, {1} in total, listed in {2:F1} s. Apps from the Microsoft Store are in Windows Settings. Nothing was changed.",
                apps.Count, total, (DateTime.UtcNow - started).TotalSeconds);

            // Each fills only its own tab, so they run side by side. One that fails leaves its own tab empty, not the
            // others, and does not replace the app list's status, which is already right.
            await Task.WhenAll(
                OwnTabAsync(() => FindLeftoversAsync(apps), "Left-behind files"),
                OwnTabAsync(() => FindUsedInstallersAsync(apps), "Used installers"),
                OwnTabAsync(FindGamesAsync, "Games"),
                OwnTabAsync(FindNpmGlobalsAsync, "npm tools"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            AppLog.Error("Listing apps failed", ex);
            AppsStatus = Localizer.F("The list of apps could not be read: {0}", ex.Message);
        }
        finally
        {
            IsListingApps = false;
        }
    }

    /// <summary>One of the side tabs beside the app list; what goes wrong in it is logged and stays in it.</summary>
    private static async Task OwnTabAsync(Func<Task> fill, string tab)
    {
        try { await fill(); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            AppLog.Error($"{tab} could not be listed", ex);
        }
    }

    /// <summary>Its uninstaller file is gone: the app was removed and only Windows' entry is left.</summary>
    private bool UninstallerGone(InstalledApp a) =>
        InstalledApps.SplitCommand(a.UninstallCommand) is { } s && Path.IsPathFullyQualified(s.Program) && !UninstallerExists(s.Program);

    private static string Describe(InstalledApp a)
    {
        var used = a.LastUsedUtc is { } u ? Localizer.F("used {0}", Ago((DateTime.UtcNow - u).TotalDays)) : Localizer.T("last use not known");
        var size = a.SizeBytes <= 0 ? " · " + Localizer.T("size not known")
            : a.SizeMeasured ? "" : " · " + Localizer.T("size as the installer declared it");
        var publisher = string.IsNullOrWhiteSpace(a.Publisher) ? "" : a.Publisher + " · ";
        return publisher + used + size;
    }

    private static string Ago(double days) => days switch
    {
        < 1 => Localizer.T("today"),
        < 2 => Localizer.T("yesterday"),
        < 60 => Localizer.F("{0} days ago", (int)days),
        < 730 => Localizer.N((int)(days / 30), "{0} month ago", "{0} months ago"),
        _ => Localizer.N((int)(days / 365), "{0} year ago", "{0} years ago")
    };

    /// <summary>
    /// Asks, then runs the app's own uninstaller (which asks again) and waits for it, then lists
    /// the apps again so a removed app disappears. An app whose uninstaller file is already gone
    /// was removed earlier: the list is refreshed instead of failing. A command that cannot be
    /// understood opens Windows' Installed apps.
    /// </summary>
    [RelayCommand]
    private async Task UninstallAppAsync(AppRowViewModel? row)
    {
        if (row is null) return;

        var split = InstalledApps.SplitCommand(row.App.UninstallCommand);
        if (split is not null && UninstallerGone(row.App))
        {
            await ListAppsAsync();
            AppsStatus = Localizer.F("{0} is already uninstalled; the list is up to date.", row.Name);
            return;
        }

        var confirmed = _confirmation.Confirm(
            Localizer.F("Uninstall {0}?", row.Name),
            Localizer.F("This starts the uninstaller of {0}. It frees about {1}. The uninstaller will ask you again before removing anything. Files you made with the app are usually kept.", row.Name, row.Size));
        if (!confirmed) return;

        if (split is not { } s)
        {
            AppsStatus = StartProgram("ms-settings:appsfeatures", "")
                ? Localizer.F("Started the uninstaller for {0}. When it finishes, choose List apps again to refresh.", row.Name)
                : Localizer.F("The uninstaller for {0} could not be started. Remove it in Settings > Apps > Installed apps.", row.Name);
            return;
        }

        AppsStatus = Localizer.F("Uninstalling {0}...", row.Name);
        if (!await RunAndWait(s.Program, s.Arguments))
        {
            AppsStatus = Localizer.F("The uninstaller for {0} could not be started. Remove it in Settings > Apps > Installed apps.", row.Name);
            return;
        }

        await ListAppsAsync();
        AppsStatus = AppRows.Any(r => r.Name == row.Name && r.App.UninstallCommand == row.App.UninstallCommand)
            ? Localizer.F("{0} is still installed: its uninstaller was closed or is still finishing. Choose List apps to check again.", row.Name)
            : Localizer.F("{0} was uninstalled. Anything it left behind shows under Leftovers.", row.Name);
    }

    /// <summary>Whether an uninstaller file is still there; replaceable for tests.</summary>
    public Func<string, bool> UninstallerExists { get; init; } = File.Exists;

    /// <summary>
    /// Runs a program and waits for it to finish; replaceable so tests never launch
    /// anything. Windows installers cannot run two at a time, so uninstallers go
    /// one after another.
    /// </summary>
    public Func<string, string, Task<bool>> RunAndWait { get; init; } = async (program, arguments) =>
    {
        try
        {
            using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(program, arguments) { UseShellExecute = true });
            if (process is null) return false;
            await process.WaitForExitAsync();
            return true;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            AppLog.Error("Could not start " + program, ex);
            return false;
        }
    };

    [ObservableProperty] private bool _isUninstallingSelected;

    /// <summary>
    /// Uninstalls the ticked apps, like BCUninstaller or IObit Uninstaller: one
    /// question listing them all, then each app's own uninstaller in turn (each
    /// still asks its own questions). An app whose command cannot be understood is
    /// left for Windows' Installed apps, and the person is told which.
    /// </summary>
    [RelayCommand]
    private async Task UninstallSelectedAsync()
    {
        var chosen = AppRows.Where(r => r.IsSelected).ToList();
        if (chosen.Count == 0)
        {
            AppsStatus = Localizer.T("Tick the apps to uninstall first.");
            return;
        }

        var total = LocationRowViewModel.FormatSize(chosen.Sum(r => r.App.SizeBytes));
        var confirmed = _confirmation.Confirm(
            Localizer.N(chosen.Count, "Uninstall {0} app?", "Uninstall {0} apps?"),
            Localizer.F("This frees about {0}. Each app's own uninstaller runs in turn and may ask you questions; nothing else is removed.", total)
            + "\n\n" + ConfirmList(chosen.Select(r => $"  {r.Size}  {r.Name}")));
        if (!confirmed) return;

        IsUninstallingSelected = true;
        var done = 0;
        var notStarted = new List<string>();
        try
        {
            foreach (var row in chosen)
            {
                AppsStatus = Localizer.F("Uninstalling {0} ({1} of {2})...", row.Name, done + notStarted.Count + 1, chosen.Count);
                var split = InstalledApps.SplitCommand(row.App.UninstallCommand);
                if (split is { } s && await RunAndWait(s.Program, s.Arguments)) done++;
                else notStarted.Add(row.Name);
            }
        }
        finally
        {
            IsUninstallingSelected = false;
        }
        if (done > 0) await ListAppsAsync();

        AppsStatus = notStarted.Count == 0
            ? Localizer.N(done, "Ran the uninstaller of {0} app. Choose List apps to see what is left.", "Ran the uninstallers of {0} apps. Choose List apps to see what is left.")
            : Localizer.N(done, "Ran {0} uninstaller. Not started: {1}. Remove those in Windows' Installed apps.", "Ran {0} uninstallers. Not started: {1}. Remove those in Windows' Installed apps.", string.Join(", ", notStarted));
    }

    [RelayCommand]
    private void OpenInstalledAppsSettings() => StartProgram("ms-settings:appsfeatures", "");
}

/// <summary>One program that starts at sign-in.</summary>
public sealed record StartupRowViewModel(string Name, string Detail, string State)
{
    public StartupApp? App { get; init; }
    public bool IsOn => App?.State == StartupState.On;

    /// <summary>Your own entries get a switch; all-users ones show their state and need Windows' page.</summary>
    public bool CanSwitch => App?.CanSwitch == true;
    public bool ShowsStateOnly => !CanSwitch;

    public string SwitchName => Localizer.F("Start {0} when I sign in", Name);

    /// <summary>What a screen reader says for this row.</summary>
    public override string ToString() => Name + ", " + State;
}

/// <summary>
/// What starts at sign-in. Your own programs are switched on or off here exactly as Task Manager
/// and Windows' Startup apps page do (the same record, nothing deleted, switching back undoes
/// it). Programs set up for all users need an administrator, so Windows' page is offered for them.
/// </summary>
public sealed partial class MainViewModel
{
    public ObservableCollection<StartupRowViewModel> StartupRows { get; } = [];

    [ObservableProperty] private string _startupStatus = "";

    /// <summary>Where the list comes from; replaceable for tests.</summary>
    public Func<CancellationToken, Task<IReadOnlyList<StartupApp>>> ReadStartupApps { get; init; } = StartupApps.ReadAsync;

    [RelayCommand]
    private async Task ListStartupAppsAsync()
    {
        var apps = await ReadStartupApps(CancellationToken.None);
        _startupApps = apps;
        StartupRows.Clear();
        foreach (var a in apps)
            StartupRows.Add(new StartupRowViewModel(a.Name,
                (a.ProgramMissing(StartupProgramExists) ? Localizer.T("Its program is no longer on this PC") + " · " : "") + Localizer.T(a.Source) + " · " + a.Command, a.State switch
            {
                StartupState.On => Localizer.T("Starts at sign-in"),
                StartupState.Off => Localizer.T("Turned off"),
                _ => Localizer.T("State not known")
            }) { App = a });

        var on = apps.Count(a => a.State == StartupState.On);
        StartupStatus = Localizer.N(on, "{0} program starts when you sign in ({1} turned off). Use a switch to turn one off; turning it back on undoes it.",
            "{0} programs start when you sign in ({1} turned off). Use a switch to turn one off; turning it back on undoes it.", apps.Count(a => a.State == StartupState.Off));

        // Left behind by uninstalled apps: Windows tries to start them at every sign-in and fails.
        var gone = apps.Count(a => a.State == StartupState.On && a.ProgramMissing(StartupProgramExists));
        if (gone > 0)
            StartupStatus += " " + Localizer.N(gone, "{0} of them points to a program that is no longer on this PC; turn it off.",
                "{0} of them point to programs that are no longer on this PC; turn those off.");
    }

    /// <summary>Whether a startup program's file exists; replaceable for tests.</summary>
    public Func<string, bool> StartupProgramExists { get; init; } = File.Exists;

    /// <summary>Writes the on/off record. Replaceable for tests, so a test never changes the real list.</summary>
    public IStartupSwitch? StartupSwitch { get; init; }

    /// <summary>Switches scheduled tasks. Replaceable for tests, so a test never changes a real task.</summary>
    public ITaskScheduler? TaskScheduler { get; init; }

    [RelayCommand]
    private async Task SwitchStartupAsync(StartupRowViewModel? row)
    {
        if (row?.App is not { } app) return;
        var turnOn = app.State != StartupState.On;
        var ok = StartupApps.Switch(app, turnOn, StartupSwitch, tasks: TaskScheduler);

        // A task registered for all users (many vendor updaters) can only be changed by an
        // administrator: ask, and let Windows' own schtasks switch it.
        if (!ok && app.TaskPath is { } path && !path.Contains('"') && _confirmation.Confirm(
                Localizer.F("Switch {0}?", app.Name),
                Localizer.F("{0} was set up for every account on this PC, so Windows asks for administrator permission to change it. Nothing is removed; you can switch it back the same way.", app.Name)))
        {
            var ran = await RunElevated("schtasks.exe", $"/Change /TN \"{path}\" {(turnOn ? "/ENABLE" : "/DISABLE")}");
            ok = ran == true;
        }
        AppLog.Info($"Startup {(turnOn ? "on" : "off")}: {app.Name} ({app.ApprovedList}) {(ok ? "done" : "refused")}");
        await ListStartupAppsAsync();
        StartupStatus = ok
            ? (turnOn ? Localizer.F("{0} will start when you sign in again.", app.Name)
                      : Localizer.F("{0} will no longer start when you sign in. Nothing was removed; switch it back on any time.", app.Name))
            : app.TaskPath is not null
                ? Localizer.F("{0} could not be switched: it belongs to Windows or another account. An administrator can change it in Task Scheduler.", app.Name)
                : Localizer.F("{0} could not be switched here. Change it in Windows' Startup apps.", app.Name);
    }

    [RelayCommand]
    private void OpenStartupSettings() => StartProgram("ms-settings:startupapps", "");
}

/// <summary>One folder left behind by an app that was uninstalled.</summary>
public sealed record LeftoverRowViewModel(string Path, string AppName, string Size, string Detail, long Bytes = 0)
{
    /// <summary>What a screen reader says for this row.</summary>
    public override string ToString() => AppName + ", " + Size;
}

/// <summary>
/// Folders left behind by apps this tool saw installed and that are now gone,
/// under strict name rules (AppLeftovers). Shown, never deleted: each opens in
/// File Explorer, where the person decides.
/// </summary>
public sealed partial class MainViewModel
{
    public ObservableCollection<LeftoverRowViewModel> LeftoverRows { get; } = [];

    [ObservableProperty] private string _leftoversStatus = "";

    /// <summary>Where the apps seen last time are remembered; replaceable for tests.</summary>
    public string AppsSeenPath { get; init; } = Path.Combine(DevStorage.Core.AppPaths.DataDirectory, "apps-seen.json");

    /// <summary>Where leftovers are looked for; replaceable for tests.</summary>
    public IReadOnlyList<string> LeftoverRoots { get; init; } =
    [
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData)
    ];

    private async Task FindLeftoversAsync(IReadOnlyList<InstalledApp> apps)
    {
        var now = apps.Select(a => new SeenApp(a.Name, a.Publisher)).ToList();
        var before = ReadSeen();

        LeftoverRows.Clear();
        if (before is null)
        {
            LeftoversStatus = Localizer.T("The app list is remembered now. Next time, folders left behind by apps you uninstall will show here.");
        }
        else
        {
            var removed = AppLeftovers.Removed(before, now);
            var found = await Task.Run(() => AppLeftovers.Find(removed, now, LeftoverRoots));
            foreach (var f in found)
                LeftoverRows.Add(new LeftoverRowViewModel(f.Path, f.AppName, LocationRowViewModel.FormatSize(f.Bytes),
                    Localizer.F("left by {0}, which was uninstalled", f.AppName) + " · " + f.Path, f.Bytes));

            LeftoversStatus = found.Count == 0
                ? Localizer.T("No folders left behind by apps you uninstalled.")
                : Localizer.N(found.Count, "{0} folder left behind by an uninstalled app, {1}. Look at it before removing it; nothing was changed.",
                    "{0} folders left behind by uninstalled apps, {1}. Look at each before removing it; nothing was changed.", LocationRowViewModel.FormatSize(found.Sum(f => f.Bytes)));
        }

        SaveSeen(now);
    }

    /// <summary>
    /// Moves one leftover folder to the Recycle Bin after asking. It is checked again first: still
    /// there, still not a link. A folder in ProgramData may need an administrator; then it is left
    /// and the person is told.
    /// </summary>
    [RelayCommand]
    private async Task RemoveLeftoverAsync(LeftoverRowViewModel? row)
    {
        if (row is null) return;
        if (!_confirmation.Confirm(Localizer.T("Move to Recycle Bin"),
                Localizer.F("Move the folder {0} left behind ({1}) to the Recycle Bin?", row.AppName, row.Size) + "\n\n  " + row.Path + "\n\n" +
                Localizer.T("It may hold the app's settings or saved work, which a reinstall would use again. You can put it back from the Recycle Bin.")))
            return;

        var recycler = LeftoverRecycler;
        // Through the engine: checked again by the leftover rule (inside AppData or ProgramData, an
        // app's own folder, not a link), recorded and measured.
        var outcome = await Task.Run(() => RemoveThroughEngine([DevStorage.Core.Engine.Removals.AppLeftoverAt(row.Path, row.Bytes, row.AppName)], recycler));
        var moved = outcome.Steps.Any(s => s.Status == DevStorage.Core.Engine.StepStatus.Done);
        AppLog.Info($"Leftover {row.Path}: {(moved ? "to the Recycle Bin" : "left")}");

        if (moved) LeftoverRows.Remove(row);
        LeftoversStatus = moved
            ? Localizer.F("Moved {0} to the Recycle Bin. The space comes back when the bin is emptied.", row.Path)
            : Localizer.F("{0} could not be moved; a folder in ProgramData may need an administrator. Remove it in File Explorer.", row.Path);
    }

    private List<SeenApp>? ReadSeen()
    {
        try
        {
            return File.Exists(AppsSeenPath)
                ? System.Text.Json.JsonSerializer.Deserialize<List<SeenApp>>(DevStorage.Core.OwnDataFile.ReadText(AppsSeenPath))
                : null;
        }
        catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private void SaveSeen(List<SeenApp> apps)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(AppsSeenPath)!);
            File.WriteAllText(AppsSeenPath, System.Text.Json.JsonSerializer.Serialize(apps));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    [RelayCommand]
    private void ShowFolderInExplorer(string? path)
    {
        if (path is null || !Directory.Exists(path)) return;
        StartProgram("explorer.exe", $"\"{path}\"");
    }


    public ObservableCollection<LeftoverRowViewModel> UsedInstallerRows { get; } = [];
    [ObservableProperty] private string _usedInstallersStatus = "";


    /// <summary>
    /// Installers in Downloads for programs that are installed (UsedInstallers).
    /// Shown, never deleted: each opens selected in File Explorer.
    /// </summary>
    private async Task FindUsedInstallersAsync(IReadOnlyList<InstalledApp> apps)
    {
        var found = await Task.Run(() => UsedInstallers.Find(DownloadsFolder ?? DownloadsProvenance.DefaultFolder, apps));
        UsedInstallerRows.Clear();
        foreach (var f in found)
            UsedInstallerRows.Add(new LeftoverRowViewModel(f.Path, Path.GetFileName(f.Path), LocationRowViewModel.FormatSize(f.Bytes),
                Localizer.F("installer for {0}, which is installed", f.AppName) + " · " + Path.GetDirectoryName(f.Path), f.Bytes));

        UsedInstallersStatus = found.Count == 0
            ? ""
            : Localizer.N(found.Count, "{0} installer in Downloads is for a program you already installed, {1}. You can usually delete it; nothing was changed.",
                "{0} installers in Downloads are for programs you already installed, {1}. You can usually delete them; nothing was changed.",
                LocationRowViewModel.FormatSize(found.Sum(f => f.Bytes)));
    }
}
