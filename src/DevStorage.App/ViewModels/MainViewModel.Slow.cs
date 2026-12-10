using System.IO;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevStorage.Core.Diagnostics;
using DevStorage.Core.Analysis;

namespace DevStorage.App.ViewModels;

/// <summary>
/// "Why this PC may feel slow" on Home: a nearly full drive, memory that is really short, a restart Windows is
/// waiting for, weeks without one, many startup programs. Read-only; shown only when something was found.
/// No booster tricks: emptying memory or the registry does not make a PC faster, so it is never offered.
/// </summary>
public sealed partial class MainViewModel
{
    [ObservableProperty] private string _slowText = "";
    [ObservableProperty] private bool _hasSlow;

    /// <summary>What the check reads; this PC's by default. Replaceable for tests.</summary>
    public Func<Task<SlowInputs>> ReadSlowInputs { get; init; } = async () =>
        (await SlowCheck.ReadInputsAsync()) with { SystemOnHardDisk = await Task.Run(SystemDriveIsHardDisk) };

    /// <summary>Whether the Windows drive sits on a spinning hard disk (MediaType 3), from Windows' storage service.</summary>
    public static bool SystemDriveIsHardDisk()
    {
        var letter = (Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.System)) ?? "C").TrimEnd(':', '\\')[..1];
        try
        {
            using var parts = new System.Management.ManagementObjectSearcher(@"root\Microsoft\Windows\Storage",
                $"SELECT DiskNumber FROM MSFT_Partition WHERE DriveLetter = '{letter}'");
            foreach (System.Management.ManagementObject part in parts.Get())
                using (part)
                {
                    var number = Convert.ToUInt32(part["DiskNumber"] ?? 0u);
                    using var disks = new System.Management.ManagementObjectSearcher(@"root\Microsoft\Windows\Storage",
                        $"SELECT MediaType FROM MSFT_PhysicalDisk WHERE DeviceId = '{number}'");
                    foreach (System.Management.ManagementObject disk in disks.Get())
                        using (disk) return Convert.ToInt32(disk["MediaType"] ?? 0) == 3;
                }
        }
        catch (Exception ex) when (ex is System.Management.ManagementException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException) { }
        return false;
    }

    public async Task LoadSlowAsync()
    {
        SlowInputs inputs;
        try { inputs = await ReadSlowInputs(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException) { return; }
        SlowText = string.Join("\n", SlowCheck.Assess(inputs).Select(f => Describe(f, inputs)));
        HasSlow = SlowText.Length > 0;
    }

    private static string Describe(SlowFinding f, SlowInputs i) => f.Cause switch
    {
        SlowCause.DriveFull => Localizer.F("The system drive has only {0} free. Windows slows down and updates fail when it has little room: see Free space now.", LocationRowViewModel.FormatSize(i.SystemDrive?.FreeBytes ?? 0)),
        SlowCause.HardDisk => Localizer.T("Windows is on a hard disk (HDD), much slower than an SSD. If the PC can take one, an SSD is the biggest speed-up for an older PC."),
        SlowCause.MemoryShort => Localizer.T("Memory is short, so Windows is moving memory to disk. Close large programs you are not using."),
        SlowCause.MemoryGrowing => string.Join(" ", (i.Growing ?? []).Select(Grew)),
        SlowCause.BrowserMemory => string.Join(" ", (i.BigBrowsers ?? []).Select(Browser)),
        SlowCause.PowerSaving => Localizer.T("This PC is plugged in but set to save power, which slows it on purpose. Choose Balanced or turn off battery saver in Windows' Power settings."),
        SlowCause.RestartForUpdates => Localizer.T("Windows is waiting for a restart to finish installing updates. Restart (not Shut down) when it suits you."),
        SlowCause.LongUptime => Localizer.N((int)i.Uptime.TotalDays, "This PC has not restarted in {0} day. Restart (not Shut down): shutting down does not fully restart Windows.", "This PC has not restarted in {0} days. Restart (not Shut down): shutting down does not fully restart Windows."),
        SlowCause.ManyStartupApps => Localizer.N(i.StartupOn.Count, "{0} program starts with Windows. Turn it off with the button below if you do not need it.", "{0} programs start with Windows. Turn off the ones you do not need with the button below."),
        _ => Localizer.T("Memory is getting tight. Closing a large program you are not using will help.")
    };

    [ObservableProperty] private string _startupTimingText = "";
    [ObservableProperty] private bool _isMeasuringStartup;

    /// <summary>
    /// Windows' own record of how long starts took and what slowed them. The log needs an administrator,
    /// so Windows asks once; declined, nothing changes. Only programs can be turned off here; drivers,
    /// services and devices are named so the person knows, never switched.
    /// </summary>
    [RelayCommand]
    private async Task MeasureStartupAsync()
    {
        IsMeasuringStartup = true;
        StartupTimingText = Localizer.T("Waiting for administrator permission...");
        var file = Path.Combine(Path.GetTempPath(), "sparewise-boot-" + Guid.NewGuid().ToString("N") + ".xml");
        try
        {
            var ran = await RunElevated("cmd.exe", StartupTimes.ExportCommand(file));
            if (ran is null) { StartupTimingText = Localizer.T("Administrator permission was not given, so startup time was not measured."); return; }
            if (ran != true || !File.Exists(file)) { StartupTimingText = Localizer.T("Windows' startup times could not be read."); return; }
            var timing = StartupTimes.Parse(await File.ReadAllTextAsync(file));
            StartupTimingText = DescribeTiming(timing);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Error("Startup times", ex);
            StartupTimingText = Localizer.T("Windows' startup times could not be read.");
        }
        finally
        {
            try { File.Delete(file); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            IsMeasuringStartup = false;
        }
    }

    private static string Seconds(long ms) => (ms / 1000.0).ToString("0.0", CultureInfo.CurrentCulture);

    public static string DescribeTiming(StartupTiming t)
    {
        if (t.LastBootMs is null && t.Slowest.Count == 0)
            return Localizer.T("Windows has not recorded how long startup takes on this PC.");
        var lines = new List<string>();
        if (t.LastBootMs is { } boot)
            lines.Add(t.AfterSignInMs is { } after
                ? Localizer.F("The last start took {0} seconds, {1} of them after signing in.", Seconds(boot), Seconds(after))
                : Localizer.F("The last start took {0} seconds.", Seconds(boot)));
        if (t.Slowest.Count > 0)
            lines.Add(Localizer.F("Windows recorded these as slowing startup: {0}.",
                string.Join(", ", t.Slowest.Select(s => $"{s.Name} (+{Seconds(s.DelayMs)} s)"))));
        return string.Join("\n", lines);
    }

    private static string Browser(MemoryUser b)
    {
        var (name, page) = MemoryReport.Browsers[b.Name];
        return Localizer.F("{0} uses {1} of memory. Close tabs you do not need, or turn on its own memory saving at {2}.", name, LocationRowViewModel.FormatSize(b.Bytes), page);
    }

    private static string Grew(MemoryGrower g)
    {
        var days = (int)Math.Max(1, g.Over.TotalDays);
        return Localizer.N(days, "{1} grew from {2} to {3} of memory in {0} day. Close and reopen it to get that back.", "{1} grew from {2} to {3} of memory in {0} days. Close and reopen it to get that back.", g.Name, LocationRowViewModel.FormatSize(g.FromBytes), LocationRowViewModel.FormatSize(g.NowBytes));
    }
}
