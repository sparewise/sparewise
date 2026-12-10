using System.Collections.ObjectModel;
using System.Management;
using CommunityToolkit.Mvvm.ComponentModel;
using DevStorage.Core.Analysis;
using DevStorage.Core.Diagnostics;

namespace DevStorage.App.ViewModels;

/// <summary>One disk's line in Windows extras.</summary>
public sealed record DiskRowViewModel(string Name, string Detail, string Health, bool NeedsAttention)
{
    /// <summary>What a screen reader says for this row.</summary>
    public override string ToString() => Name + ", " + Health;
}

/// <summary>
/// Disk health, read with Windows extras. Read only, and only what Windows
/// gives without admin rights: its own health verdict, the kind and the size.
/// </summary>
public sealed partial class MainViewModel
{
    public ObservableCollection<DiskRowViewModel> DiskRows { get; } = [];

    [ObservableProperty] private bool _hasDiskAttention;

    /// <summary>Where the disks come from; replaceable for tests.</summary>
    public Func<IReadOnlyList<DiskInfo>> ReadDisks { get; init; } = ReadDisksFromWindows;

    private void RefreshDisks()
    {
        DiskRows.Clear();
        foreach (var d in ReadDisks())
        {
            var health = d.Health switch
            {
                DiskHealthState.Healthy => Localizer.T("Healthy"),
                DiskHealthState.Warning => Localizer.T("Warning: back up your files soon"),
                DiskHealthState.Unhealthy => Localizer.T("Unhealthy: back up your files now"),
                _ => Localizer.T("Health not reported")
            };
            var parts = new List<string> { d.Kind, LocationRowViewModel.FormatSize(d.SizeBytes) };
            if (d.Nvme is { } n)
            {
                parts.Add(Localizer.F("{0} °C", n.TemperatureC));
                parts.Add(Localizer.F("{0}% of its rated life used", n.PercentageUsed));
                parts.Add(Localizer.F("{0:N0} hours powered on", n.PowerOnHours));
                if (n.MediaErrors > 0) parts.Add(Localizer.F("{0:N0} unrecoverable errors", n.MediaErrors));
            }
            var detail = string.Join(" · ", parts.Where(s => s.Length > 0));
            // The drive's own report can see wear Windows has not flagged yet.
            var ownWarning = d.Nvme?.NeedsAttention == true && d.Health == DiskHealthState.Healthy;
            if (ownWarning) health = Localizer.T("Its own report shows wear or errors: back up your files soon");
            DiskRows.Add(new DiskRowViewModel(d.Name, detail, health,
                ownWarning || d.Health is DiskHealthState.Warning or DiskHealthState.Unhealthy));
        }
        HasDiskAttention = DiskRows.Any(r => r.NeedsAttention);
    }

    public static IReadOnlyList<DiskInfo> ReadDisksFromWindows()
    {
        var disks = new List<DiskInfo>();
        try
        {
            using var searcher = new ManagementObjectSearcher(@"root\Microsoft\Windows\Storage",
                "SELECT DeviceId, FriendlyName, MediaType, BusType, HealthStatus, Size FROM MSFT_PhysicalDisk");
            foreach (ManagementObject disk in searcher.Get())
            {
                using (disk)
                {
                    disks.Add(new DiskInfo(
                        disk["FriendlyName"]?.ToString() ?? "",
                        DiskHealth.Kind(Convert.ToInt32(disk["MediaType"] ?? 0), Convert.ToInt32(disk["BusType"] ?? 0)),
                        Convert.ToInt64(disk["Size"] ?? 0L),
                        DiskHealth.Health(Convert.ToInt32(disk["HealthStatus"] ?? 5)))
                    {
                        // The drive's own report (NVMe), read without administrator rights.
                        Nvme = int.TryParse(disk["DeviceId"]?.ToString(), out var number) ? NvmeHealthLog.Read(number) : null
                    });
                }
            }
        }
        catch (Exception ex) when (ex is ManagementException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            AppLog.Error("Reading disk health failed", ex);
        }
        return disks;
    }
}
