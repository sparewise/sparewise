namespace DevStorage.Core.Analysis;

public enum LeftoverKind
{
    /// <summary>A folder with no files in it, however deep; only the top one of a nest is listed.</summary>
    EmptyFolder,

    /// <summary>A file of 0 bytes. Shown only: some programs keep empty files on purpose.</summary>
    EmptyFile,

    /// <summary>A download a browser never finished (.crdownload, .part, .partial), untouched for a week.</summary>
    UnfinishedDownload,

    /// <summary>An Office owner file (~$name.docx) left after a crash, untouched for a day.</summary>
    OfficeLockFile,

    /// <summary>A .tmp file untouched for a week.</summary>
    OldTemporaryFile
}

public sealed record TidyItem(LeftoverKind Kind, string Path, long Bytes);

/// <summary>
/// Empty folders and leftovers under a folder, like Czkawka's empty-folder and temporary-file
/// finders. Reads folder listings only (no file is opened). Never looks inside places where an
/// empty folder or file can be something a program needs: Windows, program folders, app data,
/// a repository's .git, and hidden system folders. Links are not followed and cloud-only files
/// count as files, so a folder holding only cloud files is never called empty.
/// </summary>
public static class Leftovers
{
    public static readonly TimeSpan DownloadAge = TimeSpan.FromDays(7);
    public static readonly TimeSpan LockFileAge = TimeSpan.FromDays(1);
    public static readonly TimeSpan TempAge = TimeSpan.FromDays(7);

