using System.Text.RegularExpressions;

namespace DevStorage.Core.Analysis;

/// <summary>One Visual Studio version's component cache.</summary>
public sealed record VisualStudioCache(string Version, string Path, long Bytes);

/// <summary>
/// Visual Studio keeps a component cache (ComponentModelCache) per installed version under
/// %LocalAppData%\Microsoft\VisualStudio\&lt;version&gt;_&lt;id&gt;. Microsoft's guidance: it can be deleted while Visual Studio
/// is closed and is made again at the next start. Only that folder is ever offered (to the Recycle Bin, checked again
/// first); settings, extensions and everything else in the version folder stay. Sizes from folder listings only.
/// </summary>
public static partial class VisualStudioCaches
{
    public const string CacheName = "ComponentModelCache";
    public const long ReportFromBytes = 20L * 1024 * 1024;

    [GeneratedRegex(@"^\d{2}\.\d_[0-9a-fA-F]{8}(Exp)?$")]
    private static partial Regex VersionFolder();

    public static string DefaultRoot =>
        System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "VisualStudio");

    public static IReadOnlyList<VisualStudioCache> Find(string? root = null, long fromBytes = ReportFromBytes)
    {
        root ??= DefaultRoot;
        var found = new List<VisualStudioCache>();
        if (!Directory.Exists(root)) return found;
        IEnumerable<DirectoryInfo> versions;
        try { versions = new DirectoryInfo(root).EnumerateDirectories().Where(d => VersionFolder().IsMatch(d.Name)).ToList(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return found; }
        foreach (var v in versions)
        {
            var cache = System.IO.Path.Combine(v.FullName, CacheName);
            if (!IsCache(cache, root)) continue;
            var bytes = Cleanup.FolderMover.SizeOf(cache);
            if (bytes >= fromBytes) found.Add(new VisualStudioCache(v.Name, cache, bytes));
        }
        return found.OrderByDescending(c => c.Bytes).ToList();
    }

    /// <summary>Checked again just before removal: a ComponentModelCache folder directly in a Visual Studio version folder.</summary>
    public static bool IsCache(string path, string? root = null)
    {
        var dir = new DirectoryInfo(System.IO.Path.GetFullPath(path).TrimEnd('\\', '/'));
        if (!dir.Exists || (dir.Attributes & FileAttributes.ReparsePoint) != 0) return false;
        if (!string.Equals(dir.Name, CacheName, StringComparison.OrdinalIgnoreCase)) return false;
        var version = dir.Parent;
        if (version is null || !VersionFolder().IsMatch(version.Name)) return false;
        return string.Equals(version.Parent?.FullName.TrimEnd('\\'), System.IO.Path.GetFullPath(root ?? DefaultRoot).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
    }
}
