using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevStorage.Core.Cleanup;
using DevStorage.Core.Engine;
using DevStorage.Core.Diagnostics;

namespace DevStorage.App.ViewModels;

/// <summary>
/// Smart Care: after Smart Scan, the safe things in one place, ticked by what is safest to do
/// at once, and one confirmation for all of them. Caches that rebuild themselves and Windows junk
/// go to the Recycle Bin through the same engine and checks as their own buttons; app updates
/// (unticked at first, since an update can close an app) run each app's own installer. Nothing
/// that exists only here is ever part of it.
/// </summary>
public sealed partial class MainViewModel
{
    [ObservableProperty] private bool _careCaches = true;
    [ObservableProperty] private bool _careJunk = true;
    [ObservableProperty] private bool _careUpdates;
    [ObservableProperty] private bool _careDiskCleanup;
    [ObservableProperty] private bool _careStartupGone = true;

    /// <summary>Build folders of projects unchanged for six months, when projects were scanned. Unticked at first:
    /// they come back with each project's install, which takes time.</summary>
    [ObservableProperty] private bool _careProjects;
    [ObservableProperty] private bool _hasCareProjects;
    [ObservableProperty] private string _careProjectsText = "";
    [ObservableProperty] private bool _hasCareStartupGone;
    [ObservableProperty] private string _careStartupGoneText = "";
    [ObservableProperty] private bool _hasCareDiskCleanup;
    [ObservableProperty] private bool _hasCare;
    [ObservableProperty] private string _careCachesText = "";
    [ObservableProperty] private string _careJunkText = "";
    [ObservableProperty] private string _careUpdatesText = "";
    [ObservableProperty] private string _careStartupText = "";
    [ObservableProperty] private bool _hasCareCaches;
    [ObservableProperty] private bool _hasCareJunk;
    [ObservableProperty] private bool _hasCareUpdates;
    [ObservableProperty] private string _careResult = "";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCareHeadline))]
    private string _careHeadline = "";

    public bool HasCareHeadline => CareHeadline.Length > 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCareHeadlineDetail))]
    private string _careHeadlineDetail = "";

    public bool HasCareHeadlineDetail => CareHeadlineDetail.Length > 0;

    private List<LocationRowViewModel> CareCacheRows() => Rows.Where(r => r.CanDelete && r.SizeBytes > 0)
        .GroupBy(r => r.ResolvedPath, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).ToList();

    /// <summary>Fills the Smart Care card from what Smart Scan found. Changes nothing.</summary>
    private void BuildCare()
    {
        var caches = CareCacheRows();
        var gone = StartupGone();
        // What Smart Care offers and what is ticked at first is decided in Core (CarePlan); the window words it.
        var plan = DevStorage.Core.Reporting.CarePlan.Build(caches.Count, caches.Sum(r => r.SizeBytes), _junk.Count, _junk.Sum(j => j.Bytes),
            gone.Count, AppUpdateRows.Count,
            SystemRows.Where(r => DiskCleanupRows.Contains(r.Item.Id)).Sum(r => r.Item.SizeBytes ?? 0));
        HasCareCaches = plan.Has(DevStorage.Core.Reporting.CareKind.Caches);
        CareCachesText = Localizer.N(caches.Count, "Clear {0} cache that rebuilds by itself: {1}",
            "Clear {0} caches that rebuild by themselves: {1}", LocationRowViewModel.FormatSize(caches.Sum(r => r.SizeBytes)));

        // The one number for the top of the card: what goes to the Recycle Bin with the default ticks.
        // Under 1 MB the big green number reads as a joke ("free 16.3 KB"); the lines below still list it.
        CareHeadline = plan.SafeBytes >= 1024 * 1024 ? Localizer.F("You can free {0}", LocationRowViewModel.FormatSize(plan.SafeBytes)) : "";

        // The drive ring beside this card says "Caches that rebuild themselves" for the caches alone; when old Windows files are
        // in the headline too, the two numbers differ (26.7 GB beside 27.5 GB). Say what the headline is made of.
        var cacheBytes = plan.Items.Where(i => i.OnByDefault && i.Kind == DevStorage.Core.Reporting.CareKind.Caches).Sum(i => i.Bytes);
        var junkBytes = plan.Items.Where(i => i.OnByDefault && i.Kind == DevStorage.Core.Reporting.CareKind.WindowsJunk).Sum(i => i.Bytes);
        CareHeadlineDetail = CareHeadline.Length > 0 && junkBytes > 0 && cacheBytes > 0
            ? Localizer.F("{0} of caches and {1} of old Windows files", LocationRowViewModel.FormatSize(cacheBytes), LocationRowViewModel.FormatSize(junkBytes))
            : "";

        HasCareJunk = plan.Has(DevStorage.Core.Reporting.CareKind.WindowsJunk);
        CareJunkText = Localizer.F("Clean Windows junk: {0}", LocationRowViewModel.FormatSize(_junk.Sum(j => j.Bytes)));

        HasCareUpdates = plan.Has(DevStorage.Core.Reporting.CareKind.AppUpdates);
        CareUpdatesText = Localizer.N(AppUpdateRows.Count, "Update {0} app (it may close while it updates)",
            "Update {0} apps (each may close while it updates)");

        var startup = _startupApps.Count(a => a.State == DevStorage.Core.Analysis.StartupState.On && a.CanSwitch && !a.ProgramMissing(StartupProgramExists));
        CareStartupText = startup == 0 ? "" : Localizer.N(startup,
            "{0} of your programs starts when you sign in. Turn off the ones you do not need on Installed apps.",
            "{0} of your programs start when you sign in. Turn off the ones you do not need on Installed apps.");

        // Sign-in entries left by uninstalled apps: their program is gone, so switching them off
        // changes nothing but a failed start at every sign-in, and switching back is one click.
        HasCareStartupGone = plan.Has(DevStorage.Core.Reporting.CareKind.StartupLeftovers);
        CareStartupGoneText = Localizer.N(gone.Count, "Turn off {0} sign-in entry left by an uninstalled app",
            "Turn off {0} sign-in entries left by uninstalled apps");

        // Windows' own Disk Cleanup, when Windows extras found leftovers it removes. Unticked: it asks
        // for administrator permission and can take minutes.
        HasCareDiskCleanup = plan.Has(DevStorage.Core.Reporting.CareKind.WindowsDiskCleanup);

        var idle = Projects.Where(p => p.IsIdleProject).ToList();
        var idleBytes = idle.Sum(p => p.Artifact.SizeBytes);
        HasCareProjects = idleBytes >= 100L * 1024 * 1024;
        CareProjectsText = Localizer.F("Clear build folders of projects unchanged for six months: {0} (each project reinstalls them)", LocationRowViewModel.FormatSize(idleBytes));

        HasCare = !plan.IsEmpty || HasCareProjects;
        _careSafeBytes = plan.SafeBytes;
        RefreshHomeTabs();
        CareResult = "";
        DoCareCommand.NotifyCanExecuteChanged();
    }

    partial void OnCareCachesChanged(bool value) => DoCareCommand.NotifyCanExecuteChanged();
    partial void OnCareJunkChanged(bool value) => DoCareCommand.NotifyCanExecuteChanged();
    partial void OnCareUpdatesChanged(bool value) => DoCareCommand.NotifyCanExecuteChanged();
    partial void OnCareDiskCleanupChanged(bool value) => DoCareCommand.NotifyCanExecuteChanged();
    partial void OnCareStartupGoneChanged(bool value) => DoCareCommand.NotifyCanExecuteChanged();
    partial void OnCareProjectsChanged(bool value) => DoCareCommand.NotifyCanExecuteChanged();

    private List<DevStorage.Core.Analysis.StartupApp> StartupGone() => _startupApps
        .Where(a => a.State == DevStorage.Core.Analysis.StartupState.On && a.CanSwitch && a.TaskPath is null && a.ProgramMissing(StartupProgramExists))
        .ToList();

    private bool CanDoCare() => (CareCaches && HasCareCaches) || (CareJunk && HasCareJunk) || (CareUpdates && HasCareUpdates) || (CareDiskCleanup && HasCareDiskCleanup) || (CareStartupGone && HasCareStartupGone) || (CareProjects && HasCareProjects);

    [RelayCommand(CanExecute = nameof(CanDoCare))]
    private async Task DoCareAsync()
    {
        var caches = CareCaches ? CareCacheRows() : [];
        var junk = CareJunk ? _junk : [];
        var updates = CareUpdates ? AppUpdateRows.ToList() : [];
        var diskCleanup = CareDiskCleanup && HasCareDiskCleanup;
        var startupGone = CareStartupGone ? StartupGone() : [];
        var projects = CareProjects && HasCareProjects ? Projects.Where(p => p.IsIdleProject).ToList() : [];

        var lines = new List<string>();
        if (caches.Count > 0) lines.Add("• " + CareCachesText);
        if (junk.Count > 0) lines.Add("• " + CareJunkText);
        if (updates.Count > 0) lines.Add("• " + CareUpdatesText);
        if (startupGone.Count > 0) lines.Add("• " + CareStartupGoneText);
        if (projects.Count > 0) lines.Add("• " + CareProjectsText);
        if (diskCleanup) lines.Add("• " + Localizer.T("Windows Update leftovers with Windows' own Disk Cleanup (asks for administrator permission)"));
        if (lines.Count == 0) return;

        if (!_confirmation.Confirm(Localizer.T("Smart Care"),
                Localizer.T("Do these now?") + "\n\n" + string.Join("\n", lines) + "\n\n" +
                Localizer.T("Caches and junk go to the Recycle Bin; the space comes back when you empty it. Nothing of your own is touched.") +
                (caches.Count > 0 ? "\n\n" + RedownloadNote(caches) : "") +
                (updates.Count > 0 ? "\n\n" + UpdateWarning(updates.Count) : "") +
                BinOverflowNote(caches.Select(r => (r.ResolvedPath, r.SizeBytes)).Concat(junk.Select(j => (j.Path, j.Bytes))).Concat(projects.Select(p => (p.ArtifactPath, p.Artifact.SizeBytes))))))
            return;

        var done = new List<string>();
        long freedBytes = 0, diskCleanupFreed = 0;
        if (startupGone.Count > 0)
        {
            var switched = startupGone.Count(a => DevStorage.Core.Analysis.StartupApps.Switch(a, false, StartupSwitch, tasks: TaskScheduler));
            done.Add(Localizer.N(switched, "{0} sign-in entry turned off", "{0} sign-in entries turned off"));
            await ListStartupAppsAsync();
        }
        var junkFiles = junk;
        if (junkFiles.Count > 0)
        {
            var recycler = JunkRecycler;
            var r = await Task.Run(() => RemoveThroughEngine(junkFiles.Select(Removals.JunkFile), recycler));
            freedBytes += r.RemovedBytes;
            done.Add(Localizer.F("Windows junk: {0} to the Recycle Bin", LocationRowViewModel.FormatSize(r.RemovedBytes)));
            await FindJunkAsync();
        }
        if (updates.Count > 0)
        {
            await RunUpdatesAsync(updates);
            done.Add(AppUpdatesStatus);
        }
        if (diskCleanup)
        {
            var before = ReadSystemDrive()?.FreeBytes;
            var ran = await RunElevated("cmd.exe", DevStorage.Core.Cleanup.WindowsDiskCleanup.Command());
            var freed = ran == true && before is { } b && ReadSystemDrive()?.FreeBytes is { } a ? Math.Max(0, a - b) : 0;
            freedBytes += freed;
            diskCleanupFreed = freed;
            done.Add(ran is null
                ? Localizer.T("Disk Cleanup: administrator prompt declined")
                : Localizer.F("Disk Cleanup: {0} freed", LocationRowViewModel.FormatSize(freed)));
        }
        if (projects.Count > 0)
        {
            var moved = await MoveProjectFoldersAsync(projects);
            freedBytes += moved;
            done.Add(Localizer.F("Project build folders: {0} to the Recycle Bin", LocationRowViewModel.FormatSize(moved)));
        }
        if (caches.Count > 0)
        {
            foreach (var row in Rows) row.IsSelected = false;
            foreach (var row in caches) row.IsSelected = true;
            // What actually moved, measured by the engine, not what was planned: a cache an open program
            // holds (a browser's, say) stays where it is, and the result must not claim it.
            var outcome = await RecycleCachesAsync(caches);
            var moved = outcome?.RemovedBytes ?? 0;
            var inUse = outcome?.Steps.Sum(s => s.LeftInUse) ?? 0;
            freedBytes += moved;
            if (moved == 0 && inUse > 0)
            {
                // Nothing could move: name what is open instead of reporting "0 B to the Recycle Bin".
                var held = outcome!.Steps.Where(s => s.LeftInUse > 0).Select(s => s.Step.Name).Distinct();
                done.Add(Localizer.F("{0}: in use by an open program, so nothing was moved. Close it and try again.", string.Join(", ", held)));
            }
            else
                done.Add(Localizer.F("Caches: {0} to the Recycle Bin", LocationRowViewModel.FormatSize(moved)) +
                    (inUse > 0 ? " (" + Localizer.N(inUse, "{0} file in use was left; close the program using it and delete again to clear it.",
                        "{0} files in use were left; close the program using them and delete again to clear them.") + ")" : ""));
            Section = AppSection.Home;
        }

        AppLog.Info("Smart Care: " + string.Join("; ", done));
        BuildCare();
        // The bin note only when something actually went to the bin.
        CareResult = string.Join(" · ", done).TrimEnd('.') + "." + (freedBytes - diskCleanupFreed > 0 ? " " + Localizer.T("The space comes back when the bin is emptied.") : "");
        // Caches and junk sit in the Recycle Bin until it is emptied; the result says so rather than overclaim.
        var inBin = freedBytes - diskCleanupFreed;
        if (freedBytes > 0) ShowResult(FreedSentence(freedBytes) + (inBin > 0 ? " " + Localizer.T("The space comes back when the bin is emptied.") : ""), inBin);
    }

    /// <summary>"You freed 15.7 GB, about 3,900 photos or 44 minutes of 4K video." for the result banner and its picture.</summary>
    internal static string FreedSentence(long bytes)
    {
        var size = LocationRowViewModel.FormatSize(bytes);
        var (photos, minutes) = DevStorage.Core.Reporting.SpaceEquivalents.For(bytes);
        var culture = System.Globalization.CultureInfo.CurrentCulture;
        if (minutes >= 1)
            return Localizer.F("You freed {0}, about {1} photos or {2} minutes of 4K video.", size, photos.ToString("N0", culture), minutes.ToString("N0", culture));
        if (photos >= 10)
            return Localizer.F("You freed {0}, about {1} photos.", size, photos.ToString("N0", culture));
        return Localizer.F("You freed {0}.", size);
    }
}
