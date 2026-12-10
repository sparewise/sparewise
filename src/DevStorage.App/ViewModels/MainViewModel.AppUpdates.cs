using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevStorage.Core.Analysis;
using DevStorage.Core.Diagnostics;

namespace DevStorage.App.ViewModels;

/// <summary>One app with a newer version, on the Installed apps page.</summary>
public sealed record AppUpdateRowViewModel(string Name, string Id, string Versions)
{
    /// <summary>What a screen reader says for this row.</summary>
    public override string ToString() => Name + ", " + Versions;
}

/// <summary>
/// Keep apps up to date, through winget (built into Windows) and its community source only.
/// Checking changes nothing. Each update asks first, says it accepts the app's license as
/// installing it would, and runs that app's own installer quietly, one at a time.
/// </summary>
public sealed partial class MainViewModel
{
    public ObservableCollection<AppUpdateRowViewModel> AppUpdateRows { get; } = [];

    [ObservableProperty] private string _appUpdatesStatus = "";
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CheckAppUpdatesCommand), nameof(UpdateAppCommand), nameof(UpdateAllAppsCommand))]
    private bool _isUpdatingApps;
    [ObservableProperty] private bool _hasAppUpdates;

    /// <summary>Runs winget. Replaceable for tests, so no real app is ever updated by one.</summary>
    public DevStorage.Core.Analysis.AppUpdates.Runner WingetRunner { get; init; } = DevStorage.Core.Analysis.AppUpdates.DefaultRunner;

    private bool CanUseWinget() => !IsUpdatingApps;

    [RelayCommand(CanExecute = nameof(CanUseWinget))]
    private async Task CheckAppUpdatesAsync()
    {
        IsUpdatingApps = true;
        AppUpdatesStatus = Localizer.T("Checking for app updates...");
        try
        {
            var updates = await DevStorage.Core.Analysis.AppUpdates.ListAsync(WingetRunner);
            AppUpdateRows.Clear();
            if (updates is null)
            {
                AppUpdatesStatus = Localizer.T("Could not check for updates: winget, the app installer built into Windows, is missing or did not answer.");
                return;
            }
            foreach (var u in updates)
                AppUpdateRows.Add(new AppUpdateRowViewModel(u.Name, u.Id, Localizer.F("{0} → {1}", u.Version, u.Available)));
            HasAppUpdates = updates.Count > 0;
            AppUpdatesStatus = updates.Count == 0
                ? Localizer.T("Every app winget knows is up to date.")
                : Localizer.N(updates.Count, "{0} app has a newer version. Nothing was changed.", "{0} apps have a newer version. Nothing was changed.");
        }
        finally
        {
            IsUpdatingApps = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanUseWinget))]
    private async Task UpdateAppAsync(AppUpdateRowViewModel? row)
    {
        if (row is null) return;
        if (!_confirmation.Confirm(Localizer.F("Update {0}", row.Name),
                Localizer.F("Update {0} ({1})?", row.Name, row.Versions) + "\n\n" + UpdateWarning(1)))
            return;
        await RunUpdatesAsync([row]);
    }

    [RelayCommand(CanExecute = nameof(CanUseWinget))]
    private async Task UpdateAllAppsAsync()
    {
        var rows = AppUpdateRows.ToList();
        if (rows.Count == 0) return;
        if (!_confirmation.Confirm(Localizer.T("Update all apps"),
                Localizer.N(rows.Count, "Update {0} app?", "Update {0} apps?") + "\n\n" +
                string.Join("\n", rows.Take(20).Select(r => $"  {r.Name}  {r.Versions}")) + "\n\n" + UpdateWarning(rows.Count)))
            return;
        await RunUpdatesAsync(rows);
    }

    private static string UpdateWarning(int count) =>
        Localizer.N(count,
            "Its own installer runs quietly and may close the app while it updates. This accepts the app's license, as installing it would.",
            "Each app's own installer runs quietly, one at a time, and may close that app while it updates. This accepts each app's license, as installing it would.");

    private async Task RunUpdatesAsync(IReadOnlyList<AppUpdateRowViewModel> rows)
    {
        IsUpdatingApps = true;
        int done = 0, failed = 0;
        try
        {
            for (var i = 0; i < rows.Count; i++)
            {
                AppUpdatesStatus = Localizer.F("Updating {0} ({1} of {2})...", rows[i].Name, i + 1, rows.Count);
                var result = await DevStorage.Core.Analysis.AppUpdates.UpdateAsync(rows[i].Id, acceptLicense: true, WingetRunner);
                if (result is { ExitCode: 0 })
                {
                    done++;
                    AppUpdateRows.Remove(rows[i]);
                }
                else
                {
                    failed++;
                    AppLog.Warn($"Update of {rows[i].Id} did not finish: exit {result?.ExitCode}");
                }
            }
        }
        finally
        {
            IsUpdatingApps = false;
            HasAppUpdates = AppUpdateRows.Count > 0;
        }
        AppUpdatesStatus = Localizer.N(done, "Updated {0} app.", "Updated {0} apps.") +
            (failed > 0 ? " " + Localizer.N(failed, "{0} did not finish; try it again or update it from the app itself.", "{0} did not finish; try them again or update them from each app.") : "");
    }
}
