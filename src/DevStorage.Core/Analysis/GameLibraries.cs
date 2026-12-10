using System.Globalization;
using System.Text;
using System.Text.Json;
using DevStorage.Core.Scanning;

namespace DevStorage.Core.Analysis;

public enum GameStore { Steam, Epic, Xbox }

/// <summary>
/// One installed game. <see cref="RemoveRoute"/> is the launcher's own way to uninstall it
/// (a steam:// link, or the launcher's screen named in <see cref="RemoveHow"/>); this app never
/// deletes a game's folder, because the launcher would then think it is still installed.
/// </summary>
public sealed record InstalledGame(
    GameStore Store, string Name, string InstallPath, long Bytes, DateTime? LastPlayedUtc,
    string? RemoveRoute, string RemoveHow);

/// <summary>
/// Steam, Epic Games and Xbox (Microsoft Store) games, read from each launcher's own records:
/// Steam's libraryfolders.vdf and appmanifest_*.acf, Epic's Manifests\*.item. Xbox games in
/// \XboxGames are measured by folder listings. Files are read without changing their "last
/// opened" dates; nothing is written.
/// </summary>
public static class GameLibraries
{
    public static IReadOnlyList<InstalledGame> Find(string? steamRoot = null, string? epicManifests = null, IReadOnlyList<string>? xboxRoots = null)
    {
        var games = new List<InstalledGame>();
        steamRoot ??= DefaultSteamRoot();
        epicManifests ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Epic", "EpicGamesLauncher", "Data", "Manifests");
        xboxRoots ??= DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady)
            .Select(d => Path.Combine(d.RootDirectory.FullName, "XboxGames")).ToList();

        if (steamRoot is not null) games.AddRange(Steam(steamRoot));
        games.AddRange(Epic(epicManifests));
        foreach (var root in xboxRoots) games.AddRange(Xbox(root));
        return games.OrderByDescending(g => g.Bytes).ToList();
    }

    private static string? DefaultSteamRoot()
    {
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
            if (key?.GetValue("SteamPath") is string p && Directory.Exists(p)) return Path.GetFullPath(p);
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
        var guess = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Steam");
        return Directory.Exists(guess) ? guess : null;
    }

    // ---- Steam ----

    public static IEnumerable<InstalledGame> Steam(string steamRoot)
    {
        var libraries = new List<string> { steamRoot };
        var vdf = Path.Combine(steamRoot, "steamapps", "libraryfolders.vdf");
        if (File.Exists(vdf) && ReadText(vdf) is { } text)
            libraries.AddRange(Vdf.ValuesOf(text, "path").Select(p => p.Replace(@"\\", @"\")));

        foreach (var library in libraries.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var apps = Path.Combine(library, "steamapps");
            if (!Directory.Exists(apps)) continue;
            foreach (var manifest in SafeFiles(apps, "appmanifest_*.acf"))
            {
                if (ReadText(manifest) is not { } acf) continue;
                var values = Vdf.Flat(acf);
                if (!values.TryGetValue("appid", out var id) || !values.TryGetValue("name", out var name)) continue;
                long.TryParse(values.GetValueOrDefault("SizeOnDisk"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var size);
                DateTime? played = long.TryParse(values.GetValueOrDefault("LastPlayed"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var t) && t > 0
                    ? DateTimeOffset.FromUnixTimeSeconds(t).UtcDateTime : null;
                var dir = Path.Combine(apps, "common", values.GetValueOrDefault("installdir") ?? name);
                yield return new InstalledGame(GameStore.Steam, name, dir, size, played,
                    $"steam://uninstall/{id}", "Steam");
            }
        }
    }

    // ---- Epic Games ----

    public static IEnumerable<InstalledGame> Epic(string manifests)
    {
        if (!Directory.Exists(manifests)) yield break;
        foreach (var item in SafeFiles(manifests, "*.item"))
        {
            if (ReadText(item) is not { } json) continue;
            InstalledGame? game = null;
            try
            {
                using var doc = JsonDocument.Parse(json);
                var r = doc.RootElement;
                // Add-ons and engine pieces carry no display of their own in the launcher's library.
                if (r.TryGetProperty("bIsApplication", out var isApp) && isApp.ValueKind == JsonValueKind.False) continue;
                var name = r.TryGetProperty("DisplayName", out var n) ? n.GetString() : null;
                var location = r.TryGetProperty("InstallLocation", out var l) ? l.GetString() : null;
                var size = r.TryGetProperty("InstallSize", out var s) && s.TryGetInt64(out var b) ? b : 0;
                if (name is not null && location is not null)
                    game = new InstalledGame(GameStore.Epic, name, location, size, null, null, "Epic Games Launcher");
            }
            catch (JsonException) { }
            if (game is not null) yield return game;
        }
    }

    // ---- Xbox (Microsoft Store) ----

    public static IEnumerable<InstalledGame> Xbox(string root)
    {
        if (!Directory.Exists(root)) yield break;
        // GameSave holds saves, not a game.
        foreach (var folder in SafeDirectories(root).Where(f => !Path.GetFileName(f).Equals("GameSave", StringComparison.OrdinalIgnoreCase)))
        {
            var bytes = FolderBytes(folder);
            if (bytes <= 0) continue;
            yield return new InstalledGame(GameStore.Xbox, Path.GetFileName(folder), folder, bytes, null,
                "ms-settings:appsfeatures", "Xbox app");
        }
    }

    private static long FolderBytes(string folder)
    {
        long total = 0;
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint | CloudPlaceholder.Attributes };
        try { foreach (var f in new DirectoryInfo(folder).EnumerateFiles("*", options)) total += f.Length; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return total;
    }

    private static string? ReadText(string path)
    {
        try
        {
            using var stream = AccessTimePreservingFile.OpenRead(path);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            return reader.ReadToEnd();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    private static IEnumerable<string> SafeFiles(string dir, string pattern)
    {
        try { return Directory.GetFiles(dir, pattern); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    private static IEnumerable<string> SafeDirectories(string dir)
    {
        try { return Directory.GetDirectories(dir); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>Valve's KeyValues text ("key" "value" and { } blocks), read just enough for manifests.</summary>
    internal static class Vdf
    {
        private static IEnumerable<string> Tokens(string text)
        {
            for (var i = 0; i < text.Length; i++)
            {
                var c = text[i];
                if (c is '{' or '}') { yield return c.ToString(); continue; }
                if (c != '"') continue;
                var sb = new StringBuilder();
                for (i++; i < text.Length && text[i] != '"'; i++)
                {
                    if (text[i] == '\\' && i + 1 < text.Length) { sb.Append(text[i]); i++; }
                    sb.Append(text[i]);
                }
                yield return sb.ToString();
            }
        }

        /// <summary>Every value whose key is <paramref name="key"/>, at any depth.</summary>
        public static IEnumerable<string> ValuesOf(string text, string key)
        {
            var t = Tokens(text).ToList();
            for (var i = 0; i + 1 < t.Count; i++)
                if (t[i].Equals(key, StringComparison.OrdinalIgnoreCase) && t[i + 1] is not "{" and not "}")
                    yield return t[i + 1];
        }

        /// <summary>The first value of each key (top-level keys of a manifest win over nested ones).</summary>
        public static Dictionary<string, string> Flat(string text)
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var t = Tokens(text).ToList();
            for (var i = 0; i + 1 < t.Count; i++)
            {
                if (t[i] is "{" or "}" || t[i + 1] is "{" or "}") continue;
                map.TryAdd(t[i], t[i + 1]);
                i++;
            }
            return map;
        }
    }
}
