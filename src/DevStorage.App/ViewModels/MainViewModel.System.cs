using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevStorage.Core.Analysis;
using DevStorage.Core.Diagnostics;

namespace DevStorage.App.ViewModels;

/// <summary>One Windows item in the list, with its route as a button.</summary>
public sealed record SystemRowViewModel(SystemItem Item, string Size)
{
    /// <summary>What a screen reader says for this row.</summary>
    public override string ToString() => Item.Name + ", " + Size;

    public string Name => Localizer.T(Item.Name);
    public string Explanation => Localizer.T(Item.Explanation) + (Item.SizeNote is null ? "" : $" ({Localizer.T(Item.SizeNote)})") +
        (Extra.Length > 0 ? "\n" + Extra : "");

    /// <summary>A line about this row's contents, already in the person's language (the Recycle Bin's biggest items).</summary>
    public string Extra { get; init; } = "";
    public string ActionLabel => Item.RouteKind switch
    {
        SystemRouteKind.AdminCommand when Item.Id == "hibernation" => Localizer.T("Turn off hibernation..."),
        _ when MainViewModel.DiskCleanupRows.Contains(Item.Id) => Localizer.T("Clean up with Disk Cleanup..."),
        SystemRouteKind.AdminCommand => Localizer.T("Copy command"),
        SystemRouteKind.Open => Localizer.T(Item.RouteLabel),
        _ => ""
    };
    public bool HasAction => Item.RouteKind != SystemRouteKind.InformationOnly;
    public string AccessibleName => $"{Name}, {Size}. {Explanation}";
}

/// <summary>
/// Large Windows items (hibernation file, previous Windows, update downloads,
/// Recycle Bin) with Windows' own way to reduce each. This tool never removes
/// them itself: those belong to Windows.
/// </summary>
public sealed partial class MainViewModel
{
    /// <summary>The biggest items in the person's own Recycle Bin; replaceable for tests.</summary>
    public Func<IReadOnlyList<RecycledItem>> ReadRecycleBin { get; init; } = () => RecycleBinContents.Biggest();

    /// <summary>"Biggest inside: holiday.mp4 (2.1 GB), ..." so the person can decide before emptying it.</summary>
    private string RecycleBinLine()
    {
        var items = ReadRecycleBin();
        return items.Count == 0 ? "" : Localizer.F("Biggest inside: {0}",
            string.Join(", ", items.Select(r => $"{Path.GetFileName(r.OriginalPath)} ({LocationRowViewModel.FormatSize(r.Bytes)})")));
    }

    public ObservableCollection<SystemRowViewModel> SystemRows { get; } = [];

    [ObservableProperty] private bool _isCheckingSystem;
    [ObservableProperty] private string _systemStatus = Localizer.T("Choose Check to find large Windows items, like the hibernation file and old updates, with Windows' own way to remove each. Nothing is changed.");

    /// <summary>Where the list comes from; replaceable for tests.</summary>
    public Func<CancellationToken, Task<IReadOnlyList<SystemItem>>> ReadSystemItems { get; init; } = WindowsSystemItems.ReadAsync;

    /// <summary>Crashes and failed updates (30 days) and each laptop battery's wear, from Windows' own records. Replaceable for tests.</summary>
    public Func<IReadOnlyList<SystemRowViewModel>>? HealthRowsSource { get; init; }

