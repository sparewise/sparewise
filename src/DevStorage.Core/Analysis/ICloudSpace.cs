namespace DevStorage.Core.Analysis;

/// <summary>One iCloud folder on this PC and how much of it is downloaded (cloud-only files count nothing).</summary>
public sealed record ICloudFolder(string Name, string Path, long LocalBytes);

/// <summary>
/// iCloud for Windows keeps iCloud Drive and iCloud Photos as folders whose files can be downloaded or live only in
/// the cloud, like OneDrive. Photos synced from an iPhone often fill a small laptop. These are the person's own files:
/// they are never offered for removal. The route is iCloud's own: keep files online only (Optimise storage).
/// Sizes come from folder listings and leave cloud-only files out, so nothing is downloaded.
/// </summary>
public static class ICloudSpace
{
    public const string Route = "iCloud for Windows > iCloud Drive or Photos > Optimise storage, or right-click a folder > Free up space";

    public static IReadOnlyList<(string Name, string Path)> DefaultFolders()
    {
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var pictures = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
        return
        [
            ("iCloud Drive", System.IO.Path.Combine(profile, "iCloudDrive")),
            ("iCloud Photos", System.IO.Path.Combine(pictures, "iCloud Photos")),
            ("iCloud Photos", System.IO.Path.Combine(profile, "iCloudPhotos")),
        ];
    }

    /// <summary>The iCloud folders that exist, with their downloaded size, largest first.</summary>
    public static IReadOnlyList<ICloudFolder> Measure(IReadOnlyList<(string Name, string Path)>? folders = null)
    {
        var found = new List<ICloudFolder>();
        foreach (var (name, path) in folders ?? DefaultFolders())
        {
            if (!Directory.Exists(path)) continue;
            // FileTypes.Walk skips cloud-only placeholders and links: only what is really on this drive is counted.
            var bytes = FileTypes.Walk(path).Sum(f => f.Bytes);
            if (bytes > 0) found.Add(new ICloudFolder(name, path, bytes));
        }
        return found.OrderByDescending(f => f.LocalBytes).ToList();
    }
}
