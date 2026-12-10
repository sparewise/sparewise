using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace DevStorage.Core.Cleanup;

/// <summary>Moves a directory to the Recycle Bin (Windows) or the Trash (Linux, macOS), where that is possible.</summary>
public interface IRecycler
{
    /// <summary>False when the item could not be recycled and was left alone.</summary>
    bool TryRecycle(string path);

    /// <summary>Recycles many items; returns those that are gone afterwards (the rest were left).</summary>
    IReadOnlyList<string> RecycleMany(IReadOnlyList<string> paths) => paths.Where(TryRecycle).ToList();
}

/// <summary>
/// Recycle Bin removal via the shell on Windows; the Trash on Linux and macOS (UnixTrash).
///
/// On the same volume this is a move rather than a copy, so a 17 GB cache goes
/// in as fast as a small one. The Recycle Bin has a size quota, though, and
/// Windows will silently delete anything that exceeds it. That flag is turned
/// off here: if the item cannot be recycled this returns false rather than
/// quietly deleting it forever, so the caller can decide and can tell the user
/// which of the two actually happened.
/// </summary>
public sealed class Recycler : IRecycler
{
    /// <summary>
    /// The longest path the shell's file operation accepts (MAX_PATH less the terminator). A deeper tree, a
    /// node_modules folder say, is refused by Windows with no useful word, and used to be reported as "in use".
    /// </summary>
    public const int MaxBinPathLength = 259;

    /// <summary>
    /// The first path at or under <paramref name="path"/> that is too long for the Recycle Bin, or null when every
    /// path fits. A listing only: no file is opened. Always null off Windows, where the Trash has no such limit.
    /// </summary>
    public static string? TooLongForBin(string path)
    {
        if (!OperatingSystem.IsWindows()) return null;
        string full;
        try { full = Path.GetFullPath(path); }
        catch (Exception ex) when (ex is ArgumentException or PathTooLongException or NotSupportedException) { return path; }
        if (full.Length > MaxBinPathLength) return full;
        if (!Directory.Exists(full)) return null;
        try
        {
            foreach (var entry in new DirectoryInfo(full).EnumerateFileSystemInfos("*", new EnumerationOptions
                         { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint }))
                if (entry.FullName.Length > MaxBinPathLength) return entry.FullName;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return null;
    }

    /// <summary>Why an item with a path too long for the bin was left where it is, said so it is not mistaken for a file in use.</summary>
    public static string LongPathRefusal(string offending) =>
        $"The Recycle Bin cannot take it: a path inside it is {offending.Length} characters long, and Windows' Recycle Bin takes none over {MaxBinPathLength}. " +
        "It was left where it is; no program needs closing for this. Setting it aside instead works, because the undo window has no such limit.";

    public bool TryRecycle(string path)
    {
        // Linux and macOS: their Trash, same volume only (see UnixTrash).
        if (OperatingSystem.IsLinux()) return UnixTrash.MoveFreedesktop(path, UnixTrash.DefaultLinuxTrash);
        if (OperatingSystem.IsMacOS()) return UnixTrash.MoveMac(path, UnixTrash.DefaultMacTrash);
        if (!OperatingSystem.IsWindows()) return false;

        // Never ask Windows when it would go around the bin (bin off, item too large, no bin on the drive).
        var bytes = Directory.Exists(path) ? FolderMover.SizeOf(path) : File.Exists(path) ? new FileInfo(path).Length : 0;
        if (RecycleBinGuard.Refusal(path, bytes) is { } why)
        {
            Diagnostics.AppLog.Warn($"Not recycled '{path}': {why}");
            return false;
        }
        if (TooLongForBin(path) is { } tooLong)
        {
            Diagnostics.AppLog.Warn($"Not recycled '{path}': {LongPathRefusal(tooLong)}");
            return false;
        }

        try
        {
            return Recycle(path);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return false;
        }
    }

    /// <summary>
    /// Many small files in one shell call per batch of 200, which is far faster than one call each.
    /// Windows reports only for a batch as a whole, so what was moved is read back from the disk:
    /// a path that no longer exists went to the bin; one still there (in use, say) was left alone.
    /// </summary>
    public IReadOnlyList<string> RecycleMany(IReadOnlyList<string> paths)
    {
        if (!OperatingSystem.IsWindows()) return paths.Where(TryRecycle).ToList();
        var gone = new List<string>();
        // Each item is checked like a single one (small junk files pass at once; a drive's settings are per drive).
        paths = paths.Where(p => RecycleBinGuard.Refusal(p, File.Exists(p) ? new FileInfo(p).Length : FolderMover.SizeOf(p)) is null && TooLongForBin(p) is null).ToList();
        foreach (var batch in paths.Chunk(200))
        {
            try { Recycle(string.Join('\0', batch)); }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { break; }
            gone.AddRange(batch.Where(p => !File.Exists(p) && !Directory.Exists(p)));
        }
        return gone;
    }

    [SupportedOSPlatform("windows")]
    private static bool Recycle(string path)
    {
        // Double null terminated, as the API requires for its list of paths (one or several, \0 apart).
        var operation = new ShFileOpStruct
        {
            wFunc = FO_DELETE,
            pFrom = path + '\0' + '\0',
            fFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_NOERRORUI |
                     FOF_SILENT | FOF_WANTNUKEWARNING
        };

        var result = SHFileOperation(ref operation);

        // fAnyOperationsAborted covers the case where Windows declined because
        // the item is too large for the bin.
        return result == 0 && !operation.fAnyOperationsAborted;
    }

    private const uint FO_DELETE = 0x0003;
    private const ushort FOF_SILENT = 0x0004;
    private const ushort FOF_NOCONFIRMATION = 0x0010;
    private const ushort FOF_ALLOWUNDO = 0x0040;
    private const ushort FOF_NOERRORUI = 0x0400;

    /// <summary>
    /// Makes Windows report rather than silently permanently delete an item too
    /// large for the bin. Without it, "moved to the Recycle Bin" would sometimes
    /// be a lie.
    /// </summary>
    private const ushort FOF_WANTNUKEWARNING = 0x4000;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShFileOpStruct
    {
        public IntPtr hwnd;
        public uint wFunc;
        [MarshalAs(UnmanagedType.LPWStr)] public string pFrom;
        [MarshalAs(UnmanagedType.LPWStr)] public string? pTo;
        public ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)] public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int SHFileOperation(ref ShFileOpStruct fileOp);
}
