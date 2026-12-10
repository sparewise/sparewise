using DevStorage.Core.Models;

namespace DevStorage.Core.Locations;

/// <summary>
/// The web cache of every Firefox-family app (Firefox, Thunderbird, Zen, LibreWolf, Waterfox,
/// Floorp and others built on Mozilla's engine). These apps keep the profile itself (bookmarks,
/// passwords, mail) in the roaming folder and only disposable data in the local one, where the
/// cache lives at Profiles\NAME\cache2. The app downloads it again as pages are visited.
///
/// Recognised by structure: a local Profiles folder whose profile holds Mozilla's cache layout
/// (cache2 with its entries folder). Only cache2 is offered, never the profile.
/// </summary>
public sealed class GeckoAppCacheProvider(IReadOnlyList<string>? localRoots = null) : IArtifactLocationProvider
{
    public const string IdPrefix = "gecko:";

    public IReadOnlyList<ArtifactLocation> GetLocations()
    {
        var found = new List<ArtifactLocation>();
        foreach (var root in (localRoots ?? DefaultRoots()).Where(Directory.Exists))
        {
            foreach (var app in SafeDirs(root))
            {
                // Vendor\Profiles (Thunderbird) or Vendor\App\Profiles (Mozilla\Firefox).
                foreach (var candidate in new[] { app }.Concat(SafeDirs(app)))
                {
                    var profiles = Path.Combine(candidate, "Profiles");
                    if (!Directory.Exists(profiles)) continue;
                    var name = Path.GetFileName(candidate);
                    if (name.Length > 0) name = char.ToUpperInvariant(name[0]) + name[1..];
                    foreach (var profile in SafeDirs(profiles))
                    {
                        var cache = Path.Combine(profile, "cache2");
                        if (!Directory.Exists(Path.Combine(cache, "entries")) || !AtLeast(cache, ChromiumAppCacheProvider.MinimumBytes)) continue;
                        var profileName = Path.GetFileName(profile);
                        var dot = profileName.IndexOf('.');
                        var label = dot >= 0 && dot < profileName.Length - 1 ? profileName[(dot + 1)..] : profileName;
                        found.Add(new ArtifactLocation(IdPrefix + Path.GetFullPath(cache).ToLowerInvariant(),
                            $"{name} cache ({label})", ArtifactCategory.PackageCache, cache, RegeneratesAutomatically: true));
                    }
                }
            }
        }
        return found;
    }

    private static bool AtLeast(string path, long bytes)
    {
        long total = 0;
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        try
        {
            foreach (var file in new DirectoryInfo(path).EnumerateFiles("*", options))
                if ((total += file.Length) >= bytes) return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return false;
    }

    private static IReadOnlyList<string> DefaultRoots() =>
        OperatingSystem.IsWindows() ? [Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)] : [];

    private static IEnumerable<string> SafeDirs(string dir)
    {
        try { return Directory.GetDirectories(dir); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }
}
