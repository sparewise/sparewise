using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace DevStorage.Core.Scanning;

/// <summary>What the OS knows about a file beyond its logical length.</summary>
/// <param name="OnDiskBytes">
/// Space actually occupied. Lower than the logical length for sparse,
/// NTFS-compressed and deduplicated files.
/// </param>
/// <param name="LinkCount">Hard links pointing at this data. 1 for a normal file.</param>
/// <param name="Identity">
/// Volume serial plus file index: the same value for every hard link to the same
/// data, which is what makes deduplication possible.
/// </param>
public readonly record struct FileIdentity(long OnDiskBytes, int LinkCount, (uint Volume, ulong Index) Identity);

/// <summary>
/// Reads true on-disk size and hard-link identity for a single file.
///
/// Each probe opens a handle, so it is far too expensive to run across every
/// entry in a large tree. <see cref="DirectorySizer"/> applies it only to files
/// above a size threshold, where a wrong number actually moves the total; the
/// residual error on small files is accepted deliberately.
/// </summary>
public static class FileIdentityProbe
{
    public static bool TryProbe(string path, out FileIdentity identity)
    {
        identity = default;
        if (!OperatingSystem.IsWindows()) return UnixFileStat.TryStat(path, out identity);

        try
        {
            return TryProbeWindows(path, out identity);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DllNotFoundException or EntryPointNotFoundException)
        {
            return false;
        }
    }

    [SupportedOSPlatform("windows")]
    private static bool TryProbeWindows(string path, out FileIdentity identity)
    {
        identity = default;

        // FILE_WRITE_ATTRIBUTES is requested purely so the access time can be
        // frozen below. FILE_FLAG_BACKUP_SEMANTICS lets this work for paths the
        // caller cannot read; no data is ever read from the handle.
        using var handle = CreateFileW(
            path,
            dwDesiredAccess: FileWriteAttributes,
            dwShareMode: FileShare.ReadWrite | FileShare.Delete,
            lpSecurityAttributes: IntPtr.Zero,
            dwCreationDisposition: 3, // OPEN_EXISTING
            dwFlagsAndAttributes: BackupSemantics,
            hTemplateFile: IntPtr.Zero);

        if (handle.IsInvalid)
        {
            // No permission to write attributes. Fall back to a pure read handle
            // and accept that this file's access time will be disturbed.
            return TryProbeReadOnly(path, out identity);
        }

        // Critical: opening a file updates its last-access time, which would
        // destroy the very signal this product reports — every scan would make
        // everything look "used today". Passing -1 as the access time tells
        // Windows to leave it alone for the lifetime of this handle.
        SuppressAccessTimeUpdate(handle);

        if (!GetFileInformationByHandle(handle, out var info)) return false;

        var onDisk = GetOnDiskBytes(path);

        identity = new FileIdentity(
            OnDiskBytes: onDisk,
            LinkCount: (int)info.NumberOfLinks,
            Identity: (info.VolumeSerialNumber, ((ulong)info.FileIndexHigh << 32) | info.FileIndexLow));

        return true;
    }

    /// <summary>Last resort when attributes cannot be written.</summary>
    [SupportedOSPlatform("windows")]
    private static bool TryProbeReadOnly(string path, out FileIdentity identity)
    {
        identity = default;

        using var handle = CreateFileW(
            path, dwDesiredAccess: 0, dwShareMode: FileShare.ReadWrite | FileShare.Delete,
            lpSecurityAttributes: IntPtr.Zero, dwCreationDisposition: 3,
            dwFlagsAndAttributes: BackupSemantics, hTemplateFile: IntPtr.Zero);

        if (handle.IsInvalid) return false;
        if (!GetFileInformationByHandle(handle, out var info)) return false;

        identity = new FileIdentity(
            GetOnDiskBytes(path),
            (int)info.NumberOfLinks,
            (info.VolumeSerialNumber, ((ulong)info.FileIndexHigh << 32) | info.FileIndexLow));

        return true;
    }

    /// <summary>
    /// -1 in the access-time slot is the documented way to tell Windows not to
    /// update it while this handle is open.
    /// </summary>
    [SupportedOSPlatform("windows")]
    private static void SuppressAccessTimeUpdate(Microsoft.Win32.SafeHandles.SafeFileHandle handle)
    {
        var doNotUpdate = new System.Runtime.InteropServices.ComTypes.FILETIME
        {
            dwLowDateTime = -1,
            dwHighDateTime = -1
        };

        // Best effort. If it fails the probe still works; the access time is
        // simply disturbed for that one file.
        SetFileTime(handle, IntPtr.Zero, ref doNotUpdate, IntPtr.Zero);
    }

    [SupportedOSPlatform("windows")]
    private static long GetOnDiskBytes(string path)
    {
        var low = GetCompressedFileSizeW(path, out var high);

        // 0xFFFFFFFF is only an error when GetLastError also says so.
        if (low == 0xFFFFFFFF && Marshal.GetLastWin32Error() != 0) return -1;

        return ((long)high << 32) | low;
    }

    private const uint FileWriteAttributes = 0x0100;
    private const uint BackupSemantics = 0x02000000;

    [StructLayout(LayoutKind.Sequential)]
    private struct ByHandleFileInformation
    {
        public uint FileAttributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME CreationTime;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastAccessTime;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWriteTime;
        public uint VolumeSerialNumber;
        public uint FileSizeHigh;
        public uint FileSizeLow;
        public uint NumberOfLinks;
        public uint FileIndexHigh;
        public uint FileIndexLow;
    }

    // Classic DllImport rather than LibraryImport: the generated marshalling for
    // FILETIME fields requires unsafe code and DisableRuntimeMarshalling, which
    // is not worth turning on assembly-wide for three calls.
    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFileW(
        string lpFileName, uint dwDesiredAccess, FileShare dwShareMode,
        IntPtr lpSecurityAttributes, uint dwCreationDisposition,
        uint dwFlagsAndAttributes, IntPtr hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(
        Microsoft.Win32.SafeHandles.SafeFileHandle hFile, out ByHandleFileInformation lpFileInformation);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFileTime(
        Microsoft.Win32.SafeHandles.SafeFileHandle hFile,
        IntPtr lpCreationTime,
        ref System.Runtime.InteropServices.ComTypes.FILETIME lpLastAccessTime,
        IntPtr lpLastWriteTime);

    [DllImport("kernel32.dll", EntryPoint = "GetCompressedFileSizeW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetCompressedFileSizeW(string lpFileName, out uint lpFileSizeHigh);
}
