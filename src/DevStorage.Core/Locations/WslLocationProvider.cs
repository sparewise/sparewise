using System.Runtime.Versioning;
using DevStorage.Core.Models;
using Microsoft.Win32;

namespace DevStorage.Core.Locations;

/// <summary>Supplies locations that can only be known at runtime.</summary>
public interface IArtifactLocationProvider
{
    IReadOnlyList<ArtifactLocation> GetLocations();
}

/// <summary>The fixed table in <see cref="KnownLocations"/>.</summary>
public sealed class StaticLocationProvider : IArtifactLocationProvider
{
    public IReadOnlyList<ArtifactLocation> GetLocations() => KnownLocations.All;
}

/// <summary>
/// Discovers real WSL distributions from the registry.
///
/// Replaces a static %LocalAppData%\Packages entry that was badly wrong: that
/// folder holds every Microsoft Store app's data, so the app reported 12 GB of
/// unrelated Store data under the label "WSL virtual disks". Each distribution
/// registers its own BasePath under Lxss, which is the only authoritative
/// source, so that is what this reads.
/// </summary>
public sealed class WslLocationProvider : IArtifactLocationProvider
{
    private const string LxssKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Lxss";

    /// <summary>
    /// Docker Desktop registers its own WSL distributions, and those live under
    /// the Docker location already. Reporting them here too would double-count.
    /// </summary>
    private static readonly string[] ExcludedDistros = ["docker-desktop", "docker-desktop-data"];

    public IReadOnlyList<ArtifactLocation> GetLocations()
    {
        if (!OperatingSystem.IsWindows()) return [];

        var locations = new List<ArtifactLocation>();

        try
        {
            using var lxss = Registry.CurrentUser.OpenSubKey(LxssKey);
            if (lxss is null) return [];

            foreach (var distroId in lxss.GetSubKeyNames())
            {
                using var distro = lxss.OpenSubKey(distroId);
                if (distro is null) continue;

                var name = distro.GetValue("DistributionName") as string;
                var basePath = distro.GetValue("BasePath") as string;

                if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(basePath)) continue;
                if (ExcludedDistros.Contains(name, StringComparer.OrdinalIgnoreCase)) continue;

                locations.Add(new ArtifactLocation(
                    Id: "wsl-" + name.ToLowerInvariant(),
                    DisplayName: $"WSL: {name}",
                    Category: ArtifactCategory.Containers,
                    PathTemplate: Normalise(basePath),

                    // A virtual disk is not a cache. Shrinking one is a distinct
                    // operation from deleting files, and deleting it destroys the
                    // whole Linux filesystem, so no command is offered.
                    CleanupCommand: null,
                    RegeneratesAutomatically: false,
                    DocsUrl: "https://learn.microsoft.com/windows/wsl/disk-space"));
            }
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            // An unreadable registry key means no WSL rows, not a failed scan.
            return [];
        }

        return locations;
    }

    /// <summary>BasePath values carry the \\?\ extended-length prefix.</summary>
    private static string Normalise(string path) =>
        path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path[4..] : path;
}

/// <summary>Merges providers, keeping the first definition of any duplicate id.</summary>
public sealed class CompositeLocationProvider : IArtifactLocationProvider
{
    private readonly IReadOnlyList<IArtifactLocationProvider> _providers;

    public CompositeLocationProvider(params IArtifactLocationProvider[] providers)
        => _providers = providers;

    public static CompositeLocationProvider Default => new(
        new StaticLocationProvider(),
        new WslLocationProvider(),
        new ChromiumAppCacheProvider(KnownLocations.All),
        new GeckoAppCacheProvider(),
        new SteamLibraryProvider(),
        new ImageAiInstallProvider(),
        new AndroidStudioCacheProvider(),
        new UpdaterCacheProvider());

    public IReadOnlyList<ArtifactLocation> GetLocations() =>
        _providers
            .SelectMany(provider => provider.GetLocations())
            .GroupBy(location => location.Id, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First())
            .ToList();
}
