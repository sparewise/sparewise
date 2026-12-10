using DevStorage.Core.Models;

namespace DevStorage.Core.Scanning;

/// <summary>Capacity of one fixed drive.</summary>
public sealed record DriveCapacity
{
    public required string Name { get; init; }
    public required long TotalBytes { get; init; }
    public required long FreeBytes { get; init; }

    public long UsedBytes => TotalBytes - FreeBytes;

    /// <summary>0 when total is unknown, so a missing drive cannot divide by zero.</summary>
    public double UsedFraction => TotalBytes > 0 ? (double)UsedBytes / TotalBytes : 0;

    /// <summary>The room a monthly Windows update needs.</summary>
    public const long UpdateRoomBytes = 10L * 1024 * 1024 * 1024;

    /// <summary>
    /// Low on room: under 10% free, or under the 10 GB a Windows update needs. The second matters on
    /// the 64-128 GB drives of school and budget laptops, where 10% is only 6-13 GB.
    /// </summary>
    public bool Low => TotalBytes > 0 && (1 - UsedFraction < 0.10 || FreeBytes < UpdateRoomBytes);

    /// <summary>
    /// "96%", the same everywhere. The P0 format depends on the current culture,
    /// and the CLI runs with invariant globalization, whose pattern is "96 %".
    /// </summary>
    public string UsedPercentText =>
        Math.Round(UsedFraction * 100, MidpointRounding.AwayFromZero)
            .ToString("0", System.Globalization.CultureInfo.InvariantCulture) + "%";
}

public interface IDriveCapacityReader
{
    IReadOnlyList<DriveCapacity> GetFixedDrives();

    /// <summary>The drive a given path sits on, or null when it cannot be determined.</summary>
    DriveCapacity? ForPath(string path);
}

/// <summary>
/// Reports drive capacity so found bytes have a frame of reference. "176 GB
/// found" means nothing on its own; "176 GB found, 91% of your drive is used"
/// is the sentence a user can act on.
/// </summary>
public sealed class DriveCapacityReader : IDriveCapacityReader
{
    public IReadOnlyList<DriveCapacity> GetFixedDrives()
    {
        // A Mac or Linux machine mounts dozens of filesystems, most of them
        // system images, snaps and pseudo-filesystems that are always full by
        // design. Everything this tool reports lives in the home folder, so the
        // disk holding it is the one that matters, and the only one shown.
        if (!OperatingSystem.IsWindows())
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return ForPath(home) is { } disk ? [disk] : [];
        }

        var drives = new List<DriveCapacity>();

        foreach (var drive in DriveInfo.GetDrives())
        {
            try
            {
                // Removable and network drives are not this tool's business, and
                // a disconnected one throws on every property.
                if (drive.DriveType != DriveType.Fixed || !drive.IsReady) continue;

                drives.Add(new DriveCapacity
                {
                    Name = drive.Name,
                    TotalBytes = drive.TotalSize,

                    // AvailableFreeSpace respects quotas; TotalFreeSpace does not.
                    FreeBytes = drive.AvailableFreeSpace
                });
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // A drive that vanished between enumeration and query.
            }
        }

        return drives;
    }

    public DriveCapacity? ForPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;

        if (!OperatingSystem.IsWindows()) return ForPathUnix(path);

        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(path));
            if (string.IsNullOrEmpty(root)) return null;

            return GetFixedDrives().FirstOrDefault(d =>
                string.Equals(d.Name, root, StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    /// <summary>
    /// Every Unix path has the root "/", so the Windows approach would always
    /// report the root filesystem, even when /home is a separate partition. The
    /// right disk is the mount point that most closely contains the path.
    /// </summary>
    private static DriveCapacity? ForPathUnix(string path)
    {
        string full;

        try
        {
            full = Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }

        DriveCapacity? best = null;
        var bestLength = -1;

        foreach (var drive in DriveInfo.GetDrives())
        {
            try
            {
                var mount = drive.RootDirectory.FullName;
                if (!ContainsPath(mount, full) || mount.Length <= bestLength) continue;
                if (!drive.IsReady || drive.TotalSize <= 0) continue;

                best = new DriveCapacity
                {
                    Name = mount,
                    TotalBytes = drive.TotalSize,
                    FreeBytes = drive.AvailableFreeSpace
                };
                bestLength = mount.Length;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // A mount that vanished, or one this user may not look at.
            }
        }

        return best;
    }

    /// <summary>Whole segments only: /home2 does not contain /home/x.</summary>
    private static bool ContainsPath(string mount, string path)
    {
        var root = mount.TrimEnd('/');
        return root.Length == 0 ||
               path.Equals(root, StringComparison.Ordinal) ||
               path.StartsWith(root + "/", StringComparison.Ordinal);
    }
}
