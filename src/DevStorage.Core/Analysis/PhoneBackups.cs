using System.Xml.Linq;
using DevStorage.Core.Scanning;

namespace DevStorage.Core.Analysis;

/// <summary>One iPhone or iPad backup on this PC.</summary>
public sealed record PhoneBackup(string Folder, string? DeviceName, string? ProductType, DateTime? LastBackupUtc, long Bytes);

/// <summary>
/// iPhone and iPad backups that iTunes and Apple's Apple Devices app keep on the
/// PC, often tens of gigabytes and long forgotten. Each backup is a folder in
/// MobileSync\Backup with an Info.plist naming the device and the last backup
/// date; that one small file is read (without touching its access time), the
/// rest is only listed for its size.
///
/// Removal belongs to Apple's own screens (iTunes: Edit > Preferences > Devices;
/// Apple Devices: Manage backups), so nothing here deletes anything. A backup may
/// be the only copy of a lost or replaced phone, so the words never call it safe
/// to remove: only old, and where.
/// </summary>
public static class PhoneBackups
{
    /// <summary>Where iTunes (classic and Microsoft Store) and Apple Devices keep backups.</summary>
    public static IReadOnlyList<string> DefaultRoots() =>
    [
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Apple Computer", "MobileSync", "Backup"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Apple", "MobileSync", "Backup")
    ];

    public static IReadOnlyList<PhoneBackup> Find(IEnumerable<string> roots)
    {
        var found = new List<PhoneBackup>();
        foreach (var root in roots.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!Directory.Exists(root)) continue;
            IEnumerable<string> folders;
            try { folders = Directory.EnumerateDirectories(root).ToList(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }

            foreach (var folder in folders)
            {
                var (name, product, last) = ReadInfo(Path.Combine(folder, "Info.plist"));
                found.Add(new PhoneBackup(folder, name, product, last, SizeOf(folder)));
            }
        }
        return found.OrderByDescending(b => b.Bytes).ToList();
    }

    /// <summary>Device name, model and last backup date from an XML Info.plist; nothing when unreadable or binary.</summary>
    internal static (string? Name, string? Product, DateTime? Last) ReadInfo(string plist)
    {
        try
        {
            if (!File.Exists(plist)) return (null, null, null);
            using var stream = AccessTimePreservingFile.OpenRead(plist);
            var doc = XDocument.Load(stream);
            var dict = doc.Root?.Element("dict");
            if (dict is null) return (null, null, null);

            string? Value(string key) => dict.Elements("key").FirstOrDefault(k => k.Value == key)?.ElementsAfterSelf().FirstOrDefault()?.Value;
            DateTime? last = DateTime.TryParse(Value("Last Backup Date"), System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out var d) ? d : null;
            return (Value("Device Name"), Value("Product Type"), last);
        }
        catch (Exception ex) when (ex is System.Xml.XmlException or IOException or UnauthorizedAccessException)
        {
            return (null, null, null);   // a binary or damaged plist only means no name and date
        }
    }

    private static long SizeOf(string folder)
    {
        try
        {
            return new DirectoryInfo(folder).EnumerateFiles("*", new EnumerationOptions
            {
                RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint
            }).Sum(f => f.Length);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }
}
