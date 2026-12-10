using DevStorage.Core.Models;

namespace DevStorage.Core.Locations;

/// <summary>
/// Android Studio's caches, indexes and logs: one folder per version under %LocalAppData%\Google
/// (AndroidStudio2024.2, AndroidStudio2025.1, ...). An update leaves the older version's folder behind,
/// which is often the larger win. Listed, never removed: the newest folder is the one in use.
/// </summary>
public sealed class AndroidStudioCacheProvider(string? googleFolder = null) : IArtifactLocationProvider
{
    public const string IdPrefix = "android-studio:";

    public IReadOnlyList<ArtifactLocation> GetLocations()
    {
        var root = googleFolder ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Google");
        List<DirectoryInfo> versions;
        try
        {
            if (!Directory.Exists(root)) return [];
            versions = new DirectoryInfo(root).EnumerateDirectories("AndroidStudio*")
                .Where(d => (d.Attributes & FileAttributes.ReparsePoint) == 0)
                .OrderByDescending(d => d.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }

        return versions.Select((d, i) => new ArtifactLocation(IdPrefix + d.Name.ToLowerInvariant(),
                i == 0 ? $"Android Studio caches ({d.Name})" : $"Android Studio caches, older version ({d.Name})",
                ArtifactCategory.IdeCache, d.FullName, CleanupCommand: null, RegeneratesAutomatically: false))
            .ToList();
    }
}
