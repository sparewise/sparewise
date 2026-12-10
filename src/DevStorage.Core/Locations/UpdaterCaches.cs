using DevStorage.Core.Models;

namespace DevStorage.Core.Locations;

/// <summary>
/// Installers that apps built with Electron keep after updating: %LocalAppData%\&lt;app&gt;-updater holds the last
/// installer.exe (and a pending one), kept only so the next update can download less. The app downloads a whole
/// installer next time if they are gone. A folder qualifies only if everything in it is such a file, so an app that
/// keeps anything else in a folder with that name is never offered.
/// </summary>
public sealed class UpdaterCacheProvider(string? localAppData = null) : IArtifactLocationProvider
{
    public const string IdPrefix = "updater-cache:";

    public IReadOnlyList<ArtifactLocation> GetLocations()
    {
        var root = localAppData ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        List<DirectoryInfo> folders;
        try
        {
            if (!Directory.Exists(root)) return [];
            folders = new DirectoryInfo(root).EnumerateDirectories("*-updater")
                .Where(d => (d.Attributes & FileAttributes.ReparsePoint) == 0).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }

        return folders.Where(OnlyInstallers)
            .Select(d =>
            {
                var app = d.Name[..^"-updater".Length];
                return new ArtifactLocation(IdPrefix + app.ToLowerInvariant(), $"Update installers ({app})",
                    ArtifactCategory.PackageCache, d.FullName, CleanupCommand: null, RegeneratesAutomatically: true);
            })
            .ToList();
    }

    /// <summary>Only installer files, their block maps and update notes, here or in "pending"; at least one installer.</summary>
    internal static bool OnlyInstallers(DirectoryInfo folder)
    {
        try
        {
            var installers = 0;
            foreach (var entry in folder.EnumerateFileSystemInfos("*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 }))
            {
                if (entry is DirectoryInfo sub)
                {
                    if ((sub.Attributes & FileAttributes.ReparsePoint) != 0) return false;
                    if (!sub.Name.Equals("pending", StringComparison.OrdinalIgnoreCase)) return false;
                    continue;
                }
                var name = entry.Name;
                if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) installers++;
                else if (!name.EndsWith(".blockmap", StringComparison.OrdinalIgnoreCase) &&
                         !name.Equals("update-info.json", StringComparison.OrdinalIgnoreCase))
                    return false;
            }
            return installers > 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }
}
