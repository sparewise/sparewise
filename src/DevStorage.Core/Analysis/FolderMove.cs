namespace DevStorage.Core.Analysis;

/// <summary>A drive another folder could live on.</summary>
public sealed record MoveTarget(string Root, long FreeBytes, bool Removable, string FileSystem = "NTFS")
{
    /// <summary>FAT and FAT32 cannot hold a file over 4 GB, so a folder of videos would fail partway.</summary>
    public bool FileSizeLimited => FileSystem.StartsWith("FAT", StringComparison.OrdinalIgnoreCase)
        && !FileSystem.Equals("exFAT", StringComparison.OrdinalIgnoreCase);
}

/// <summary>One of the person's folders that would fit better on another drive.</summary>
public sealed record FolderMoveSuggestion(string Name, string Path, long Bytes, MoveTarget Target);

/// <summary>
/// Older and smaller PCs: when Documents, Pictures, Videos, Music or Downloads is large and on
/// the system drive, and another drive (a second disk, an SD card, a USB drive) has room, the
/// folder can move there with Windows' own Location tab. Windows moves the files and keeps the
/// folder where every app expects it. This only suggests; it never moves anything itself.
/// </summary>
public static class FolderMove
{
    /// <summary>Folders smaller than this are not worth the trouble.</summary>
    public const long MinimumBytes = 1L << 30;

    /// <summary>Room to leave on the target after the move.</summary>
    public const long Headroom = 5L << 30;

    public static readonly (string Name, Environment.SpecialFolder? Folder)[] PersonalFolders =
    [
        ("Documents", Environment.SpecialFolder.MyDocuments),
        ("Pictures", Environment.SpecialFolder.MyPictures),
        ("Videos", Environment.SpecialFolder.MyVideos),
        ("Music", Environment.SpecialFolder.MyMusic),
        ("Downloads", null)
    ];

    /// <summary>
    /// The folders worth moving, largest first, each with the drive with the most room that it
    /// fits on with <see cref="Headroom"/> to spare. A folder already off the system drive, or
    /// inside OneDrive (moving it would break syncing), is left out.
    /// </summary>
    public static IReadOnlyList<FolderMoveSuggestion> Suggest(IEnumerable<(string Name, string Path, long Bytes)> folders,
        string systemRoot, IReadOnlyList<MoveTarget> drives)
    {
        // A second internal disk before a card or USB drive (it is always there), then the most room.
        // FAT and FAT32 drives are left out: a single file over 4 GB would stop the move halfway.
        var others = drives.Where(d => !string.Equals(d.Root, systemRoot, StringComparison.OrdinalIgnoreCase) && !d.FileSizeLimited)
            .OrderBy(d => d.Removable).ThenByDescending(d => d.FreeBytes).ToList();
        var suggestions = new List<FolderMoveSuggestion>();
        foreach (var f in folders.Where(f => f.Bytes >= MinimumBytes).OrderByDescending(f => f.Bytes))
        {
            if (!f.Path.StartsWith(systemRoot, StringComparison.OrdinalIgnoreCase)) continue;
            if (f.Path.Contains(System.IO.Path.DirectorySeparatorChar + "OneDrive", StringComparison.OrdinalIgnoreCase)) continue;
            if (others.FirstOrDefault(d => d.FreeBytes >= f.Bytes + Headroom) is { } target)
                suggestions.Add(new(f.Name, f.Path, f.Bytes, target));
        }
        return suggestions;
    }

    /// <summary>Other drives on this PC that can hold folders: fixed disks and removable cards or sticks.</summary>
    public static IReadOnlyList<MoveTarget> Drives() => DriveInfo.GetDrives()
        .Where(d => d.IsReady && d.DriveType is DriveType.Fixed or DriveType.Removable && d.TotalSize > 0)
        .Select(d => new MoveTarget(d.RootDirectory.FullName, d.AvailableFreeSpace, d.DriveType == DriveType.Removable, d.DriveFormat))
        .ToList();
}
