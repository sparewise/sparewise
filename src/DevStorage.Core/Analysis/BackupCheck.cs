using System.Runtime.Versioning;
using Microsoft.Win32;

namespace DevStorage.Core.Analysis;

public enum BackupKind
{
    /// <summary>The folder lives inside a OneDrive folder, so OneDrive keeps a copy.</summary>
    OneDrive,
    /// <summary>File History protected the person's folders recently.</summary>
    FileHistory,
    /// <summary>No backup this app can see. Never "no backup": a copy made by hand to a USB drive is invisible here.</summary>
    NoneSeen
}

/// <summary>One of the person's own folders and whether a backup of it can be seen.</summary>
public sealed record FolderBackup(string Name, string Path, BackupKind Kind, DateTime? LastBackupUtc);

/// <summary>
/// Whether the person's own folders (Desktop, Documents, Pictures, Videos, Music)
/// are backed up, from what Windows records, read only:
///
/// - OneDrive: the folder's real location is inside a OneDrive folder. That is
///   how OneDrive's folder backup and the Windows Backup app protect them.
/// - File History: Windows records the time File History last protected the
///   person's files (HKCU\...\FileHistory, ProtectedUpToTime). A backup within
///   the last 30 days counts; File History covers these folders by default.
///
/// Anything else is "no backup the app can see": a copy made by hand, or a backup
/// program this app does not know, is not seen, and the words say exactly that.
/// </summary>
public static class BackupCheck
{
    public static readonly TimeSpan RecentEnough = TimeSpan.FromDays(30);

    /// <summary>The person's own folders, at their real locations (moved into OneDrive or not).</summary>
    public static IReadOnlyList<(string Name, string Path)> PersonalFolders() =>
        new (string, Environment.SpecialFolder)[]
        {
            ("Desktop", Environment.SpecialFolder.DesktopDirectory),
            ("Documents", Environment.SpecialFolder.MyDocuments),
            ("Pictures", Environment.SpecialFolder.MyPictures),
            ("Videos", Environment.SpecialFolder.MyVideos),
            ("Music", Environment.SpecialFolder.MyMusic)
        }
        .Select(f => (f.Item1, Environment.GetFolderPath(f.Item2)))
        .Where(f => !string.IsNullOrEmpty(f.Item2))
        .ToList();

    public static IReadOnlyList<FolderBackup> Check(IEnumerable<(string Name, string Path)> folders,
        IReadOnlyList<string> oneDriveRoots, DateTime? fileHistoryLastUtc, DateTime nowUtc)
    {
        var fileHistoryRecent = fileHistoryLastUtc is { } last && nowUtc - last <= RecentEnough && last <= nowUtc.AddDays(1);
        return folders.Select(f =>
        {
            if (oneDriveRoots.Any(root => IsInside(f.Path, root))) return new FolderBackup(f.Name, f.Path, BackupKind.OneDrive, null);
            if (fileHistoryRecent) return new FolderBackup(f.Name, f.Path, BackupKind.FileHistory, fileHistoryLastUtc);
            return new FolderBackup(f.Name, f.Path, BackupKind.NoneSeen, null);
        }).ToList();
    }

    /// <summary>When File History last protected this person's files, as Windows records it; null when it never has.</summary>
    public static DateTime? FileHistoryLastBackup()
    {
        if (!OperatingSystem.IsWindows()) return null;
        return ReadFileHistory();
    }

    [SupportedOSPlatform("windows")]
    private static DateTime? ReadFileHistory()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\FileHistory");
            return key?.GetValue("ProtectedUpToTime") is long fileTime and > 0 ? DateTime.FromFileTimeUtc(fileTime) : null;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    private static bool IsInside(string path, string root)
    {
        var p = System.IO.Path.GetFullPath(path).TrimEnd(System.IO.Path.DirectorySeparatorChar) + System.IO.Path.DirectorySeparatorChar;
        var r = System.IO.Path.GetFullPath(root).TrimEnd(System.IO.Path.DirectorySeparatorChar) + System.IO.Path.DirectorySeparatorChar;
        return p.StartsWith(r, StringComparison.OrdinalIgnoreCase);
    }
}
