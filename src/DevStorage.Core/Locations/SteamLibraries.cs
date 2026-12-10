using System.Text.RegularExpressions;
using DevStorage.Core.Models;

namespace DevStorage.Core.Locations;

/// <summary>
/// The shader cache of every Steam library, including libraries on other drives. Read from Steam's own
/// list (steamapps\libraryfolders.vdf, found through Steam's SteamPath registry value), never guessed.
/// Only shadercache is offered: Steam prepares those shaders again; games and saves are never listed.
/// The default Steam folder's cache is the fixed "steam-shadercache" location and is not repeated here.
/// </summary>
public sealed partial class SteamLibraryProvider(string? steamRoot = null) : IArtifactLocationProvider
{
    public const string IdPrefix = "steam-shadercache:";

    [GeneratedRegex("\"path\"\\s+\"([^\"]+)\"")]
    private static partial Regex LibraryPath();

    public IReadOnlyList<ArtifactLocation> GetLocations()
    {
        var root = steamRoot ?? DefaultSteamRoot();
        if (root is null) return [];
        var list = Path.Combine(root, "steamapps", "libraryfolders.vdf");
        string text;
        // Through the access-time-preserving reader, as every file this tool reads.
        try
        {
            if (!File.Exists(list)) return [];
            using var stream = Scanning.AccessTimePreservingFile.OpenRead(list);
            using var reader = new StreamReader(stream);
            text = reader.ReadToEnd();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }

        var fixedCache = Environment.ExpandEnvironmentVariables(
            KnownLocations.All.FirstOrDefault(l => l.Id == "steam-shadercache")?.PathTemplate ?? "");
        var found = new List<ArtifactLocation>();
        foreach (Match m in LibraryPath().Matches(text))
        {
            var library = m.Groups[1].Value.Replace(@"\\", @"\");
            var cache = Path.Combine(library, "steamapps", "shadercache");
            if (!Directory.Exists(cache) || SamePath(cache, fixedCache)) continue;
            var drive = Path.GetPathRoot(cache)?.TrimEnd('\\') ?? library;
            found.Add(new ArtifactLocation(IdPrefix + Path.GetFullPath(cache).ToLowerInvariant(),
                $"Steam shader cache ({drive})", ArtifactCategory.PackageCache, cache, RegeneratesAutomatically: true));
        }
        return found.DistinctBy(l => l.Id).ToList();
    }

    private static bool SamePath(string a, string b) =>
        b.Length > 0 && string.Equals(Path.GetFullPath(a).TrimEnd('\\'), Path.GetFullPath(b).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

    private static string? DefaultSteamRoot()
    {
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
            if (key?.GetValue("SteamPath") is string path && path.Length > 0) return path.Replace('/', '\\');
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
        var standard = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Steam");
        return Directory.Exists(standard) ? standard : null;
    }
}
