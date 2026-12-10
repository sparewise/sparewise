using System.Net.NetworkInformation;
using System.Runtime.InteropServices;

namespace DevStorage.Core.Analysis;

/// <summary>One reading of the PC right now. Percentages 0-100; rates in bytes per second.</summary>
public sealed record LiveSample(double CpuPercent, double MemoryPercent, long MemoryUsedBytes, long MemoryTotalBytes,
    long DriveFreeBytes, long DriveTotalBytes, double DownBytesPerSecond, double UpBytesPerSecond,
    double DiskReadBytesPerSecond = 0, double DiskWriteBytesPerSecond = 0);

/// <summary>
/// The live status view: processor, memory, free space, disk activity and network, read from Windows' own
/// counters (GetSystemTimes, GlobalMemoryStatusEx, the drive, its LogicalDisk performance counters, the network
/// adapters). Read-only: it never ends a program, empties memory or changes anything. Each reading is compared
/// with the one before it, so the first one has no processor, disk or network rate yet.
/// </summary>
public sealed class LiveStats
{
    private ulong _idle, _kernel, _user;
    private Dictionary<string, (long Down, long Up)> _nics = [];
    private DateTime _at;
    private bool _primed;
    private readonly string _driveRoot;
    private System.Diagnostics.PerformanceCounter? _diskRead, _diskWrite;
    private bool _diskCountersTried;

    public LiveStats(string? driveRoot = null) =>
        _driveRoot = driveRoot ?? Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows)) ?? "C:\\";

    public LiveSample Sample()
    {
        var now = DateTime.UtcNow;
        double cpu = 0;
        if (OperatingSystem.IsWindows() && GetSystemTimes(out var idleFt, out var kernelFt, out var userFt))
        {
            ulong idle = idleFt.Value, kernel = kernelFt.Value, user = userFt.Value;
            if (_primed)
            {
                var total = (kernel - _kernel) + (user - _user);   // kernel time includes idle time
                var busy = total - (idle - _idle);
                cpu = total == 0 ? 0 : Math.Clamp(100.0 * busy / total, 0, 100);
            }
            (_idle, _kernel, _user) = (idle, kernel, user);
        }

        var mem = MemoryReport.ReadState();
        var memUsed = mem.TotalBytes - mem.AvailableBytes;

        long free = 0, size = 0;
        try { var d = new DriveInfo(_driveRoot); if (d.IsReady) (free, size) = (d.AvailableFreeSpace, d.TotalSize); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { }

        // Per adapter: one that just came up (a VPN, Wi-Fi reconnecting) brings its lifetime total, which is not traffic now.
        var nics = NetworkBytes();
        double downRate = 0, upRate = 0;
        if (_primed)
        {
            var seconds = Math.Max(0.001, (now - _at).TotalSeconds);
            long down = 0, up = 0;
            foreach (var (id, n) in nics)
                if (_nics.TryGetValue(id, out var before))
                {
                    down += Math.Max(0, n.Down - before.Down);
                    up += Math.Max(0, n.Up - before.Up);
                }
            downRate = down / seconds;
            upRate = up / seconds;
        }
        var (diskRead, diskWrite) = DiskRates();
        (_nics, _at, _primed) = (nics, now, true);

        return new LiveSample(cpu, mem.TotalBytes == 0 ? 0 : 100.0 * memUsed / mem.TotalBytes, memUsed, mem.TotalBytes,
            free, size, downRate, upRate, diskRead, diskWrite);
    }

    /// <summary>
    /// Bytes read from and written to the system drive per second, from Windows' LogicalDisk counters (what Task
    /// Manager's Disk graph shows; no administrator rights). The counters are rates over the gap since the last
    /// reading, so the first reading is 0. Unavailable counters (a damaged counter registry) read as 0, never as an error.
    /// </summary>
    private (double Read, double Write) DiskRates()
    {
        if (!OperatingSystem.IsWindows()) return (0, 0);
        try
        {
            if (!_diskCountersTried)
            {
                _diskCountersTried = true;
                var instance = _driveRoot.TrimEnd('\\');   // "C:"
                _diskRead = new System.Diagnostics.PerformanceCounter("LogicalDisk", "Disk Read Bytes/sec", instance, readOnly: true);
                _diskWrite = new System.Diagnostics.PerformanceCounter("LogicalDisk", "Disk Write Bytes/sec", instance, readOnly: true);
                _diskRead.NextValue();    // the first call only primes a rate counter
                _diskWrite.NextValue();
                return (0, 0);
            }
            return _diskRead is null || _diskWrite is null ? (0, 0) : (Math.Max(0, _diskRead.NextValue()), Math.Max(0, _diskWrite.NextValue()));
        }
        catch (Exception ex) when (ex is InvalidOperationException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or PlatformNotSupportedException)
        {
            _diskRead = _diskWrite = null;
            return (0, 0);
        }
    }

    private static Dictionary<string, (long Down, long Up)> NetworkBytes()
    {
        var all = new Dictionary<string, (long Down, long Up)>();
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                var s = nic.GetIPStatistics();
                all[nic.Id] = (s.BytesReceived, s.BytesSent);
            }
        }
        catch (NetworkInformationException) { }
        return all;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileTime
    {
        public uint Low, High;
        public readonly ulong Value => ((ulong)High << 32) | Low;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetSystemTimes(out FileTime idle, out FileTime kernel, out FileTime user);
}
