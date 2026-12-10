using System.IO.Enumeration;
using System.Runtime.InteropServices;

namespace DevStorage.Core.Analysis;

/// <summary>A file in OneDrive that is downloaded to this PC.</summary>
public sealed record CloudFile(string Path, long Bytes, DateTime LastWriteUtc);

/// <summary>What OneDrive keeps on this PC, and what could stay in the cloud only.</summary>
public sealed record OneDriveReport(
    string Root, bool FilesOnDemand, long DownloadedBytes, long OnlineOnlyBytes, long KeptOnPurposeBytes,
    IReadOnlyList<CloudFile> CanFree)
{
    public long CanFreeBytes => CanFree.Sum(f => f.Bytes);
}

public enum CloudState { NotCloud, Downloaded, OnlineOnly, AlwaysKept }

/// <summary>
/// OneDrive files that are safely in the cloud but also take space here.
///
/// With Files On-Demand (OneDrive's default), every file is a cloud file whose
/// state Windows keeps in its attributes: downloaded, online-only, or "Always
/// keep on this device". Listing a folder gives those attributes without
/// opening or downloading anything. Making a file online-only is Windows' own
/// "Free up space": the documented way is to set the unpinned attribute and
/// clear the pinned one (attrib +U -P), and OneDrive then removes the local copy
/// once the file is fully uploaded, never before. The file stays listed and
/// opens with a click, downloaded again. Nothing is deleted.
///
/// Files the person marked "Always keep on this device" are left alone, and so
/// are files changed in the last 30 days, which are likely in use.
/// </summary>
public static class OneDriveSpace
{
    // Windows file attributes for cloud files (winnt.h).
    internal const int Pinned = 0x00080000;
    internal const int Unpinned = 0x00100000;
    internal const int RecallOnOpen = 0x00040000;
    internal const int RecallOnDataAccess = 0x00400000;

    public static readonly TimeSpan DefaultUnchangedFor = TimeSpan.FromDays(30);

    /// <summary>OneDrive folders on this PC (personal and work or school), as OneDrive itself sets them.</summary>
    public static IReadOnlyList<string> Roots() =>
        new[] { "OneDriveConsumer", "OneDriveCommercial", "OneDrive" }
            .Select(Environment.GetEnvironmentVariable)
            .Where(p => !string.IsNullOrWhiteSpace(p) && Directory.Exists(p))
            .Select(p => Path.GetFullPath(p!).TrimEnd(Path.DirectorySeparatorChar))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    public static CloudState StateOf(FileAttributes attributes)
    {
        var a = (int)attributes;
        if ((a & (int)FileAttributes.ReparsePoint) == 0 && (a & (RecallOnDataAccess | RecallOnOpen)) == 0) return CloudState.NotCloud;
        if ((a & (RecallOnDataAccess | RecallOnOpen | (int)FileAttributes.Offline)) != 0) return CloudState.OnlineOnly;
        if ((a & Pinned) != 0) return CloudState.AlwaysKept;
        return CloudState.Downloaded;
    }

    /// <summary>Reads one OneDrive folder. Lists names and attributes only; opens and downloads nothing.</summary>
    public static OneDriveReport Analyse(string root, DateTime nowUtc, TimeSpan? unchangedFor = null) =>
        Analyse(root, Enumerate(root), nowUtc, unchangedFor);

    /// <summary>The same, over already-listed entries (path, attributes, size, last change), so it is testable anywhere.</summary>
    public static OneDriveReport Analyse(string root, IEnumerable<(string Path, FileAttributes Attributes, long Bytes, DateTime LastWriteUtc)> files,
        DateTime nowUtc, TimeSpan? unchangedFor = null)
    {
        var cutoff = nowUtc - (unchangedFor ?? DefaultUnchangedFor);
        long downloaded = 0, onlineOnly = 0, kept = 0;
        var anyCloud = false;
        var canFree = new List<CloudFile>();

        foreach (var (path, attributes, bytes, lastWrite) in files)
        {
            var state = StateOf(attributes);
            if (state != CloudState.NotCloud) anyCloud = true;
            switch (state)
            {
                case CloudState.OnlineOnly: onlineOnly += bytes; break;
                case CloudState.AlwaysKept: kept += bytes; downloaded += bytes; break;
                case CloudState.Downloaded:
                    downloaded += bytes;
                    if (lastWrite <= cutoff && bytes > 0) canFree.Add(new CloudFile(path, bytes, lastWrite));
                    break;
                case CloudState.NotCloud: downloaded += bytes; break;   // Files On-Demand off: everything is local
            }
        }

        return new OneDriveReport(root, anyCloud, downloaded, onlineOnly, kept,
            canFree.OrderByDescending(f => f.Bytes).ToList());
    }

    /// <summary>
    /// Asks OneDrive to keep these files in the cloud only (attrib +U -P on each).
    /// Returns how many were handed over and the paths that could not be.
    /// </summary>
    public static (int Done, IReadOnlyList<string> Failed) MakeOnlineOnly(IEnumerable<CloudFile> files,
        Func<string, FileAttributes>? getAttributes = null, Func<string, int, bool>? setAttributes = null)
    {
        getAttributes ??= File.GetAttributes;
        setAttributes ??= SetAttributes;
        var done = 0;
        var failed = new List<string>();

        foreach (var file in files)
        {
            try
            {
                // Checked again at the moment of change: it may have been pinned or changed since the list was made.
                var now = getAttributes(file.Path);
                if (StateOf(now) != CloudState.Downloaded) { failed.Add(file.Path); continue; }
                if (setAttributes(file.Path, ((int)now & ~Pinned) | Unpinned)) done++;
                else failed.Add(file.Path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                failed.Add(file.Path);
            }
        }

        return (done, failed);
    }

    private static IEnumerable<(string, FileAttributes, long, DateTime)> Enumerate(string root)
    {
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = 0   // cloud files are reparse points and may be hidden; all are wanted
        };
        return new FileSystemEnumerable<(string, FileAttributes, long, DateTime)>(root,
            (ref FileSystemEntry e) => (e.ToFullPath(), e.Attributes, e.Length, e.LastWriteTimeUtc.UtcDateTime),
            options)
        {
            ShouldIncludePredicate = (ref FileSystemEntry e) => !e.IsDirectory
        };
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "SetFileAttributesW")]
    private static extern bool SetFileAttributesNative(string path, int attributes);

    private static bool SetAttributes(string path, int attributes) =>
        OperatingSystem.IsWindows() && SetFileAttributesNative(path, attributes);
}
