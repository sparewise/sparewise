using System.IO.Enumeration;
using System.Runtime.InteropServices;
using DevStorage.Core.Scanning;

namespace DevStorage.Core.Analysis;

/// <summary>How a system item is removed: always through Windows' own tool.</summary>
public enum SystemRouteKind
{
    /// <summary>A Windows Settings page (ms-settings: link) or a Windows program.</summary>
    Open,

    /// <summary>A command to run in an administrator terminal; shown, never run by this tool.</summary>
    AdminCommand,

    /// <summary>Nothing to do: shown so the person knows what it is.</summary>
    InformationOnly
}

/// <summary>One large Windows item and Windows' own way to reduce it.</summary>
public sealed record SystemItem(
    string Id,
    string Name,
    long? SizeBytes,
    string Explanation,
    string RouteLabel,
    string Route,
    SystemRouteKind RouteKind,
    string? SizeNote = null,
    string RouteArguments = "",
    bool CountsAsFreeable = true);

/// <summary>
/// Large Windows items people rarely know about: the hibernation file, the
/// previous Windows installation, Windows Update downloads, Delivery
/// Optimization files, the Recycle Bin, and the page file for context. Like
/// Storage Sense and PC Manager, but each with its size and the exact Windows
/// route, because removing these belongs to Windows' own tools.
///
/// Read only. Sizes come from folder listings (no file is opened). Folders
/// Windows keeps from ordinary users are reported as "needs admin to measure"
/// rather than guessed.
/// </summary>
public static class WindowsSystemItems
{
    public const string NeedsAdminNote = "needs admin rights to measure";
    public const string PartlyMeasuredNote = "at least this much; some parts need admin rights to measure";