    private IReadOnlyList<SystemRowViewModel> HealthRows()
    {
        if (HealthRowsSource is not null) return HealthRowsSource();
        if (!AutoLoadSections) return [];   // tests never read this PC's logs
        var rows = new List<SystemRowViewModel>();
        var groups = StabilityTimeline.Summarize(StabilityTimeline.Read(30));
        var crashes = groups.Where(g => g.Kind is StabilityKind.SystemCrash or StabilityKind.UnexpectedShutdown).Sum(g => g.Count);
        var programs = groups.Where(g => g.Kind is StabilityKind.AppCrash or StabilityKind.AppHang).Sum(g => g.Count);
        var updates = groups.Where(g => g.Kind == StabilityKind.UpdateFailed).Sum(g => g.Count);
        var top = groups.Where(g => g.Kind is StabilityKind.AppCrash or StabilityKind.AppHang).OrderByDescending(g => g.Count).FirstOrDefault();
        var problems = new SystemItem("pc-stability", StabilityTimeline.ItemName, null,
            StabilityTimeline.ItemExplanation,
            StabilityTimeline.ItemRouteLabel, "perfmon.exe", SystemRouteKind.Open, RouteArguments: "/rel", CountsAsFreeable: false);
        rows.Add(new SystemRowViewModel(problems, (crashes + programs + updates).ToString("N0"))
        {
            Extra = Localizer.F("Windows stopped or lost power: {0}. Programs crashed or froze: {1}. Updates failed: {2}.", crashes, programs, updates) +
                    (top is null ? "" : " " + Localizer.F("Most often: {0} ({1} times).", top.Subject, top.Count))
        });

        foreach (var b in BatteryHealth.Read())
        {
            if (b.HealthPercent is not { } h) continue;
            var battery = new SystemItem("battery-" + b.Name, BatteryHealth.ItemName, null,
                BatteryHealth.ItemExplanation,
                BatteryHealth.ItemRouteLabel, "ms-settings:batterysaver", SystemRouteKind.Open, CountsAsFreeable: false);
            rows.Add(new SystemRowViewModel(battery, Localizer.F("{0}% of new", h))
            {
                Extra = (h < BatteryHealth.WornBelowPercent ? Localizer.T("It is worn: a new battery is the fix, not a setting or a cleaner.") : Localizer.T("It is in good shape.")) +
                        (b.CycleCount is { } c ? " " + Localizer.F("Charged {0} times.", c) : "")
            });
        }
        return rows;
    }

    private bool CanCheckSystem() => !IsCheckingSystem;
    partial void OnIsCheckingSystemChanged(bool value) => CheckSystemCommand.NotifyCanExecuteChanged();

    [RelayCommand(CanExecute = nameof(CanCheckSystem))]
    private async Task CheckSystemAsync()
    {
        IsCheckingSystem = true;
        SystemStatus = Localizer.T("Checking Windows items...");
        try
        {
            // The other checks fill their own cards and do not depend on each other: started together, the page
            // shows its main list as soon as that is read (one after another this took over 10 seconds).
            var health = Task.Run(HealthRows);
            var others = Task.WhenAll(CheckOneDriveAsync(), CheckPhoneBackupsAsync(), FindJunkAsync(), FindExtensionsAsync());
            var items = await ReadSystemItems(CancellationToken.None);
            RefreshDisks();
            SystemRows.Clear();
            foreach (var i in items)
                SystemRows.Add(new SystemRowViewModel(i, i.SizeBytes is { } b ? LocationRowViewModel.FormatSize(b) : Localizer.T("size needs admin"))
                {
                    Extra = i.Id == "recycle-bin" ? RecycleBinLine() : ""
                });

            foreach (var row in await health) SystemRows.Add(row);
            await others;

            var total = items.Where(i => i.RouteKind != SystemRouteKind.InformationOnly && i.CountsAsFreeable).Sum(i => i.SizeBytes ?? 0);
            SystemStatus = items.Count == 0
                ? Localizer.T("No large Windows items found. Nothing was changed.")
                : Localizer.F("Up to {0} could be freed with Windows' own tools. Nothing was changed.", LocationRowViewModel.FormatSize(total));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Error("Checking Windows items failed", ex);
            SystemStatus = Localizer.F("Windows items could not be checked: {0}", ex.Message);
        }
        finally
        {
            IsCheckingSystem = false;
        }
    }

