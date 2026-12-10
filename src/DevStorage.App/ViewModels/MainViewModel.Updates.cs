using CommunityToolkit.Mvvm.Input;
using DevStorage.Core.Diagnostics;

namespace DevStorage.App.ViewModels;

/// <summary>Check for updates: shown only when the build names an update repository.</summary>
public sealed partial class MainViewModel
{
    // The Store copy is updated by the Store; its button opens Sparewise's Store page, which shows Update when one is waiting.
    public bool CanCheckForUpdates => AppUpdates.Enabled || IsStoreCopy();

    /// <summary>Report a problem works in every copy that knows the repository, the Store copy included.</summary>
    public bool CanReportProblem => AppUpdates.RepositoryUrl is not null;

    // Available even while a scan runs: the first launch starts a full check that takes minutes, and a
    // greyed-out Updates button then looked missing. Only a check already under way disables it.
    private bool _checkingUpdates;
    private bool CanCheckUpdatesNow => !_checkingUpdates;

    [RelayCommand(CanExecute = nameof(CanCheckUpdatesNow))]
    private async Task CheckForUpdatesAsync()
    {
        if (IsStoreCopy())
        {
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ms-windows-store://pdp/?ProductId=" + StoreProductId) { UseShellExecute = true });
                StatusText = Localizer.T("Opened Sparewise in the Microsoft Store. If an update is waiting, it shows an Update button there.");
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                StatusText = Localizer.T("Could not open the Microsoft Store. Updates also arrive by themselves through the Store.");
            }
            return;
        }
        if (!AppUpdates.Enabled) return;
        _checkingUpdates = true;
        var downloading = false;
        CheckForUpdatesCommand.NotifyCanExecuteChanged();

        try
        {
            var manager = AppUpdates.CreateManager();

            if (!manager.IsInstalled)
            {
                StatusText = Localizer.T("Updates apply to the installed version. This copy was run from the zip, so download the new release instead.");
                ShowResult(StatusText, freedSpace: false);
                return;
            }

            StatusText = Localizer.T("Checking for updates...");
            var update = await manager.CheckForUpdatesAsync();

            if (update is null)
            {
                StatusText = Localizer.F("You have the latest version ({0}).", AppInfo.Version);
                ShowResult(StatusText, freedSpace: false);
                return;
            }

            var version = update.TargetFullRelease.Version.ToString();
            if (!_confirmation.Confirm(Localizer.T("Update available"),
                    Localizer.F("Version {0} is available (you have {1}).", version, AppInfo.Version) + "\n\n" + Localizer.T("Download it and restart now?")))
            {
                StatusText = Localizer.F("Version {0} is available. It will be offered again next time.", version);
                ShowResult(StatusText, freedSpace: false);
                return;
            }

            IsScanning = true;
            downloading = true;
            await manager.DownloadUpdatesAsync(update, percent => StatusText = Localizer.F("Downloading update... {0}%", percent));
            AppLog.Info($"Applying update to {version}");
            manager.ApplyUpdatesAndRestart(update.TargetFullRelease);
        }
        catch (Exception ex)
        {
            // A failed update check must never disturb the rest of the app.
            AppLog.Warn($"Update check failed: {ex.Message}");
            StatusText = Localizer.T("Could not check for updates right now.");
            ShowResult(StatusText + " " + Localizer.T("Check the internet connection, or download the newest version from sparewise.app."), freedSpace: false);
        }
        finally
        {
            _checkingUpdates = false;
            CheckForUpdatesCommand.NotifyCanExecuteChanged();
            if (downloading) IsScanning = false;
        }
    }
}

public sealed partial class MainViewModel
{
    /// <summary>
    /// Opens a pre-filled GitHub issue in the browser: the app and Windows versions and the last few
    /// problems from the log with paths and names removed. The person reads it and sends it, or not. Shown only when the
    /// build names the repository.
    /// </summary>
    [RelayCommand]
    private void ReportProblem()
    {
        string? log = null;
        try { if (System.IO.File.Exists(AppLog.LogPath)) log = DevStorage.Core.OwnDataFile.ReadText(AppLog.LogPath); }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException) { }
        if (AppUpdates.IssueUrl(AppInfo.Version, Environment.OSVersion.VersionString, log) is not { } url) return;

        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            StatusText = Localizer.F("Could not open the browser. Report problems at {0}", AppUpdates.RepositoryUrl + "/issues");
        }
    }

    /// <summary>"How did it go?" is offered after a result, only when the build names a feedback form.</summary>
    public bool HasFeedbackForm => AppInfo.FeedbackUrl.Length > 0;

    /// <summary>Opens the owner's short feedback form in the browser. Nothing about this PC is put in the link.</summary>
    [RelayCommand]
    private void GiveFeedback()
    {
        if (!HasFeedbackForm) return;
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(AppInfo.FeedbackUrl) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            StatusText = Localizer.F("Could not open the browser. The feedback form is at {0}", AppInfo.FeedbackUrl);
        }
    }
}