    public static Task<IReadOnlyList<SystemItem>> ReadAsync(CancellationToken ct = default) =>
        Task.Run<IReadOnlyList<SystemItem>>(() =>
        {
            if (!OperatingSystem.IsWindows()) return [];
            var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            var drive = Path.GetPathRoot(windows) ?? @"C:\";
            var items = Read(drive, windows, RecycleBinBytes(), ct,
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData));
            return items.Concat(BrowserItems(BrowserData.ReadAsync(ct).GetAwaiter().GetResult())).ToList();
        }, ct);

    /// <summary>Separate from the machine so tests can point it at a generated drive.</summary>
    public static IReadOnlyList<SystemItem> Read(string driveRoot, string windowsFolder, long? recycleBinBytes, CancellationToken ct = default,
        string? localAppData = null, string? programData = null)
    {
        var items = new List<SystemItem>();

        if (RootFileSize(driveRoot, "hiberfil.sys") is { } hiber and > 0)
            items.Add(new SystemItem("hibernation", "Hibernation file", hiber,
                "Windows saves memory here to hibernate and for Fast Startup. If you never hibernate, turning it off frees this space; Fast Startup stops too.",
                "Turn off hibernation (admin terminal)", "powercfg /hibernate off", SystemRouteKind.AdminCommand));

        var previous = Path.Combine(driveRoot, "Windows.old");
        if (Directory.Exists(previous))
        {
            var (bytes, note) = Measure(previous, ct);
            items.Add(new SystemItem("windows-old", "Previous Windows installation", bytes,
                "Kept after a Windows upgrade so you can go back. Windows removes it by itself after about 10 days; remove it sooner only if the new version works well.",
                "Open Temporary files in Settings", "ms-settings:storagepolicies", SystemRouteKind.Open, note));
        }

        var updates = Path.Combine(windowsFolder, "SoftwareDistribution", "Download");
        if (Directory.Exists(updates))
        {
            var (bytes, note) = Measure(updates, ct);
            if (bytes is null or > 0)
                items.Add(new SystemItem("windows-update-downloads", "Windows Update downloads", bytes,
                    "Updates Windows has downloaded. Once installed they are not needed; Disk Cleanup removes them.",
                    "Open Disk Cleanup (Clean up system files)", "cleanmgr.exe", SystemRouteKind.Open, note));
        }

        var delivery = Path.Combine(windowsFolder, "ServiceProfiles", "NetworkService", "AppData", "Local",
            "Microsoft", "Windows", "DeliveryOptimization", "Cache");
        if (Directory.Exists(delivery))
        {
            var (bytes, note) = Measure(delivery, ct);
            if (bytes is null or > 0)
                items.Add(new SystemItem("delivery-optimization", "Delivery Optimization files", bytes,
                    "Copies of updates Windows shares with other PCs. Windows downloads them again if needed.",
                    "Open Temporary files in Settings", "ms-settings:storagepolicies", SystemRouteKind.Open, note));
        }

        if (localAppData is not null && ThumbnailCacheBytes(Path.Combine(localAppData, "Microsoft", "Windows", "Explorer")) is > 0 and var thumbs)
            items.Add(new SystemItem("thumbnail-cache", "Thumbnail cache", thumbs,
                "Small pictures File Explorer keeps to show previews quickly. Windows makes them again when you open folders.",
                "Open Disk Cleanup", "cleanmgr.exe", SystemRouteKind.Open));

        if (programData is not null)
        {
            var reports = Path.Combine(programData, "Microsoft", "Windows", "WER");
            if (Directory.Exists(reports))
            {
                var (bytes, note) = Measure(reports, ct);
                if (bytes is null or > 0)
                    items.Add(new SystemItem("system-error-reports", "Error reports for all users", bytes,
                        "Reports Windows keeps after programs crash. Once they are sent, Disk Cleanup removes them.",
                        "Open Disk Cleanup (Clean up system files)", "cleanmgr.exe", SystemRouteKind.Open, note));
            }
        }

        if (recycleBinBytes is > 0)
            items.Add(new SystemItem("recycle-bin", "Recycle Bin", recycleBinBytes,
                "Files you deleted. They still use space until the Recycle Bin is emptied. Look before emptying: this cannot be undone.",
                "Open the Recycle Bin", "shell:RecycleBinFolder", SystemRouteKind.Open));

        // Both need administrator rights to measure exactly (and WinSxS shares most files with Windows itself, so a folder
        // total would overstate it): shown so the person knows they exist, with Windows' own controls.
        if (Directory.Exists(Path.Combine(driveRoot, "System Volume Information")))
            items.Add(new SystemItem("system-restore", "System Restore points", null,
                "Snapshots Windows keeps so it can go back after a bad update or driver. They often take 5 to 15 GB. System Protection sets the most they may use; deleting them all removes the way back.",
                "Open System Protection", "SystemPropertiesProtection.exe", SystemRouteKind.Open, NeedsAdminNote, CountsAsFreeable: false));
        if (Directory.Exists(Path.Combine(windowsFolder, "WinSxS")))
            items.Add(new SystemItem("winsxs", "Windows component store (WinSxS)", null,
                "Parts of Windows and older versions of them, kept so updates can be undone. Never delete it by hand: Windows Update Cleanup in Disk Cleanup removes the older versions.",
                "Open Disk Cleanup (Clean up system files)", "cleanmgr.exe", SystemRouteKind.Open, NeedsAdminNote, CountsAsFreeable: false));

        if (RootFileSize(driveRoot, "pagefile.sys") is { } page and > 0)
            items.Add(new SystemItem("page-file", "Page file", page,
                "Windows uses it as extra memory. Leave it to Windows; changing it can make the PC unstable.",
                "No action needed", "", SystemRouteKind.InformationOnly));

        return items.OrderByDescending(i => i.SizeBytes ?? 0).ToList();
    }

    public const string BrowserExplanation =
        "History, cookies, cache and site data. The browser's own screen lets you choose what to clear; clearing cookies signs you out of websites.";
    public const string BrowserRouteLabel = "Open Clear browsing data";

    /// <summary>Browsers as rows: opened on their own clearing screen, not counted as freeable.</summary>
    public static IEnumerable<SystemItem> BrowserItems(IEnumerable<BrowserDataItem> browsers) =>
        browsers.Select(b => new SystemItem("browser-" + b.Id, b.Name, b.DataBytes, BrowserExplanation,
            BrowserRouteLabel, b.Program, SystemRouteKind.Open, RouteArguments: b.Arguments, CountsAsFreeable: false));

    /// <summary>File Explorer's thumbnail and icon cache files, from the folder listing.</summary>
    private static long ThumbnailCacheBytes(string explorerFolder)
    {
        if (!Directory.Exists(explorerFolder)) return 0;
        try
        {
            return new DirectoryInfo(explorerFolder).EnumerateFiles("*.db")
                .Where(f => f.Name.StartsWith("thumbcache_", StringComparison.OrdinalIgnoreCase)
                            || f.Name.StartsWith("iconcache_", StringComparison.OrdinalIgnoreCase))
                .Sum(f => f.Length);
        }
        catch (IOException) { return 0; }
        catch (UnauthorizedAccessException) { return 0; }
    }

    /// <summary>A file's size from the drive's folder listing; the file is never opened.</summary>
    private static long? RootFileSize(string root, string name)
    {
        try
        {
            var found = new FileSystemEnumerable<long>(root, (ref FileSystemEntry e) => e.Length,
                new EnumerationOptions { RecurseSubdirectories = false, IgnoreInaccessible = true, AttributesToSkip = 0 })
            {
                ShouldIncludePredicate = (ref FileSystemEntry e) =>
                    !e.IsDirectory && e.FileName.Equals(name, StringComparison.OrdinalIgnoreCase)
            };
            foreach (var length in found) return length;
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return null;
    }

    private static (long? Bytes, string? Note) Measure(string folder, CancellationToken ct)
    {
        var tree = FolderTreeBuilder.Build(folder, null, ct);
        if (tree.Root.Denied) return (null, NeedsAdminNote);
        return tree.DeniedCount > 0
            ? (tree.Root.Bytes, PartlyMeasuredNote)
            : (tree.Root.Bytes, null);
    }

    // Natural alignment: on 64-bit Windows the 8-byte fields start at offset 8 (size 24).
    [StructLayout(LayoutKind.Sequential)]
    private struct ShQueryRbInfo
    {
        public int Size;
        public long SizeBytes;
        public long NumItems;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHQueryRecycleBin(string? rootPath, ref ShQueryRbInfo info);

    /// <summary>What the Recycle Bins on all drives hold, as Windows reports it.</summary>
    public static long? RecycleBinBytes()
    {
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            var info = new ShQueryRbInfo { Size = Marshal.SizeOf<ShQueryRbInfo>() };
            return SHQueryRecycleBin(null, ref info) == 0 ? info.SizeBytes : null;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return null;
        }
    }
}