    /// <summary>
    /// Runs a program with Windows' own administrator prompt; null when the person declined the
    /// prompt, else whether it succeeded. Replaceable for tests, so a test never changes Windows.
    /// </summary>
    public Func<string, string, Task<bool?>> RunElevated { get; init; } = RunElevatedAsync;

    private static async Task<bool?> RunElevatedAsync(string program, string arguments)
    {
        try
        {
            using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(program, arguments)
            {
                UseShellExecute = true, Verb = "runas", WindowStyle = System.Diagnostics.ProcessWindowStyle.Hidden
            });
            if (process is null) return false;
            await process.WaitForExitAsync();
            return process.ExitCode == 0;
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            return null;   // the person said no to the administrator prompt
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>
    /// The hibernation file, often as large as the memory, with one administrator prompt: Windows'
    /// own powercfg /hibernate off, exactly that and nothing else. Hibernate and Fast Startup stop;
    /// powercfg /hibernate on brings both back, which the confirmation says.
    /// </summary>
    private async Task TurnOffHibernationAsync()
    {
        var row = SystemRows.FirstOrDefault(r => r.Item.Id == "hibernation");
        if (!_confirmation.Confirm(Localizer.T("Turn off hibernation"),
                Localizer.F("Turn off hibernation and free {0}?", row?.Size ?? "") + "\n\n" +
                Localizer.T("Hibernate and Fast Startup stop: the PC starts from off a little slower, and sleep still works. Windows asks for administrator permission next. To turn it back on later, run powercfg /hibernate on in Terminal (Admin).")))
            return;

        var result = await RunElevated("powercfg.exe", "/hibernate off");
        AppLog.Info($"Hibernation off: {(result is null ? "declined" : result.Value ? "done" : "failed")}");
        if (result == true) await CheckSystemAsync();
        SystemStatus = result switch
        {
            true => Localizer.T("Hibernation is off and its file is gone. Sleep still works."),
            null => Localizer.T("Nothing was changed: the administrator prompt was declined."),
            _ => Localizer.T("Hibernation could not be turned off. Run powercfg /hibernate off in Terminal (Admin) instead.")
        };
    }

    /// <summary>Rows whose leftovers Windows' Disk Cleanup removes in RunDiskCleanupAsync.</summary>
    public static readonly HashSet<string> DiskCleanupRows = ["windows-update-downloads", "delivery-optimization", "thumbnail-cache", "system-error-reports"];

    /// <summary>
    /// Windows' own Disk Cleanup for system leftovers (WindowsDiskCleanup), behind one administrator
    /// prompt. What came back is measured: free space on the Windows drive before and after.
    /// </summary>
    private async Task RunDiskCleanupAsync()
    {
        if (!_confirmation.Confirm(Localizer.T("Clean up with Disk Cleanup"),
                Localizer.T("Let Windows' own Disk Cleanup remove old Windows Update files, delivery optimization files, error reports, setup logs, temporary system files and the thumbnail cache?") + "\n\n" +
                Localizer.T("Your files, the Recycle Bin, the previous Windows installation and anything Windows needs to go back or reset are never included. Windows asks for administrator permission next; cleaning can take a few minutes.")))
            return;

        var before = ReadSystemDrive()?.FreeBytes;
        SystemStatus = Localizer.T("Disk Cleanup is running. This can take a few minutes...");
        var result = await RunElevated("cmd.exe", DevStorage.Core.Cleanup.WindowsDiskCleanup.Command());
        AppLog.Info($"Disk Cleanup: {(result is null ? "declined" : result.Value ? "done" : "failed")}");
        if (result is null)
        {
            SystemStatus = Localizer.T("Nothing was changed: the administrator prompt was declined.");
            return;
        }
        await CheckSystemAsync();
        var freed = before is { } b && ReadSystemDrive()?.FreeBytes is { } a ? a - b : 0;
        SystemStatus = freed > 0
            ? Localizer.F("Disk Cleanup freed {0}.", LocationRowViewModel.FormatSize(freed))
            : Localizer.T("Disk Cleanup finished; there was nothing more it could free.");
    }

    /// <summary>Opens Windows' page or program for the item, or copies an admin command.</summary>
    [RelayCommand]
    private void RunSystemRoute(SystemRowViewModel? row)
    {
        if (row is null) return;
        switch (row.Item.RouteKind)
        {
            case SystemRouteKind.AdminCommand when row.Item.Id == "hibernation":
                TurnOffHibernationAsync().Forget("Turn off hibernation");
                break;
            case var _ when DiskCleanupRows.Contains(row.Item.Id):
                RunDiskCleanupAsync().Forget("Disk Cleanup");
                break;
            case SystemRouteKind.AdminCommand:
                _clipboard.SetText(row.Item.Route);
                SystemStatus = Localizer.F("Copied: {0}. Paste it into Terminal (Admin) to run it yourself.", row.Item.Route);
                break;
            case SystemRouteKind.Open:
                if (!StartProgram(row.Item.Route, row.Item.RouteArguments))
                    SystemStatus = Localizer.F("Could not open {0}.", Localizer.T(row.Item.RouteLabel));
                break;
        }
    }
}

/// <summary>
/// OneDrive files that are safely in the cloud but also take space here
/// (OneDriveSpace). Shown on the Windows extras page; the change is OneDrive's
/// own "Free up space", asked first, and nothing is deleted.
/// </summary>
public sealed partial class MainViewModel
{
    /// <summary>The OneDrive folders to look in; none in tests unless set.</summary>
    public Func<IReadOnlyList<string>> OneDriveRoots { get; init; } = OneDriveSpace.Roots;

