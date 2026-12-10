using System.IO;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevStorage.Core;
using DevStorage.Core.Diagnostics;

namespace DevStorage.App.ViewModels;

/// <summary>
/// Automatic updates for the installed copy (the Microsoft Store copy is updated by the Store). On by default: at most
/// once a day, after the window opens, a newer release is downloaded in the background, and it is installed when
/// Sparewise closes, so nothing restarts while it is being used. Turned off in Settings.
/// </summary>
public sealed partial class MainViewModel
{
    /// <summary>Where the choice and the last check are kept; replaceable for tests.</summary>
    public string AutoUpdateSettingsPath { get; init; } = Path.Combine(AppPaths.DataDirectory, "updates.json");

    [ObservableProperty]
    private bool _autoUpdate = true;

    private bool _autoUpdateLoaded;

    public bool CanAutoUpdate => AppUpdates.Enabled;

    /// <summary>Clear an editor's rebuilding caches when it closes (off unless turned on; works while Sparewise runs in the notification area).</summary>
    [ObservableProperty]
    private bool _quitClean;

    /// <summary>Where the choice is kept; replaceable for tests.</summary>
    public string QuitCleanPath { get; init; } = DevStorage.Core.Engine.QuitClean.SettingPath;
    private bool _quitCleanLoaded;

    public void LoadQuitClean() => ApplyQuitClean(DevStorage.Core.Engine.QuitClean.IsOn(QuitCleanPath));

    internal void ApplyQuitClean(bool on)
    {
        QuitClean = on;
        _quitCleanLoaded = true;
    }

