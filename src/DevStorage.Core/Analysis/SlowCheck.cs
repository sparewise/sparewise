using System.Runtime.Versioning;
using DevStorage.Core.Scanning;
using Microsoft.Win32;

namespace DevStorage.Core.Analysis;

/// <summary>One reason a PC may feel slow, with what helps. Most serious first.</summary>
public enum SlowCause { DriveFull, HardDisk, MemoryShort, MemoryGrowing, BrowserMemory, PowerSaving, RestartForUpdates, LongUptime, ManyStartupApps, MemoryTight }

public sealed record SlowFinding(SlowCause Cause, string Text, string Fix);

/// <summary>What was looked at: the system drive, memory, time since restart and startup programs.</summary>
public sealed record SlowInputs(DriveCapacity? SystemDrive, MemoryPressure Memory, TimeSpan Uptime, IReadOnlyList<string> StartupOn, bool RestartPending = false, bool PowerSavingPluggedIn = false, IReadOnlyList<MemoryGrower>? Growing = null, IReadOnlyList<MemoryUser>? BigBrowsers = null, bool SystemOnHardDisk = false);

/// <summary>
/// "Why is my PC slow?" from things any account can read, without guessing:
/// a nearly full system drive, memory that is really short, weeks without a restart,
/// and many programs starting with Windows. Read only. No "booster" tricks: emptying
/// memory, registry cleaning and the like are not offered, because they do not help.
/// </summary>
public static class SlowCheck
{
    public const double DriveFullFraction = 0.90;
    public static readonly TimeSpan LongUptime = TimeSpan.FromDays(7);
    public const int ManyStartupApps = 8;

    public static IReadOnlyList<SlowFinding> Assess(SlowInputs i)
    {
        var found = new List<SlowFinding>();
        if (i.SystemDrive is { TotalBytes: > 0 } d && (d.UsedFraction >= DriveFullFraction || d.Low))
            found.Add(new(SlowCause.DriveFull,
                $"The system drive {d.Name} has only {Bytes(d.FreeBytes)} free ({d.UsedPercentText} full). Windows slows down and updates fail when it has little room.",
                "Free space with Sparewise (plan --free, or Free space in the window)."));
        // An older PC with Windows on a spinning hard disk: the biggest speed-up there is an SSD.
        if (i.SystemOnHardDisk)
            found.Add(new(SlowCause.HardDisk,
                "Windows is on a hard disk (HDD), which is much slower than an SSD at starting Windows and opening programs.",
                "If the PC can take one, an SSD is the biggest speed-up for an older PC; a repair shop can copy Windows across."));
        if (i.Memory == MemoryPressure.Short)
            found.Add(new(SlowCause.MemoryShort,
                "Memory is short, so Windows is moving memory to disk.",
                "Close large programs you are not using (see the memory report), or turn off startup programs you do not need."));
        if (i.Growing is { Count: > 0 } growing)
            found.Add(new(SlowCause.MemoryGrowing,
                string.Join(" ", growing.Select(g => $"{g.Name} grew from {Bytes(g.FromBytes)} to {Bytes(g.NowBytes)} of memory in {(int)Math.Max(1, g.Over.TotalDays)} days.")),
                "Close and reopen it: that gives the memory back."));
        // Only when memory is short or tight: a big browser on a PC with room is not slowing it.
        if (i.Memory != MemoryPressure.Plenty && i.BigBrowsers is { Count: > 0 } browsers)
            found.Add(new(SlowCause.BrowserMemory,
                string.Join(" ", browsers.Select(b => $"{MemoryReport.Browsers[b.Name].Name} uses {Bytes(b.Bytes)} of memory.")),
                "Close tabs you do not need, or turn on the browser's own memory saving: "
                + string.Join(", ", browsers.Select(b => MemoryReport.Browsers[b.Name].Page)) + "."));
        if (i.PowerSavingPluggedIn)
            found.Add(new(SlowCause.PowerSaving,
                "This PC is plugged in but set to save power, which slows it on purpose.",
                $"Choose a balanced plan or turn off battery saver in Windows' Power settings ({PowerPlan.SettingsPage})."));
        if (i.RestartPending)
            found.Add(new(SlowCause.RestartForUpdates,
                "Windows is waiting for a restart to finish installing updates.",
                "Restart (not Shut down) when it suits you."));
        else if (i.Uptime >= LongUptime)
            found.Add(new(SlowCause.LongUptime,
                $"This PC has not restarted in {(int)i.Uptime.TotalDays} days. Shutting down with fast startup on does not count as a restart.",
                "Restart (not Shut down). It also finishes waiting Windows updates."));
        if (i.StartupOn.Count >= ManyStartupApps)
            found.Add(new(SlowCause.ManyStartupApps,
                $"{i.StartupOn.Count} programs start with Windows, which makes signing in slower.",
                "Turn off the ones you do not need right away (startup-off; it can be undone)."));
        if (i.Memory == MemoryPressure.Tight)
            found.Add(new(SlowCause.MemoryTight,
                "Memory is getting tight.",
                "Closing a large program you are not using will help."));
        return found;
    }

    public static async Task<(SlowInputs Inputs, IReadOnlyList<SlowFinding> Findings)> RunAsync(CancellationToken ct = default)
    {
        var inputs = await ReadInputsAsync(ct);
        return (inputs, Assess(inputs));
    }

    public static async Task<SlowInputs> ReadInputsAsync(CancellationToken ct = default)
    {
        var system = Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.System)) ?? @"C:\";
        var drive = new DriveCapacityReader().ForPath(system);
        var memory = MemoryReport.Assess(MemoryReport.ReadState());
        IReadOnlyList<string> startup = [];
        try
        {
            startup = (await StartupApps.ReadAsync(ct)).Where(a => a.State == StartupState.On).Select(a => a.Name).ToList();
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or InvalidOperationException) { }
        var inputs = new SlowInputs(drive, memory, TimeSpan.FromMilliseconds(Environment.TickCount64), startup,
            OperatingSystem.IsWindows() && RestartPending(),
            PowerPlan.Read() is { } power && PowerPlan.SlowsPluggedIn(power),
            MemoryHistory.Growers(MemoryHistory.Load()),
            MemoryReport.Group(MemoryHistory.ReadProcesses(), new HashSet<string>(), top: 50)
                .Where(u => MemoryReport.Browsers.ContainsKey(u.Name) && u.Bytes >= MemoryReport.BigBrowserBytes).ToList());
        return inputs;
    }

    private static string Bytes(long b) => (b / (double)(1L << 30)).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " GB";

    /// <summary>Windows Update's and the servicing stack's own "restart required" marks; both readable without admin.</summary>
    [SupportedOSPlatform("windows")]
    public static bool RestartPending()
    {
        string[] keys =
        [
            @"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired",
            @"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending"
        ];
        foreach (var k in keys)
        {
            try { using var key = Registry.LocalMachine.OpenSubKey(k); if (key is not null) return true; }
            catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException) { }
        }
        return false;
    }
}
