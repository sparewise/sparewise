using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32;

namespace DevStorage.Core.Analysis;

/// <summary>Where this Windows runs: on the PC itself, or as a virtual desktop.</summary>
public enum DesktopKind { Local, RemoteDesktop, Citrix, AzureVirtualDesktop }

/// <summary>
/// One fixed drive and its file system. Dev Drives are ReFS; telling a Dev Drive from other ReFS
/// needs an administrator (fsutil devdrv query), so only the file system is claimed.
/// </summary>
public sealed record DriveProfile(string Name, string FileSystem, long TotalBytes)
{
    public bool ReFs => FileSystem.Equals("ReFS", StringComparison.OrdinalIgnoreCase);

    /// <summary>Small drives (school and budget laptops): 128 GB or less.</summary>
    public bool Small => TotalBytes > 0 && TotalBytes <= 128L * 1000 * 1000 * 1000;
}

/// <summary>
/// What kind of machine this is, from Windows' own records, so the advice fits a school laptop,
/// a home PC, a managed office desktop or a virtual desktop alike. Read only; nothing is guessed:
/// a value Windows does not record stays false or unknown.
/// </summary>
public sealed record MachineProfile(
    DesktopKind Desktop,
    bool ProfileResetsAtSignOut,
    bool FsLogixProfiles,
    string Edition,
    string Architecture,
    long MemoryBytes,
    IReadOnlyList<DriveProfile> Drives,
    string? VirtualMachine = null)
{
    /// <summary>
    /// The hypervisor when Windows itself runs in a virtual machine (Hyper-V, VMware, VirtualBox,
    /// Parallels on a Mac, QEMU/KVM), from the firmware's maker and model. Pure, for tests.
    /// </summary>
    public static string? VirtualMachineFrom(string? manufacturer, string? product)
    {
        var m = (manufacturer ?? "") + " " + (product ?? "");
        if (m.Contains("VMware", StringComparison.OrdinalIgnoreCase)) return "VMware";
        if (m.Contains("VirtualBox", StringComparison.OrdinalIgnoreCase) || m.Contains("innotek", StringComparison.OrdinalIgnoreCase)) return "VirtualBox";
        if (m.Contains("Parallels", StringComparison.OrdinalIgnoreCase)) return "Parallels";
        if (m.Contains("QEMU", StringComparison.OrdinalIgnoreCase) || m.Contains("KVM", StringComparison.OrdinalIgnoreCase)) return "QEMU/KVM";
        if ((manufacturer ?? "").Contains("Microsoft Corporation", StringComparison.OrdinalIgnoreCase)
            && (product ?? "").Contains("Virtual Machine", StringComparison.OrdinalIgnoreCase)) return "Hyper-V";
        return null;
    }

    /// <summary>Windows 11 SE, the education edition for school laptops.</summary>
    public bool WindowsSe => Edition.StartsWith("CloudEdition", StringComparison.OrdinalIgnoreCase);

    /// <summary>4 GB or less: budget and school laptops.</summary>
    public bool LowMemory => MemoryBytes > 0 && MemoryBytes <= 4L << 30;

    public bool Virtual => Desktop != DesktopKind.Local;

    /// <summary>Which desktop, from the facts Windows exposes. Pure, for tests.</summary>
    public static DesktopKind DesktopFrom(bool remoteSession, bool citrixAgent, bool avdAgent) =>
        citrixAgent ? DesktopKind.Citrix
        : avdAgent ? DesktopKind.AzureVirtualDesktop
        : remoteSession ? DesktopKind.RemoteDesktop
        : DesktopKind.Local;

    public static MachineProfile Read()
    {
        var drives = new List<DriveProfile>();
        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                if (d.DriveType != DriveType.Fixed || !d.IsReady) continue;
                drives.Add(new DriveProfile(d.Name, d.DriveFormat, d.TotalSize));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        var arch = RuntimeInformation.OSArchitecture.ToString();
        if (!OperatingSystem.IsWindows()) return new MachineProfile(DesktopKind.Local, false, false, "", arch, 0, drives);

        var fsLogix = RegDword(@"SOFTWARE\FSLogix\Profiles", "Enabled") == 1;
        return new MachineProfile(
            DesktopFrom(GetSystemMetrics(SmRemoteSession) != 0,
                KeyExists(@"SOFTWARE\Citrix\VirtualDesktopAgent"),
                KeyExists(@"SOFTWARE\Microsoft\RDInfraAgent")),
            // FSLogix keeps the profile in a container that follows the person; local copies are deleted at sign-out
            // when DeleteLocalProfileWhenVHDShouldApply is on. Citrix and Windows' own mandatory profiles are similar.
            fsLogix && RegDword(@"SOFTWARE\FSLogix\Profiles", "DeleteLocalProfileWhenVHDShouldApply") == 1
                || UserProfileIsTemporary(),
            fsLogix,
            RegString(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "EditionID") ?? "",
            arch,
            TotalMemory(),
            drives,
            VirtualMachineFrom(RegString(@"HARDWARE\DESCRIPTION\System\BIOS", "SystemManufacturer"),
                RegString(@"HARDWARE\DESCRIPTION\System\BIOS", "SystemProductName")));
    }

    private const int SmRemoteSession = 0x1000;

    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);

    [SupportedOSPlatform("windows")]
    private static bool KeyExists(string path)
    {
        try { using var k = Registry.LocalMachine.OpenSubKey(path); return k is not null; }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException) { return false; }
    }

    [SupportedOSPlatform("windows")]
    private static int? RegDword(string path, string name)
    {
        try { using var k = Registry.LocalMachine.OpenSubKey(path); return k?.GetValue(name) is int v ? v : null; }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException) { return null; }
    }

    [SupportedOSPlatform("windows")]
    private static string? RegString(string path, string name)
    {
        try { using var k = Registry.LocalMachine.OpenSubKey(path); return k?.GetValue(name) as string; }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>A temporary or mandatory profile is thrown away at sign-out (State flags in ProfileList).</summary>
    [SupportedOSPlatform("windows")]
    private static bool UserProfileIsTemporary()
    {
        try
        {
            var sid = System.Security.Principal.WindowsIdentity.GetCurrent().User?.Value;
            if (sid is null) return false;
            using var k = Registry.LocalMachine.OpenSubKey($@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList\{sid}");
            // 0x0004 temporary, 0x0080 guest, 0x0001 mandatory.
            return k?.GetValue("State") is int state && (state & (0x0004 | 0x0080 | 0x0001)) != 0;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException) { return false; }
    }

    private static long TotalMemory()
    {
        var s = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        return GlobalMemoryStatusEx(ref s) ? (long)s.TotalPhys : 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint Length, MemoryLoad;
        public ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, AvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx status);
}
