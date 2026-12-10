using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace DevStorage.Core.Scanning;

/// <summary>
/// Hard-link stores (uv's cache, pnpm's store) keep one copy of each file under several names, so each file must be
/// counted once by its identity. Opening every file for that took 45 seconds for uv's 166,000 files on a developer PC,
/// most of a full scan. Windows lists a folder's entries with each one's file ID, size, allocated size and times in a
/// single call on the folder (FileIdBothDirectoryInfo), so no file is opened at all, and access times are untouched.
/// </summary>
public sealed partial class DirectorySizer
{
    private const int FileIdBothDirectoryInfo = 10, FileIdBothDirectoryRestartInfo = 11;
    private const uint FileListDirectory = 0x0001, BackupSemanticsFlag = 0x02000000;
    private const int NoMoreFiles = 18;

    /// <summary>
    /// The walk of a hard-link store by folder listings; null when this cannot be done here (not Windows, or the
    /// folder could not be opened this way), and the caller walks file by file as before.
    /// </summary>
    internal static Tally? WalkByFileIds(
        string path, bool recurse,
        System.Collections.Concurrent.ConcurrentDictionary<(uint, ulong), byte> seenLinks,
        long cluster, CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows()) return null;
        if (VolumeSerial(path) is not { } volume) return null;

        var tally = new Tally();
        var pending = new Stack<string>();
        pending.Push(path);
        var first = true;
        var buffer = new byte[64 * 1024];

        while (pending.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var folder = pending.Pop();
            using var handle = OpenFolder(folder);
            if (handle.IsInvalid)
            {
                if (first) return null;   // could not list the root this way: let the usual walk try
                tally.Denied++;
                continue;
            }
            first = false;

            var infoClass = FileIdBothDirectoryRestartInfo;
            while (true)
            {
                if (!GetFileInformationByHandleEx(handle, infoClass, buffer, buffer.Length))
                {
                    if (Marshal.GetLastWin32Error() != NoMoreFiles) tally.Denied++;
                    break;
                }
                infoClass = FileIdBothDirectoryInfo;

                var offset = 0;
                while (true)
                {
                    var entry = buffer.AsSpan(offset);
                    var next = BinaryPrimitives.ReadInt32LittleEndian(entry);
                    var attributes = (FileAttributes)BinaryPrimitives.ReadUInt32LittleEndian(entry[56..]);
                    var nameLength = BinaryPrimitives.ReadInt32LittleEndian(entry[60..]);
                    var name = MemoryMarshal.Cast<byte, char>(entry.Slice(104, nameLength));

                    if (!name.SequenceEqual(".") && !name.SequenceEqual("..") && (attributes & FileAttributes.ReparsePoint) == 0)
                    {
                        if ((attributes & FileAttributes.Directory) != 0)
                        {
                            if (recurse) pending.Push(Path.Combine(folder, new string(name)));
                        }
                        else
                        {
                            var length = BinaryPrimitives.ReadInt64LittleEndian(entry[40..]);
                            var allocated = BinaryPrimitives.ReadInt64LittleEndian(entry[48..]);
                            var fileId = BinaryPrimitives.ReadUInt64LittleEndian(entry[96..]);
                            var lastAccess = DateTime.FromFileTimeUtc(Math.Max(0, BinaryPrimitives.ReadInt64LittleEndian(entry[16..])));
                            var lastWrite = DateTime.FromFileTimeUtc(Math.Max(0, BinaryPrimitives.ReadInt64LittleEndian(entry[24..])));
                            // A file Windows compressed in place (Shrink, compact /exe) lists at full length; only
                            // GetCompressedFileSize knows its real size. Its allocation is well below its length, which
                            // an ordinary file's never is: those few are asked one by one, as before.
                            if (length > 4096 && allocated < length - Math.Max(cluster, 4096)
                                && FileIdentityProbe.TryProbe(Path.Combine(folder, new string(name)), out var probe)
                                && probe.OnDiskBytes >= 0)
                                allocated = probe.OnDiskBytes;
                            else if (allocated < length) allocated = long.MaxValue;   // file-table resident: count the length
                            Count(tally, seenLinks, (volume, fileId), length, allocated, attributes, lastWrite, lastAccess, cluster);
                        }
                    }

                    if (next == 0) break;
                    offset += next;
                }
            }
        }
        return tally;
    }

    private static void Count(
        Tally tally, System.Collections.Concurrent.ConcurrentDictionary<(uint, ulong), byte> seenLinks, (uint, ulong) identity,
        long length, long allocated, FileAttributes attributes, DateTime lastWrite, DateTime lastAccess, long cluster)
    {
        tally.LogicalBytes += length;
        tally.FileCount++;

        // One set of bytes however many names point at it: the first name seen counts, the rest do not.
        if (!seenLinks.TryAdd(identity, 0))
        {
            tally.DuplicateLinks++;
            return;
        }

        // As in the file-by-file walk: cloud-only files take no space here, and a compressed or sparse file's real size
        // can only lower the count (the caller passes long.MaxValue when allocation says nothing).
        var counted = CloudPlaceholder.IsCloudOnly(attributes) ? 0 : OnClusters(length, cluster);
        if (allocated >= 0 && allocated < counted) counted = allocated;

        tally.TotalBytes += counted;
        if (tally.Newest is null || lastWrite > tally.Newest) tally.Newest = lastWrite;
        if (tally.NewestAccess is null || lastAccess > tally.NewestAccess) tally.NewestAccess = lastAccess;
        if (counted > tally.LargestFileBytes)
        {
            tally.LargestFileBytes = counted;
            tally.LargestFileAccess = lastAccess;
        }
    }

    [SupportedOSPlatform("windows")]
    private static SafeFileHandle OpenFolder(string folder) =>
        CreateFileW(folder, FileListDirectory, (uint)(FileShare.ReadWrite | FileShare.Delete), IntPtr.Zero, 3 /* OPEN_EXISTING */, BackupSemanticsFlag, IntPtr.Zero);

    private static uint? VolumeSerial(string path)
    {
        var root = Path.GetPathRoot(Path.GetFullPath(path));
        if (string.IsNullOrEmpty(root)) return null;
        return GetVolumeInformationW(root, null, 0, out var serial, out _, out _, null, 0) ? serial : null;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle handle, int infoClass, byte[] buffer, int size);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetVolumeInformationW(string root, char[]? name, int nameSize, out uint serial,
        out uint maxComponent, out uint flags, char[]? fileSystem, int fileSystemSize);
}
