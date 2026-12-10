using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace DevStorage.Core.Compression;

public enum WofFileResult { Compressed, Decompressed, NotBeneficial, Skipped, Failed }

/// <summary>
/// Per-file transparent compression through the Windows Overlay Filter API, the
/// same mechanism "compact /exe" uses, applied one file at a time.
///
/// Used instead of "compact /s" because compact follows junctions: compressing
/// one folder also compressed files in folders its junctions pointed at, which
/// were never part of the plan. Here the caller walks the tree itself, never
/// entering a link, and each file's timestamps are frozen on the handle so
/// compressing cannot make a cold folder look used.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class WofApi
{
    public const uint Xpress4K = 0, Lzx = 1, Xpress8K = 2, Xpress16K = 3;

    private const uint WofProviderFile = 2;
    private const uint FsctlDeleteExternalBacking = 0x00090314;
    private const int ErrorCompressionNotBeneficial = 344;
    private const int ErrorObjectNotExternallyBacked = 342;

    public static WofFileResult Compress(string path, uint algorithm)
    {
        using var handle = Open(path);
        if (handle is null) return WofFileResult.Skipped;

        var info = new FileProviderExternalInfoV1 { Version = 1, Algorithm = algorithm, Flags = 0 };
        var hr = WofSetFileDataLocation(handle, WofProviderFile, ref info, (uint)Marshal.SizeOf<FileProviderExternalInfoV1>());

        if (hr == 0) return WofFileResult.Compressed;
        return (hr & 0xFFFF) == ErrorCompressionNotBeneficial ? WofFileResult.NotBeneficial : WofFileResult.Failed;
    }

    public static WofFileResult Decompress(string path)
    {
        using var handle = Open(path);
        if (handle is null) return WofFileResult.Skipped;

        if (DeviceIoControl(handle, FsctlDeleteExternalBacking, IntPtr.Zero, 0, IntPtr.Zero, 0, out _, IntPtr.Zero))
            return WofFileResult.Decompressed;

        // A file that was never compressed is already in the state we want.
        return Marshal.GetLastWin32Error() == ErrorObjectNotExternallyBacked
            ? WofFileResult.Decompressed
            : WofFileResult.Failed;
    }

    /// <summary>
    /// Opens a file for compression, not following a link, with its access and
    /// write times frozen for the life of the handle. Null if it cannot be opened
    /// (in use, denied), in which case the file is simply left as it is.
    /// </summary>
    private static SafeFileHandle? Open(string path)
    {
        var handle = CreateFileW(path, GenericRead | FileWriteAttributes, FileShareRead | FileShareDelete,
            IntPtr.Zero, OpenExisting, FileFlagOpenReparsePoint, IntPtr.Zero);

        if (handle.IsInvalid)
        {
            handle.Dispose();
            return null;
        }

        // 0xFFFFFFFF in both halves means "do not update this time on
        // operations through this handle".
        var freeze = new FileTime { Low = 0xFFFFFFFF, High = 0xFFFFFFFF };
        SetFileTime(handle, IntPtr.Zero, ref freeze, ref freeze);
        return handle;
    }

    private const uint GenericRead = 0x80000000;
    private const uint FileWriteAttributes = 0x0100;
    private const uint FileShareRead = 0x1;
    private const uint FileShareDelete = 0x4;
    private const uint OpenExisting = 3;
    private const uint FileFlagOpenReparsePoint = 0x00200000;

    [StructLayout(LayoutKind.Sequential)]
    private struct FileProviderExternalInfoV1
    {
        public uint Version;
        public uint Algorithm;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileTime
    {
        public uint Low;
        public uint High;
    }

    [DllImport("WofUtil.dll")]
    private static extern int WofSetFileDataLocation(SafeFileHandle fileHandle, uint provider,
        ref FileProviderExternalInfoV1 externalFileInfo, uint length);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string fileName, uint desiredAccess, uint shareMode,
        IntPtr securityAttributes, uint creationDisposition, uint flagsAndAttributes, IntPtr templateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetFileTime(SafeFileHandle file, IntPtr creationTime,
        ref FileTime lastAccessTime, ref FileTime lastWriteTime);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle device, uint ioControlCode, IntPtr inBuffer,
        uint inBufferSize, IntPtr outBuffer, uint outBufferSize, out uint bytesReturned, IntPtr overlapped);
}
