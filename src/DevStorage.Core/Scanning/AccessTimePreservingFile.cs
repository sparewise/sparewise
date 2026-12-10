using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace DevStorage.Core.Scanning;

/// <summary>
/// Opens a file for reading without disturbing its last-access time.
///
/// Reading a file normally updates that timestamp, and this tool reports it as
/// "last used". Anything here that reads file contents therefore destroys the
/// signal it exists to report: after one scan, everything looks used today.
///
/// This was fixed once in <see cref="FileIdentityProbe"/> and then reintroduced
/// by a later feature that hashed files with File.OpenRead. Any new code that
/// opens a file for reading must come through here.
/// </summary>
public static class AccessTimePreservingFile
{
    /// <summary>
    /// Falls back to an ordinary read-only stream where the timestamp cannot be
    /// frozen, because failing to read at all would be worse than disturbing one
    /// file's timestamp.
    /// </summary>
    public static FileStream OpenRead(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            var preserved = TryOpenPreserving(path);
            if (preserved is not null) return preserved;
        }

        if (!OperatingSystem.IsWindows())
            return RestoringFileStream.Open(path);

        return new FileStream(
            path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
    }

    /// <summary>
    /// macOS and Linux have no way to freeze the access time for one handle
    /// (O_NOATIME exists on Linux, but only for the file's owner). So the time is
    /// read before opening and put back after closing. That changes the inode's
    /// change time, which nothing here reports, and leaves the modified time as
    /// it was.
    /// </summary>
    private sealed class RestoringFileStream : FileStream
    {
        private readonly string _path;
        private readonly DateTime? _originalAccessUtc;
        private int _restored;

        private RestoringFileStream(string path, DateTime? originalAccessUtc)
            : base(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)
        {
            _path = path;
            _originalAccessUtc = originalAccessUtc;
        }

        public static FileStream Open(string path)
        {
            DateTime? original = null;

            try
            {
                original = File.GetLastAccessTimeUtc(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Unknown, so there is nothing to put back; the read still goes ahead.
            }

            return new RestoringFileStream(path, original);
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing) Restore();
        }

        public override async ValueTask DisposeAsync()
        {
            await base.DisposeAsync().ConfigureAwait(false);
            Restore();
        }

        private void Restore()
        {
            if (_originalAccessUtc is not { } original) return;
            if (Interlocked.Exchange(ref _restored, 1) == 1) return;

            try
            {
                // Only when the read actually moved it: relatime and noatime
                // mounts often leave it alone, and a needless write is still one.
                if (File.GetLastAccessTimeUtc(_path) != original)
                    File.SetLastAccessTimeUtc(_path, original);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // A file owned by someone else cannot have its times set. Its
                // access time moves, which is the documented residual cost of
                // reading it at all.
            }
        }
    }

    [SupportedOSPlatform("windows")]
    private static FileStream? TryOpenPreserving(string path)
    {
        SafeFileHandle? handle = null;

        try
        {
            // FILE_WRITE_ATTRIBUTES is requested only so the access time can be
            // frozen; nothing else is written.
            handle = CreateFileW(
                path,
                GenericRead | FileWriteAttributes,
                FileShare.ReadWrite | FileShare.Delete,
                IntPtr.Zero,
                3, // OPEN_EXISTING
                BackupSemantics,
                IntPtr.Zero);

            if (handle.IsInvalid)
            {
                handle.Dispose();
                return null;
            }

            // -1 tells Windows to leave the access time alone for the lifetime
            // of this handle.
            var doNotUpdate = new System.Runtime.InteropServices.ComTypes.FILETIME
            {
                dwLowDateTime = -1,
                dwHighDateTime = -1
            };

            SetFileTime(handle, IntPtr.Zero, ref doNotUpdate, IntPtr.Zero);

            return new FileStream(handle, FileAccess.Read);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                                      or DllNotFoundException or EntryPointNotFoundException)
        {
            handle?.Dispose();
            return null;
        }
    }

    private const uint GenericRead = 0x8000_0000;
    private const uint FileWriteAttributes = 0x0100;
    private const uint BackupSemantics = 0x0200_0000;

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(
        string lpFileName, uint dwDesiredAccess, FileShare dwShareMode,
        IntPtr lpSecurityAttributes, uint dwCreationDisposition,
        uint dwFlagsAndAttributes, IntPtr hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFileTime(
        SafeFileHandle hFile, IntPtr lpCreationTime,
        ref System.Runtime.InteropServices.ComTypes.FILETIME lpLastAccessTime,
        IntPtr lpLastWriteTime);
}