    partial void OnQuitCleanChanged(bool value)
    {
        if (!_quitCleanLoaded) return;
        try { DevStorage.Core.Engine.QuitClean.Set(value, QuitCleanPath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>
    /// Reads the choice. No file means the person never changed the default, so updates stay on. A file that
    /// cannot be read or parsed (torn by a crash mid-write, or by the notification-area copy writing at the same
    /// moment) fails closed: updates are off until the person sets the switch again, which writes the file afresh.
    /// Turning a setting on because its file is damaged would be deciding for the person; off only means no
    /// background download, and the switch in Settings shows the state plainly.
    /// </summary>
    public void LoadAutoUpdatePreference() => ApplyAutoUpdatePreference(ReadAutoUpdatePreference(AutoUpdateSettingsPath));

    /// <summary>The saved choice as read from the file. Pure: safe on any thread.</summary>
    public readonly record struct AutoUpdateChoice(bool? Auto, DateTime? PausedUntilUtc, string? Unreadable);

    internal static AutoUpdateChoice ReadAutoUpdatePreference(string path)
    {
        try
        {
            if (!File.Exists(path)) return default;
            using var doc = JsonDocument.Parse(OwnDataFile.ReadText(path));
            DateTime? paused = null;
            if (doc.RootElement.TryGetProperty("pausedUntilUtc", out var p) && p.ValueKind == JsonValueKind.String && p.TryGetDateTime(out var until))
                paused = until.ToUniversalTime();
            bool? auto = doc.RootElement.TryGetProperty("auto", out var a) ? a.GetBoolean() : null;
            return new(auto, paused, null);
        }
        catch (Exception ex) when (ex is IOException or JsonException or InvalidOperationException or UnauthorizedAccessException)
        {
            return new(null, null, ex.Message);
        }
    }

    internal void ApplyAutoUpdatePreference(AutoUpdateChoice choice)
    {
        try
        {
            if (choice.Unreadable is { } why)
            {
                AutoUpdate = false;
                PausedUntilUtc = null;
                AppLog.Warn($"Automatic updates are off because the saved choice could not be read ({why}); set the switch in Settings to choose again.");
                return;
            }
            if (choice.PausedUntilUtc is { } until) PausedUntilUtc = until;
            if (choice.Auto is { } auto) { _choosingPause = PausedUntilUtc is not null; AutoUpdate = auto; }
        }
        finally { _autoUpdateLoaded = true; _choosingPause = false; }
        ResumeIfPauseOver(DateTime.UtcNow);
        SyncUpdateMode();
    }

    partial void OnAutoUpdateChanged(bool value)
    {
        // Turned on, or turned off any way other than the 7-day pause: no pause is left behind.
        if (value || !_choosingPause) PausedUntilUtc = null;
        if (_autoUpdateLoaded) SaveAutoUpdate(value, LastAutoCheckUtc());
        SyncUpdateMode();
        OnPropertyChanged(nameof(ShowOldVersionNotice));
    }

    /// <summary>How long "Pause for 7 days" lasts; then automatic updates turn back on by themselves, as the setting says.</summary>
    public static readonly TimeSpan UpdatePauseLength = TimeSpan.FromDays(7);

    /// <summary>When a pause ends (UTC), or null when updates are on or turned off until the person turns them on.</summary>
    public DateTime? PausedUntilUtc { get; private set; }

    private bool _choosingPause, _syncingMode;

    /// <summary>The Settings choice: 0 on, 1 paused for 7 days (comes back by itself), 2 off until turned on again.</summary>
    public IReadOnlyList<string> UpdateModeNames { get; } =
        [Localizer.T("On (recommended)"), Localizer.T("Pause for 7 days"), Localizer.T("Off until I turn them on")];

    [ObservableProperty] private int _updateModeIndex;

    public static int ModeFor(bool auto, DateTime? pausedUntilUtc) => auto ? 0 : pausedUntilUtc is null ? 2 : 1;

    private void SyncUpdateMode()
    {
        _syncingMode = true;
        try { UpdateModeIndex = ModeFor(AutoUpdate, PausedUntilUtc); }
        finally { _syncingMode = false; }
        OnPropertyChanged(nameof(UpdateModeNote));
    }

    partial void OnUpdateModeIndexChanged(int value)
    {
        if (_syncingMode) return;
        if (value == 1) PauseUpdates(DateTime.UtcNow);
        else if (value == 2 && !AutoUpdate)
        {
            // Paused, now off for good: AutoUpdate does not change, so the pause is dropped here.
            PausedUntilUtc = null;
            if (_autoUpdateLoaded) SaveAutoUpdate(false, LastAutoCheckUtc());
        }
        else AutoUpdate = value == 0;
        SyncUpdateMode();
    }

    /// <summary>Pauses automatic updates for 7 days from now; they turn back on by themselves after that.</summary>
    public void PauseUpdates(DateTime nowUtc)
    {
        PausedUntilUtc = nowUtc + UpdatePauseLength;
        _choosingPause = true;
        try
        {
            if (AutoUpdate) AutoUpdate = false;
            else if (_autoUpdateLoaded) SaveAutoUpdate(false, LastAutoCheckUtc());
        }
        finally { _choosingPause = false; }
        SyncUpdateMode();
    }

    /// <summary>A pause that has run out turns automatic updates back on (only a pause; "off" stays off).</summary>
    public void ResumeIfPauseOver(DateTime nowUtc)
    {
        if (!AutoUpdate && PausedUntilUtc is { } until && nowUtc >= until) AutoUpdate = true;
    }

    /// <summary>Under the choice: when a pause ends, or what "off" means.</summary>
    public string UpdateModeNote => UpdateModeIndex switch
    {
        1 when PausedUntilUtc is { } until => Localizer.F("Automatic updates turn back on by themselves on {0}.", until.ToLocalTime().ToString("D")),
        2 => Localizer.T("Nothing is checked or downloaded until you press Updates or turn this back on."),
        _ => Localizer.T("A newer version downloads in the background and installs when you close Sparewise."),
    };

    /// <summary>When the copy counts as old enough to mention, with automatic updates off.</summary>
    public static readonly TimeSpan OldVersionAge = TimeSpan.FromDays(60);

    /// <summary>Replaceable for tests; the day this copy was built.</summary>
    public DateTime? BuildDateUtc { get; init; } = AppInfo.BuildDateUtc;

    /// <summary>
    /// Automatic updates are off and this copy was built 60 days ago or more: the menu offers a check. Decided from
    /// the build date alone, so turning updates off really means nothing is fetched until the person clicks.
    /// </summary>
    public bool ShowOldVersionNotice => IsOldVersion(AutoUpdate, CanAutoUpdate, BuildDateUtc, DateTime.UtcNow);

    public static bool IsOldVersion(bool autoUpdate, bool updatesPossible, DateTime? builtUtc, DateTime nowUtc) =>
        !autoUpdate && updatesPossible && builtUtc is { } built && nowUtc - built >= OldVersionAge;

    private DateTime? LastAutoCheckUtc()
    {
        try
        {
            if (!File.Exists(AutoUpdateSettingsPath)) return null;
            using var doc = JsonDocument.Parse(OwnDataFile.ReadText(AutoUpdateSettingsPath));
            return doc.RootElement.TryGetProperty("lastCheckUtc", out var c) && c.TryGetDateTime(out var at) ? at : null;
        }
        catch (Exception ex) when (ex is IOException or JsonException or InvalidOperationException or UnauthorizedAccessException) { return null; }
    }

    private void SaveAutoUpdate(bool auto, DateTime? lastCheckUtc)
    {
        WriteUpdateChoice(AutoUpdateSettingsPath, auto, lastCheckUtc, PausedUntilUtc);
    }

    /// <summary>
    /// Downloads a newer release in the background when allowed and due (once a day). Says so in the status line;
    /// the update is installed by <see cref="ApplyPendingUpdateOnExit"/> when Sparewise closes. Never throws.
    /// </summary>
    public async Task AutoUpdateInBackgroundAsync()
    {
        ResumeIfPauseOver(DateTime.UtcNow);
        if (!AutoUpdate) return;
        // Shown once, as "Restart to update" in the side menu (no separate status line).
        UpdateReadyVersion = await UpdateIfDueAsync(AutoUpdateSettingsPath) ?? UpdateReadyVersion ?? PendingUpdateVersion();
    }

    /// <summary>
    /// The version downloaded and waiting, shown as "Restart to update" in the side menu (as Claude's desktop app does):
    /// the person picks the moment; closing Sparewise still installs it as before. Null when nothing waits.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUpdateReady))]
    [NotifyPropertyChangedFor(nameof(UpdateReadyTip))]
    private string? _updateReadyVersion;

    public string UpdateReadyTip => UpdateReadyVersion is { } v
        ? Localizer.F("Version {0} is ready. Sparewise closes, updates and opens again.", v) : "";

    public bool HasUpdateReady => UpdateReadyVersion is not null && !_updateHandedOff;

    /// <summary>A release an earlier run downloaded and has not installed yet, or null. Never throws.</summary>
    private static string? PendingUpdateVersion()
    {
        try
        {
            if (!AppUpdates.Enabled) return null;
            var manager = AppUpdates.CreateManager();
            return manager.IsInstalled ? manager.UpdatePendingRestart?.Version.ToString() : null;
        }
        catch (Exception ex) { AppLog.Warn($"Auto-update: could not read the waiting update: {ex.Message}"); return null; }
    }

    /// <summary>"Restart to update": installs the waiting release now and opens Sparewise again afterwards.</summary>
    [RelayCommand]
    private void RestartToUpdate()
    {
        try
        {
            var manager = AppUpdates.CreateManager();
            if (!manager.IsInstalled || manager.UpdatePendingRestart is not { } pending || _updateHandedOff) { UpdateReadyVersion = null; return; }
            AppLog.Info($"Auto-update: installing {pending.Version} now, chosen by the person; Sparewise opens again afterwards");
            manager.WaitExitThenApplyUpdates(pending, silent: true, restart: true, restartArgs: []);
            _updateHandedOff = true;
            OnPropertyChanged(nameof(HasUpdateReady));
            System.Windows.Application.Current?.Shutdown();
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Restart to update failed: {ex.Message}");
            StatusText = Localizer.T("The update could not start now. It installs when you close Sparewise.");
        }
    }

    /// <summary>
    /// The daily check shared by the window and the notification-area copy, read from the saved choice: ends a pause
    /// that has run out, does nothing while paused or off, checks at most once every 20 hours, and downloads a newer
    /// release to install on exit. Returns the downloaded version, or null. Never throws.
    /// </summary>
    public static async Task<string?> UpdateIfDueAsync(string settingsPath)
    {
        if (!AppUpdates.Enabled) return null;
        var (auto, pausedUntil, last) = ReadUpdateChoice(settingsPath);
        var now = DateTime.UtcNow;
        if (!auto && pausedUntil is { } until && now >= until)
        {
            auto = true;
            WriteUpdateChoice(settingsPath, true, last, null);
            AppLog.Info("Auto-update: the 7-day pause ended; automatic updates are on again");
        }
        if (!auto || last is { } l && now - l < TimeSpan.FromHours(20)) return null;
        try
        {
            var manager = AppUpdates.CreateManager();
            if (!manager.IsInstalled) return null;
            WriteUpdateChoice(settingsPath, true, now, null);
            var update = await manager.CheckForUpdatesAsync();
            if (update is null) return null;
            await manager.DownloadUpdatesAsync(update);
            var version = update.TargetFullRelease.Version.ToString();
            AppLog.Info($"Auto-update: {version} downloaded; installs on exit");
            return version;
        }
        catch (Exception ex)
        {
            // A failed background check must never disturb the app; the next one tries again.
            AppLog.Warn($"Auto-update skipped: {ex.Message}");
            return null;
        }
    }

    /// <summary>The saved choice: on unless turned off, when a pause ends, and the last check.</summary>
    public static (bool Auto, DateTime? PausedUntilUtc, DateTime? LastCheckUtc) ReadUpdateChoice(string path)
    {
        try
        {
            if (!File.Exists(path)) return (true, null, null);
            using var doc = JsonDocument.Parse(OwnDataFile.ReadText(path));
            var r = doc.RootElement;
            DateTime? Date(string name) => r.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && v.TryGetDateTime(out var d) ? d.ToUniversalTime() : null;
            var auto = !r.TryGetProperty("auto", out var a) || a.ValueKind != JsonValueKind.False;
            return (auto, auto ? null : Date("pausedUntilUtc"), Date("lastCheckUtc"));
        }
        // Unreadable (torn) fails closed, like the window: no background download until the person chooses again.
        catch (Exception ex) when (ex is IOException or JsonException or InvalidOperationException or UnauthorizedAccessException) { return (false, null, null); }
    }

    private static void WriteUpdateChoice(string path, bool auto, DateTime? lastCheckUtc, DateTime? pausedUntilUtc)
    {
        try
        {
            // Written whole or not at all (temporary file, one rename): the window and the notification-area
            // copy both write this file, and a torn one would read as a choice the person never made.
            using var buffer = new MemoryStream();
            using (var json = new Utf8JsonWriter(buffer))
            {
                json.WriteStartObject();
                json.WriteBoolean("auto", auto);
                if (lastCheckUtc is { } at) json.WriteString("lastCheckUtc", at); else json.WriteNull("lastCheckUtc");
                if (!auto && pausedUntilUtc is { } until) json.WriteString("pausedUntilUtc", until); else json.WriteNull("pausedUntilUtc");
                json.WriteEndObject();
            }
            OwnDataFile.WriteAtomic(path, System.Text.Encoding.UTF8.GetString(buffer.ToArray()));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Set once a downloaded update has been handed to the updater, so closing does not hand it over a second time.</summary>
    private static bool _updateHandedOff;

    /// <summary>
    /// The notification-area copy runs for days or weeks and is never "closed", so an update it downloaded would wait
    /// forever (and a sign-out ends it without running the exit step). When no window is open, nobody is in the
    /// middle of anything: the waiting update is handed to the updater, which installs it once this process has
    /// exited and starts the notification-area copy again. Returns true when the caller should now shut down.
    /// </summary>
    public static bool InstallPendingUpdateAndRestartInBackground()
    {
        try
        {
            if (!AppUpdates.Enabled || _updateHandedOff) return false;
            var manager = AppUpdates.CreateManager();
            if (!manager.IsInstalled || manager.UpdatePendingRestart is not { } pending) return false;
            AppLog.Info($"Auto-update: installing {pending.Version} now (no window open); restarting the notification-area copy");
            manager.WaitExitThenApplyUpdates(pending, silent: true, restart: true, restartArgs: ["--background"]);
            _updateHandedOff = true;
            return true;
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Auto-update in the background skipped: {ex.Message}");
            return false;
        }
    }

    /// <summary>When the app closes: hands a downloaded update to the updater, which installs it once the app has exited.</summary>
    public static void ApplyPendingUpdateOnExit()
    {
        try
        {
            if (!AppUpdates.Enabled || _updateHandedOff) return;
            var manager = AppUpdates.CreateManager();
            if (manager.IsInstalled && manager.UpdatePendingRestart is { } pending)
            {
                // The updater closes every running copy to replace the files. If the notification-area copy was
                // running (started at sign-in), it is started again afterwards, so monitoring does not stop silently.
                var trayRunning = OtherCopyRunning();
                AppLog.Info($"Auto-update: installing {pending.Version} after exit{(trayRunning ? "; restarting the notification-area copy" : "")}");
                manager.WaitExitThenApplyUpdates(pending, silent: true, restart: trayRunning, restartArgs: trayRunning ? ["--background"] : []);
            }
        }
        catch (Exception ex) { AppLog.Warn($"Auto-update on exit skipped: {ex.Message}"); }
    }

    private static bool OtherCopyRunning()
    {
        using var self = System.Diagnostics.Process.GetCurrentProcess();
        var others = System.Diagnostics.Process.GetProcessesByName(self.ProcessName);
        try { return others.Any(p => p.Id != self.Id); }
        finally { foreach (var p in others) p.Dispose(); }
    }
}