    /// <summary>Empty files kept on purpose by tools; never listed.</summary>
    private static readonly HashSet<string> MarkerNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ".gitkeep", ".keep", ".gitignore", "__init__.py", "py.typed", ".nojekyll", ".npmignore", "LOCK", ".lock"
    };

    private static readonly string[] SkippedFolderNames = [".git", ".svn", ".hg", "node_modules", "$RECYCLE.BIN", "System Volume Information"];

    public static Task<IReadOnlyList<TidyItem>> FindAsync(string root, DateTime nowUtc, IReadOnlyList<string>? protectedRoots = null, CancellationToken ct = default) =>
        Task.Run(() => Find(root, nowUtc, protectedRoots, ct), ct);

    /// <summary><paramref name="protectedRoots"/> replaces the default list (Windows, programs, app data); for tests.</summary>
    public static IReadOnlyList<TidyItem> Find(string root, DateTime nowUtc, IReadOnlyList<string>? protectedRoots = null, CancellationToken ct = default)
    {
        var found = new List<TidyItem>();
        var roots = protectedRoots ?? DefaultProtectedRoots();
        // Real runs also keep out of every account's Windows places; tests that pass their own list check only that list.
        var windowsRules = protectedRoots is null;
        if (!Directory.Exists(root) || IsProtected(root, roots) || (windowsRules && IsWindowsPlace(root))) return found;
        Walk(new DirectoryInfo(root), isRoot: true, nowUtc, roots, windowsRules, found, ct);
        return found;
    }

    /// <summary>True when the folder holds no file at all, however deep. Checked again right before removal.</summary>
    public static bool IsStillEmpty(string folder)
    {
        try
        {
            var info = new DirectoryInfo(folder);
            if (!info.Exists || (info.Attributes & FileAttributes.ReparsePoint) != 0) return false;
            return !Directory.EnumerateFileSystemEntries(folder, "*", new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = false,
                AttributesToSkip = 0
            }).Any(e => File.Exists(e));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;   // what cannot be read is never called empty
        }
    }

    /// <summary>Folders where an empty folder or file may be something a program needs.</summary>
    public static IReadOnlyList<string> DefaultProtectedRoots() => new[]
    {
        Environment.GetFolderPath(Environment.SpecialFolder.Windows),
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
    }.Where(r => r.Length > 0).ToList();

    /// <summary>Profiles Windows copies or shares between accounts: never tidied, even when a folder in them is empty.</summary>
    private static readonly HashSet<string> SharedProfiles = new(StringComparer.OrdinalIgnoreCase)
        { "Default", "Default User", "All Users", "Public", "defaultuser0", "defaultuser100000" };

    /// <summary>Folders Windows makes in every profile; an empty one is waiting to be used, not left over.</summary>
    private static readonly HashSet<string> ProfileFolders = new(StringComparer.OrdinalIgnoreCase)
        { "AppData", "Desktop", "Documents", "Downloads", "Favorites", "Links", "Music", "Pictures", "Videos",
          "Saved Games", "Searches", "Contacts", "3D Objects", "OneDrive", "Templates", "Start Menu" };

    /// <summary>Folders Windows keeps at the top of a drive.</summary>
    private static readonly HashSet<string> DriveRootFolders = new(StringComparer.OrdinalIgnoreCase)
        { "PerfLogs", "Recovery", "Windows.old", "$WinREAgent", "$Windows.~BT", "$Windows.~WS", "ESD", "Config.Msi", "Boot" };

    /// <summary>
    /// Windows' own places in any account, not only the signed-in one: the shared and template
    /// profiles (C:\Users\Default is copied into every new account), every account's AppData, the
    /// standard folders of every profile, and Windows' folders at the top of a drive.
    /// </summary>
    public static bool IsWindowsPlace(string path)
    {
        string full;
        try { full = Path.GetFullPath(path).TrimEnd('\\', '/'); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return true; }
        var root = Path.GetPathRoot(full) ?? "";
        var parts = full[root.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return false;
        if (parts.Length == 1 && DriveRootFolders.Contains(parts[0])) return true;

        var users = Path.GetDirectoryName(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        var usersName = string.IsNullOrEmpty(users) ? "Users" : Path.GetFileName(users);
        if (!parts[0].Equals(usersName, StringComparison.OrdinalIgnoreCase)) return false;
        if (parts.Length >= 2 && SharedProfiles.Contains(parts[1])) return true;
        return parts.Length >= 3 && parts[2].Equals("AppData", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>A profile's own Desktop, Documents, Downloads and so on: looked inside, never listed itself.</summary>
    public static bool IsProfileFolder(string path)
    {
        string full;
        try { full = Path.GetFullPath(path).TrimEnd('\\', '/'); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return true; }
        var parts = full[(Path.GetPathRoot(full) ?? "").Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
        var users = Path.GetDirectoryName(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        var usersName = string.IsNullOrEmpty(users) ? "Users" : Path.GetFileName(users);
        return parts.Length is 2 or 3 && parts[0].Equals(usersName, StringComparison.OrdinalIgnoreCase)
            && (parts.Length == 2 || ProfileFolders.Contains(parts[2]));
    }

    public static bool IsProtected(string path, IReadOnlyList<string> roots)
    {
        var full = Path.GetFullPath(path).TrimEnd('\\', '/');
        foreach (var r in roots)
        {
            var root = r.TrimEnd('\\', '/');
            if (full.Equals(root, StringComparison.OrdinalIgnoreCase) ||
                full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    /// <summary>Walks a folder; returns true when it holds no file at all (so the parent can absorb it).</summary>
    private static bool Walk(DirectoryInfo folder, bool isRoot, DateTime nowUtc, IReadOnlyList<string> roots, bool windowsRules, List<TidyItem> found, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        FileSystemInfo[] entries;
        try { entries = folder.GetFileSystemInfos(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }

        var empty = true;
        var emptyChildren = new List<string>();

        foreach (var entry in entries)
        {
            if (entry is DirectoryInfo sub)
            {
                if ((sub.Attributes & FileAttributes.ReparsePoint) != 0 ||
                    (sub.Attributes & (FileAttributes.Hidden | FileAttributes.System)) == (FileAttributes.Hidden | FileAttributes.System) ||
                    SkippedFolderNames.Contains(sub.Name, StringComparer.OrdinalIgnoreCase) ||
                    IsProtected(sub.FullName, roots) || (windowsRules && IsWindowsPlace(sub.FullName)))
                {
                    empty = false;   // left alone, so never part of an "empty" parent
                    continue;
                }
                var isEmpty = Walk(sub, isRoot: false, nowUtc, roots, windowsRules, found, ct);
                if (isEmpty && windowsRules && IsProfileFolder(sub.FullName))
                {
                    // A profile itself, or its empty Downloads or Desktop, is waiting to be used: never listed,
                    // and never makes its parent look empty.
                    empty = false;
                    continue;
                }
                if (isEmpty) emptyChildren.Add(sub.FullName);
                else empty = false;
                continue;
            }

            empty = false;
            if (entry is FileInfo file) Classify(file, nowUtc, found);
        }

        // A nest of empty folders is one thing to tidy: the parent is listed, not each child.
        if (empty && !isRoot) return true;
        foreach (var child in emptyChildren) found.Add(new TidyItem(LeftoverKind.EmptyFolder, child, 0));
        return false;
    }

    private static void Classify(FileInfo file, DateTime nowUtc, List<TidyItem> found)
    {
        long length;
        DateTime written;
        try
        {
            if ((file.Attributes & (FileAttributes.ReparsePoint | FileAttributes.System)) != 0) return;
            length = file.Length;
            written = file.LastWriteTimeUtc;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return; }

        var name = file.Name;
        var ext = file.Extension;
        var age = nowUtc - written;

        if (name.StartsWith("~$", StringComparison.Ordinal) && age >= LockFileAge && length < 4096)
            found.Add(new TidyItem(LeftoverKind.OfficeLockFile, file.FullName, length));
        else if (ext.Equals(".crdownload", StringComparison.OrdinalIgnoreCase) || ext.Equals(".part", StringComparison.OrdinalIgnoreCase) ||
                 ext.Equals(".partial", StringComparison.OrdinalIgnoreCase))
        {
            if (age >= DownloadAge) found.Add(new TidyItem(LeftoverKind.UnfinishedDownload, file.FullName, length));
        }
        else if (ext.Equals(".tmp", StringComparison.OrdinalIgnoreCase))
        {
            if (age >= TempAge) found.Add(new TidyItem(LeftoverKind.OldTemporaryFile, file.FullName, length));
        }
        else if (length == 0 && !MarkerNames.Contains(name))
            found.Add(new TidyItem(LeftoverKind.EmptyFile, file.FullName, 0));
    }
}
