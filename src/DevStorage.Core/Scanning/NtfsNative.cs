using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace DevStorage.Core.Scanning;

/// <summary>
/// The whole native surface of the fast NTFS scan, in one place: open a volume, ask the change
/// journal where it stands, and read its records. Nothing here writes: the journal is never
/// created, resized or deleted, and no file is ever opened, so no last-access time moves.
///
/// Rights: a volume can be opened by anyone with no access bits, which is enough to ask the
/// journal where it stands (FSCTL_QUERY_USN_JOURNAL). Reading the journal's records and the
/// file table itself need the volume opened for reading, which Windows grants only to an
/// administrator. Every method reports "not allowed" as a return value or a documented
/// exception; the caller then uses the ordinary folder walk.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class NtfsNative
{
    private const uint GenericRead = 0x80000000;
    private const uint FileShareReadWrite = 0x1 | 0x2;
    private const uint OpenExisting = 3;

    private const uint FsctlQueryUsnJournal = 0x000900F4;
    private const uint FsctlReadUsnJournal = 0x000900BB;

    /// <summary>
    /// Opens <c>\\.\C:</c>. With <paramref name="read"/> the handle can read the raw volume (the
    /// file table, the journal's records), which needs administrator rights: the handle comes
    /// back invalid otherwise and <paramref name="error"/> says why. Without it, the handle
    /// can only ask questions (the journal's position), which every account may do.
    /// </summary>
    public static SafeFileHandle OpenVolume(string driveLetter, bool read, out int error)
    {
        var handle = CreateFileW(@"\\.\" + driveLetter.TrimEnd('\\'), read ? GenericRead : 0, FileShareReadWrite,
            IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
        error = handle.IsInvalid ? Marshal.GetLastWin32Error() : 0;
        return handle;
    }

    /// <summary>Where the volume's change journal stands now; null (with the error) when it cannot say.</summary>
    public static UsnJournalInfo? QueryJournal(SafeFileHandle volume, out int error)
    {
        // USN_JOURNAL_DATA_V2 is 80 bytes; V0 (56 bytes) is the part every Windows fills.
        var buffer = new byte[80];
        if (!DeviceIoControl(volume, FsctlQueryUsnJournal, null, 0, buffer, buffer.Length, out var returned, IntPtr.Zero))
        {
            error = Marshal.GetLastWin32Error();
            return null;
        }
        error = 0;
        return UsnJournalInfo.Parse(buffer.AsSpan(0, (int)returned));
    }

    /// <summary>
    /// Reads journal records from <paramref name="startUsn"/> onwards into <paramref name="buffer"/>,
    /// returning immediately with whatever is there (no waiting for new changes). The result is
    /// the number of bytes filled: the first eight are the USN to continue from, the rest records.
    /// Null with the error when the journal refuses (wrapped, deleted, not allowed).
    /// </summary>
    public static int? ReadJournal(SafeFileHandle volume, ulong journalId, long startUsn, byte[] buffer, out int error)
    {
        // READ_USN_JOURNAL_DATA_V1: StartUsn, ReasonMask, ReturnOnlyOnClose, Timeout, BytesToWaitFor,
        // UsnJournalID, MinMajorVersion, MaxMajorVersion. Versions 2 and 3 are asked for; a version 4
        // record (range tracking) only ever follows a version 3 one for the same file, so nothing is lost.
        var input = new byte[44];
        BinaryPrimitives.WriteInt64LittleEndian(input, startUsn);
        BinaryPrimitives.WriteUInt32LittleEndian(input.AsSpan(8), 0xFFFFFFFF);   // every reason
        BinaryPrimitives.WriteUInt32LittleEndian(input.AsSpan(12), 0);           // not only on close
        BinaryPrimitives.WriteInt64LittleEndian(input.AsSpan(16), 0);            // timeout
        BinaryPrimitives.WriteInt64LittleEndian(input.AsSpan(24), 0);            // bytes to wait for
        BinaryPrimitives.WriteUInt64LittleEndian(input.AsSpan(32), journalId);
        BinaryPrimitives.WriteUInt16LittleEndian(input.AsSpan(40), 2);
        BinaryPrimitives.WriteUInt16LittleEndian(input.AsSpan(42), 3);

        if (!DeviceIoControl(volume, FsctlReadUsnJournal, input, input.Length, buffer, buffer.Length, out var returned, IntPtr.Zero))
        {
            error = Marshal.GetLastWin32Error();
            return null;
        }
        error = 0;
        return (int)returned;
    }

    /// <summary>Whether this process holds an administrator's full token (what the raw volume needs).</summary>
    public static bool IsElevated()
    {
        try
        {
            using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
            return new System.Security.Principal.WindowsPrincipal(identity)
                .IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(
        string lpFileName, uint dwDesiredAccess, uint dwShareMode, IntPtr lpSecurityAttributes,
        uint dwCreationDisposition, uint dwFlagsAndAttributes, IntPtr hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(
        SafeFileHandle hDevice, uint dwIoControlCode,
        byte[]? lpInBuffer, int nInBufferSize,
        byte[] lpOutBuffer, int nOutBufferSize,
        out uint lpBytesReturned, IntPtr lpOverlapped);
}
