using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32;

namespace DevStorage.Core.Cleanup;

/// <summary>
/// Whether the Recycle Bin can really take something, checked before asking Windows. Windows otherwise
/// goes around the bin in ways no flag fully prevents: a drive whose bin the person turned off
/// ("Don't move files to the Recycle Bin", NukeOnDelete) deletes outright; an item larger than the bin's
/// maximum size, or on a drive without a bin (removable, network), brings up Windows' own "permanently
/// delete?" question, which would break "never deletes permanently" and would leave an unattended run
/// waiting on a dialog. Refusing first keeps every such item where it is, with the reason.
/// </summary>
public enum BinRefusalKind { NoBin, TurnedOff, TooLarge }

/// <summary>Why the Recycle Bin cannot take an item: which drive, how big the item is, and the bin's maximum when that is the reason.</summary>
public sealed record BinRefusal(BinRefusalKind Kind, string Drive, long ItemBytes, long? MaxBytes)
{
    public string DriveKind { get; init; } = "";
}

public static class RecycleBinGuard
{
    /// <summary>Why the bin cannot take <paramref name="path"/> of <paramref name="bytes"/>, or null when it can.</summary>
    public static string? Refusal(string path, long bytes) => Check(path, bytes) is { } refusal ? Describe(refusal) : null;

    /// <summary>The same decision, with its facts, so a window can explain it in the reader's language.</summary>
    public static BinRefusal? Check(string path, long bytes)
    {
        if (!OperatingSystem.IsWindows()) return null;
        try { return WindowsRefusal(path, bytes); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
                                      or System.Security.SecurityException or DllNotFoundException or EntryPointNotFoundException)
        {
            return null;   // could not tell: Windows' own checks, with the nuke warning on, still apply
        }
    }

    /// <summary>
    /// The bin's maximum needed to take an item: its size plus a margin, rounded up to a whole GB, so the
    /// person can type the figure into the bin's Custom size and have it fit, with room for what is already there.
    /// </summary>
    public static long NeededBytes(long itemBytes)
    {
        const long GB = 1024L * 1024 * 1024;
        return (itemBytes + GB + GB - 1) / GB * GB;
    }

    public static string Describe(BinRefusal r)
    {
        static string Gb(long b) => $"{b / (1024 * 1024 * 1024.0):0.#} GB";
        return r.Kind switch
        {
            BinRefusalKind.NoBin => $"{r.Drive} has no Recycle Bin (it is a {r.DriveKind} drive), so nothing there is removed.",
            BinRefusalKind.TurnedOff => $"The Recycle Bin is turned off for {r.Drive} (Recycle Bin properties: \"Don't move files to the Recycle Bin\"), so nothing there is removed.",
            _ => $"It is {Gb(r.ItemBytes)}, larger than the Recycle Bin's maximum on {r.Drive} ({Gb(r.MaxBytes ?? 0)}), so it was left where it is. " +
                 $"To clear it, set the bin's maximum to at least {Gb(NeededBytes(r.ItemBytes))}: right-click the Recycle Bin on the desktop, Properties, Custom size."
        };
    }

    [SupportedOSPlatform("windows")]
    private static BinRefusal? WindowsRefusal(string path, long bytes)
    {
        var root = Path.GetPathRoot(Path.GetFullPath(path));
        if (string.IsNullOrEmpty(root)) return null;
        var name = root.TrimEnd('\\');
        var drive = new DriveInfo(root);
        if (drive.DriveType != DriveType.Fixed)
            return new BinRefusal(BinRefusalKind.NoBin, name, bytes, null) { DriveKind = drive.DriveType.ToString().ToLowerInvariant() };

        var settings = BinSettings(root);
        if (settings.Off) return new BinRefusal(BinRefusalKind.TurnedOff, name, bytes, null);
        if (settings.MaxBytes is { } max && bytes > max) return new BinRefusal(BinRefusalKind.TooLarge, name, bytes, max);
        return null;
    }

    /// <summary>The bin's settings for a drive: HKCU\…\BitBucket\Volume\{volume id}, per user.</summary>
    [SupportedOSPlatform("windows")]
    private static (bool Off, long? MaxBytes) BinSettings(string root)
    {
        var name = new char[64];
        if (!GetVolumeNameForVolumeMountPoint(root.EndsWith('\\') ? root : root + "\\", name, name.Length)) return (false, null);
        var volume = new string(name).TrimEnd('\0');                                   // \\?\Volume{guid}\
        var start = volume.IndexOf('{');
        var end = volume.IndexOf('}');
        if (start < 0 || end < start) return (false, null);
        using var key = Registry.CurrentUser.OpenSubKey(
            $@"Software\Microsoft\Windows\CurrentVersion\Explorer\BitBucket\Volume\{volume[start..(end + 1)]}");
        if (key is null) return (false, null);                                         // never changed: Windows' defaults (on)
        var off = key.GetValue("NukeOnDelete") is int nuke && nuke != 0;
        long? max = key.GetValue("MaxCapacity") is int mb && mb > 0 ? mb * 1024L * 1024L : null;
        return (off, max);
    }

    /// <summary>
    /// When adding <paramref name="addBytes"/> to the bin of the drive holding <paramref name="anyPath"/> would go over its
    /// maximum: Windows then quietly and permanently removes the oldest items already in the bin to make room. Returns the
    /// bin's maximum and what it holds now, or null when it fits or the maximum is not known.
    /// </summary>
    public static (long MaxBytes, long UsedBytes)? OverflowRisk(string anyPath, long addBytes)
    {
        if (!OperatingSystem.IsWindows() || addBytes <= 0) return null;
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(anyPath));
            if (string.IsNullOrEmpty(root) || new DriveInfo(root).DriveType != DriveType.Fixed) return null;
            if (BinSettings(root) is not { Off: false, MaxBytes: { } max }) return null;
            var used = BinUsedBytes(root) ?? 0;
            return used + addBytes > max ? (max, used) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
                                      or System.Security.SecurityException or DllNotFoundException or EntryPointNotFoundException)
        {
            return null;
        }
    }

    [SupportedOSPlatform("windows")]
    private static long? BinUsedBytes(string root)
    {
        var info = new QueryInfo { Size = Marshal.SizeOf<QueryInfo>() };
        return SHQueryRecycleBin(root, ref info) == 0 ? info.SizeBytes : null;
    }

    // Natural alignment, as in WindowsSystemItems: on 64-bit Windows the 8-byte fields start at offset 8.
    [StructLayout(LayoutKind.Sequential)]
    private struct QueryInfo { public int Size; public long SizeBytes; public long Items; }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHQueryRecycleBin(string rootPath, ref QueryInfo info);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetVolumeNameForVolumeMountPoint(string mountPoint, [Out] char[] volumeName, int length);
}
