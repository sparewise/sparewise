using System.Text;

namespace DevStorage.Core.Analysis;

/// <summary>One item in the Recycle Bin: where it was, how big it is, when it was deleted.</summary>
public sealed record RecycledItem(string OriginalPath, long Bytes, DateTime DeletedUtc);

/// <summary>
/// The biggest items in the current person's Recycle Bin, so they can decide whether to empty it.
///
/// Windows keeps a small index file ($I...) beside each deleted item ($R...) holding its original path,
/// size and deletion time. Only those index files are read, never the deleted files themselves, and only
/// in the current account's own bin folder on each drive. Nothing is changed.
/// </summary>
public static class RecycleBinContents
{
    public static IReadOnlyList<RecycledItem> Biggest(int count = 3, IEnumerable<string>? binFolders = null)
    {
        var items = new List<RecycledItem>();
        foreach (var folder in binFolders ?? DefaultFolders())
        {
            IEnumerable<string> indexes;
            try
            {
                if (!Directory.Exists(folder)) continue;
                indexes = Directory.EnumerateFiles(folder, "$I*").ToList();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }

            foreach (var index in indexes)
            {
                byte[] data;
                try
                {
                    using var stream = Scanning.AccessTimePreservingFile.OpenRead(index);
                    if (stream.Length > 64 * 1024) continue;
                    data = new byte[stream.Length];
                    stream.ReadExactly(data);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
                if (Parse(data) is { } item) items.Add(item);
            }
        }
        return items.OrderByDescending(i => i.Bytes).ThenByDescending(i => i.DeletedUtc).Take(count).ToList();
    }

    /// <summary>
    /// An index file: version (8 bytes; 1 on Windows Vista to 8.1, 2 since Windows 10), size (8), deletion time as
    /// a FILETIME (8), then the original path: 520 bytes of UTF-16 in version 1, or a 4-byte length in characters
    /// followed by that many UTF-16 characters in version 2. Anything else is not read.
    /// </summary>
    internal static RecycledItem? Parse(byte[] data)
    {
        if (data.Length < 24) return null;
        var version = BitConverter.ToInt64(data, 0);
        var bytes = BitConverter.ToInt64(data, 8);
        var fileTime = BitConverter.ToInt64(data, 16);
        string path;
        if (version == 2)
        {
            if (data.Length < 28) return null;
            var chars = BitConverter.ToInt32(data, 24);
            if (chars <= 0 || 28 + chars * 2L > data.Length) return null;
            path = Encoding.Unicode.GetString(data, 28, chars * 2);
        }
        else if (version == 1)
        {
            if (data.Length < 24 + 520) return null;
            path = Encoding.Unicode.GetString(data, 24, 520);
        }
        else return null;

        path = path.TrimEnd('\0');
        if (path.Length == 0 || bytes < 0) return null;
        DateTime deleted;
        try { deleted = DateTime.FromFileTimeUtc(fileTime); }
        catch (ArgumentOutOfRangeException) { return null; }
        return new RecycledItem(path, bytes, deleted);
    }

    /// <summary>X:\$Recycle.Bin\{the current account's SID} on each fixed drive.</summary>
    private static IEnumerable<string> DefaultFolders()
    {
        if (!OperatingSystem.IsWindows()) yield break;
        string? sid;
        try { sid = System.Security.Principal.WindowsIdentity.GetCurrent().User?.Value; }
        catch (System.Security.SecurityException) { sid = null; }
        if (sid is null) yield break;
        foreach (var drive in DriveInfo.GetDrives())
        {
            bool ok;
            try { ok = drive.DriveType == DriveType.Fixed && drive.IsReady; }
            catch (IOException) { ok = false; }
            if (ok) yield return Path.Combine(drive.RootDirectory.FullName, "$Recycle.Bin", sid);
        }
    }
}