    /// <summary>Reads one OneDrive folder; faked in tests, where no real cloud files exist.</summary>
    public Func<string, OneDriveReport> AnalyseOneDrive { get; init; } = root => OneDriveSpace.Analyse(root, DateTime.UtcNow);

    /// <summary>Hands files to OneDrive to keep in the cloud only; faked in tests.</summary>
    public Func<IReadOnlyList<CloudFile>, (int Done, IReadOnlyList<string> Failed)> FreeOneDriveFiles { get; init; } =
        files => OneDriveSpace.MakeOnlineOnly(files);

    private List<CloudFile> _oneDriveCanFree = [];

    [ObservableProperty] private bool _hasOneDrive;
    [ObservableProperty] private string _oneDriveStatus = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(FreeOneDriveSpaceCommand))]
    private bool _canFreeOneDrive;

    /// <summary>Below this, turning on Files On-Demand would not free enough space to be worth the advice.</summary>
    private const long OneDriveAdviceMinimumBytes = 100L << 20;

    private async Task CheckOneDriveAsync()
    {
        var roots = OneDriveRoots();
        HasOneDrive = roots.Count > 0;
        if (!HasOneDrive) { CanFreeOneDrive = false; return; }

        var reports = await Task.Run(() => roots.Select(AnalyseOneDrive).ToList());
        _oneDriveCanFree = reports.SelectMany(r => r.CanFree).ToList();
        CanFreeOneDrive = _oneDriveCanFree.Count > 0;

        var downloaded = LocationRowViewModel.FormatSize(reports.Sum(r => r.DownloadedBytes));
        var downloadedBytes = reports.Sum(r => r.DownloadedBytes);
        // A OneDrive holding almost nothing is not worth a section, nor advice to change its settings.
        if (downloadedBytes < OneDriveAdviceMinimumBytes && !CanFreeOneDrive) { HasOneDrive = false; return; }
        OneDriveStatus = reports.All(r => !r.FilesOnDemand)
            ? Localizer.F("OneDrive keeps all {0} of your files on this PC because Files On-Demand is off. Turn it on in OneDrive settings (Sync and back up > Advanced settings) to keep files in the cloud only.", downloaded)
            : CanFreeOneDrive
                ? Localizer.F("{0} of OneDrive files you have not changed in a month are also in the cloud. They can stay in the cloud only and open with a click when you need them.",
                    LocationRowViewModel.FormatSize(_oneDriveCanFree.Sum(f => f.Bytes)))
                : Localizer.F("Nothing to free in OneDrive: {0} is already kept in the cloud only.",
                    LocationRowViewModel.FormatSize(reports.Sum(r => r.OnlineOnlyBytes)));
    }

    [RelayCommand(CanExecute = nameof(CanFreeOneDrive))]
    private void FreeOneDriveSpace()
    {
        var files = _oneDriveCanFree;
        var size = LocationRowViewModel.FormatSize(files.Sum(f => f.Bytes));
        if (!_confirmation.Confirm(Localizer.T("Free up OneDrive space"),
                Localizer.N(files.Count,
                    "{0} file, about {1}, will be kept in OneDrive only.",
                    "{0} files, about {1}, will be kept in OneDrive only.", size) + "\n\n" +
                Localizer.T("Nothing is deleted. They stay in File Explorer and download again when you open them, so you need the internet to open them later. OneDrive frees each one only after it is fully uploaded. Files you set to \"Always keep on this device\" are not touched.")))
            return;

        var (done, failed) = FreeOneDriveFiles(files);
        CanFreeOneDrive = false;
        OneDriveStatus = Localizer.N(done,
                "Handed {0} file to OneDrive to keep in the cloud only. The space comes back as OneDrive finishes, usually within minutes.",
                "Handed {0} files to OneDrive to keep in the cloud only. The space comes back as OneDrive finishes, usually within minutes.")
            + (failed.Count > 0 ? " " + Localizer.F("{0} were left as they are because they changed or are kept on this device.", failed.Count) : "");
        AppLog.Info($"OneDrive: {done} files set online-only, {failed.Count} left");
    }
}

