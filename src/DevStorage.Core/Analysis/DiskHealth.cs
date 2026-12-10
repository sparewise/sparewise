namespace DevStorage.Core.Analysis;

public enum DiskHealthState { Healthy, Warning, Unhealthy, Unknown }

/// <summary>One physical disk as Windows' storage service reports it.</summary>
public sealed record DiskInfo(string Name, string Kind, long SizeBytes, DiskHealthState Health)
{
    /// <summary>The drive's own health report, for NVMe drives that answer; null otherwise.</summary>
    public NvmeHealthLog? Nvme { get; init; }
}

/// <summary>
/// Disk health in Windows' own words (the same status Settings > Storage > Disks
/// shows), read without admin rights. Wear, temperature and error counts need
/// admin rights, so they are not claimed here.
///
/// The numbers are MSFT_PhysicalDisk's documented codes:
/// HealthStatus 0 healthy, 1 warning, 2 unhealthy, 5 unknown;
/// MediaType 3 HDD, 4 SSD, 5 SCM; BusType 17 NVMe, 11 SATA, 7 USB.
/// </summary>
public static class DiskHealth
{
    public static DiskHealthState Health(int code) => code switch
    {
        0 => DiskHealthState.Healthy,
        1 => DiskHealthState.Warning,
        2 => DiskHealthState.Unhealthy,
        _ => DiskHealthState.Unknown
    };

    public static string Kind(int mediaType, int busType)
    {
        var media = mediaType switch { 3 => "HDD", 4 => "SSD", 5 => "SCM", _ => "" };
        var bus = busType switch { 17 => "NVMe", 11 => "SATA", 7 => "USB", 8 => "RAID", 10 => "SAS", _ => "" };
        return (media, bus) switch
        {
            ("SSD", "NVMe") => "NVMe SSD",
            ("", "") => "",
            (_, "") => media,
            ("", _) => bus,
            _ => $"{bus} {media}"
        };
    }
}