/// <summary>
/// iPhone and iPad backups kept by iTunes or Apple Devices (PhoneBackups), on the
/// Windows extras page. Shown with device and date; removed only in Apple's own
/// screens, because a backup can be the only copy of an old phone.
/// </summary>
public sealed partial class MainViewModel
{
    /// <summary>Where to look for phone backups; generated folders in tests.</summary>
    public Func<IReadOnlyList<string>> PhoneBackupRoots { get; init; } = PhoneBackups.DefaultRoots;

    public ObservableCollection<LeftoverRowViewModel> PhoneBackupRows { get; } = [];
    [ObservableProperty] private bool _hasPhoneBackups;
    [ObservableProperty] private string _phoneBackupsStatus = "";

    private async Task CheckPhoneBackupsAsync()
    {
        var found = await Task.Run(() => PhoneBackups.Find(PhoneBackupRoots()));
        PhoneBackupRows.Clear();
        foreach (var b in found)
            PhoneBackupRows.Add(new LeftoverRowViewModel(b.Folder,
                b.DeviceName ?? Localizer.T("iPhone or iPad"),
                LocationRowViewModel.FormatSize(b.Bytes),
                b.LastBackupUtc is { } last
                    ? Localizer.F("last backed up {0}", last.ToLocalTime().ToString("d", System.Globalization.CultureInfo.CurrentCulture))
                    : Localizer.T("date not known"),
                b.Bytes));
        HasPhoneBackups = found.Count > 0;
        PhoneBackupsStatus = found.Count == 0 ? "" : Localizer.N(found.Count,
            "{0} phone backup uses {1}. It may be the only copy of an old phone. If you no longer need it, remove it in iTunes (Edit > Preferences > Devices) or the Apple Devices app (Manage backups).",
            "{0} phone backups use {1}. Each may be the only copy of an old phone. Remove the ones you no longer need in iTunes (Edit > Preferences > Devices) or the Apple Devices app (Manage backups).",
            LocationRowViewModel.FormatSize(found.Sum(b => b.Bytes)));
    }
}
