using DevStorage.Core.Models;

namespace DevStorage.Core.Locations;

/// <summary>
/// The caches every Chromium-based desktop app keeps (Electron apps such as Discord, Slack, Teams,
/// Figma, Notion, VS Code and countless others): the web cache, the compiled-code cache and the
/// graphics caches. Chromium rebuilds each of them by itself when it is missing, so they are found
/// for any such app, not only the ones a list names.
///
/// Recognised by structure, never by name alone: the app folder must hold Chromium's own
/// "Local State" file, and each cache folder must contain Chromium's cache layout (an index with
/// data files, Cache_Data, or the js/wasm folders of the code cache). App data that is not a
/// cache (IndexedDB, Local Storage, Service Worker, Session Storage) is never included.
/// Folders an entry in the fixed table already covers are left to that entry.
/// </summary>
public sealed class ChromiumAppCacheProvider(IReadOnlyList<ArtifactLocation> known, IReadOnlyList<string>? roots = null) : IArtifactLocationProvider
{
    public const string IdPrefix = "chromium:";

    /// <summary>Offline website data of a browser profile: shown, never offered.</summary>
    public const string SiteDataPrefix = IdPrefix + "sitedata:";

    /// <summary>Website data is only worth a row when it is large.</summary>
    public const long SiteDataMinimumBytes = 500L << 20;

    /// <summary>Smaller caches are left out: dozens of half-megabyte rows would bury what matters.</summary>
    public const long MinimumBytes = 5L << 20;

    /// <summary>The cache folders Chromium rebuilds, and the kind each is shown as.</summary>
    public static readonly (string Folder, string Kind)[] CacheFolders =
    [
        ("Cache", "web"),
        ("Code Cache", "code"),
        ("GPUCache", "graphics"),
        ("DawnGraphiteCache", "shaders"),
        ("DawnWebGPUCache", "shaders-webgpu"),
        ("GrShaderCache", "shaders-gr"),
    ];

    /// <summary>Folders that hold no app's own Chromium data, or are covered elsewhere.</summary>
    private static readonly HashSet<string> Skip = new(StringComparer.OrdinalIgnoreCase)
        { "Packages", "Temp", "Microsoft", "Google", "BraveSoftware", "Mozilla", "npm-cache", "Programs" };

    public IReadOnlyList<ArtifactLocation> GetLocations()
    {
        var bases = roots ?? DefaultRoots();
        var resolver = new PathResolver();
        var knownPaths = known.Select(l => resolver.Resolve(l.PathTemplate)).OfType<string>().Select(Normalise).Where(p => p.Length > 0).ToList();
        var found = new List<ArtifactLocation>();

        foreach (var root in bases.Where(Directory.Exists))
        {
            foreach (var app in SafeDirs(root).Where(d => !Skip.Contains(Path.GetFileName(d)) && !AskedNotToTouch(d)))
            {
                // The app folder itself, or one level in for vendor folders (Vendor\App).
                foreach (var candidate in new[] { app }.Concat(SafeDirs(app)))
                {
                    if (!File.Exists(Path.Combine(candidate, "Local State"))) continue;
                    if (candidate != app && AskedNotToTouch(candidate)) continue;   // Vendor\App can ask too
                    var name = AppName(root, candidate);
                    foreach (var (folder, kind) in CacheFolders)
                    {
                        var path = Path.Combine(candidate, folder);
                        if (!IsChromiumCache(path, folder) || !AtLeast(path, MinimumBytes)) continue;
                        var normal = Normalise(path);
                        if (knownPaths.Any(k => normal.Equals(k, StringComparison.OrdinalIgnoreCase) ||
                                                normal.StartsWith(k + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
                                                k.StartsWith(normal + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))
                            continue;
                        found.Add(new ArtifactLocation(IdPrefix + kind + ":" + Normalise(path).ToLowerInvariant(), name,
                            ArtifactCategory.IdeCache, path, RegeneratesAutomatically: true));
                    }
                }
            }
        }
        foreach (var root in bases.Where(Directory.Exists))
            found.AddRange(BrowserProfileCaches(root, knownPaths));
        foreach (var root in bases.Where(Directory.Exists))
            found.AddRange(OperaCaches(root, knownPaths));
        foreach (var root in bases.Where(Directory.Exists))
            found.AddRange(StoreAppCaches(root, knownPaths));
        return found.DistinctBy(l => l.Id).ToList();
    }

    /// <summary>How deep under a Store app's LocalCache its WebView folder is looked for.</summary>
    private const int StoreWebViewDepth = 4;

    /// <summary>Store apps whose package name reads badly; any other shows the name part of its package.</summary>
    private static readonly Dictionary<string, string> StoreAppNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["WhatsAppDesktop"] = "WhatsApp", ["SpotifyMusic"] = "Spotify", ["MSTeams"] = "Teams",
        ["AmazonVideo.PrimeVideo"] = "Prime Video", ["Disney.37853FC22B2CE"] = "Disney+",
    };

    /// <summary>
    /// Microsoft Store apps built on WebView2 (WhatsApp, Clipchamp, Netflix and many more) keep the same Chromium
    /// folders inside their package, under Packages\(app)\LocalCache, out of reach of the passes above. The WebView
    /// folder is recognised by Chromium's own Local State file, its profiles by their Preferences file, and each cache
    /// by Chromium's cache layout. Only caches: site data, local storage and the app's own files are never included,
    /// and a folder a fixed entry already covers (new Teams) is left to that entry.
    /// </summary>
    private static IEnumerable<ArtifactLocation> StoreAppCaches(string root, List<string> knownPaths)
    {
        foreach (var package in SafeDirs(Path.Combine(root, "Packages")))
        {
            var localCache = Path.Combine(package, "LocalCache");
            if (!Directory.Exists(localCache)) continue;
            var app = StoreAppName(Path.GetFileName(package));

            foreach (var webView in FoldersWithLocalState(localCache, StoreWebViewDepth))
            {
                // Beside Local State: the browser-wide folders, and in apps that keep no profile folder (Electron in a
                // package, older WebView2) the caches themselves.
                var wide = BrowserWideFolders.Select(f => (Path: Path.Combine(webView, f.Folder), f.Kind, Name: app))
                    .Concat(CacheFolders.Select(f => (Path: Path.Combine(webView, f.Folder), f.Kind, Name: app)));
                var profiles = SafeDirs(webView).Where(d => File.Exists(Path.Combine(d, "Preferences")))
                    .SelectMany(profile => CacheFolders.Select(f => (Path: Path.Combine(profile, f.Folder), f.Kind,
                        Name: Path.GetFileName(profile).Equals("Default", StringComparison.OrdinalIgnoreCase) ? app : $"{app} ({Path.GetFileName(profile)})")));

                foreach (var (path, kind, name) in wide.Concat(profiles))
                {
                    var folder = Path.GetFileName(path);
                    var isCache = CacheFolders.Any(f => f.Folder == folder) ? IsChromiumCache(path, folder) : Directory.Exists(path);
                    if (!isCache || !AtLeast(path, MinimumBytes)) continue;
                    var normal = Normalise(path);
                    if (normal.Length == 0 || CoveredByKnown(normal, knownPaths)) continue;
                    yield return new ArtifactLocation(IdPrefix + kind + ":" + normal.ToLowerInvariant(), name,
                        ArtifactCategory.PackageCache, path, RegeneratesAutomatically: true);
                }
            }
        }
    }

    /// <summary>The same folder as a fixed entry, inside one, or holding one: left to that entry, never counted twice.</summary>
    private static bool CoveredByKnown(string normal, List<string> knownPaths) =>
        knownPaths.Any(k => normal.Equals(k, StringComparison.OrdinalIgnoreCase) ||
                            normal.StartsWith(k + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
                            k.StartsWith(normal + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));

    /// <summary>Folders holding Chromium's Local State file, at most this many levels down; links are not followed.</summary>
    private static IEnumerable<string> FoldersWithLocalState(string start, int depth)
    {
        var level = new List<string> { start };
        for (var i = 0; i < depth && level.Count > 0; i++)
        {
            var next = new List<string>();
            foreach (var dir in level)
                foreach (var child in SafeDirs(dir))
                {
                    if (IsLink(child)) continue;
                    if (File.Exists(Path.Combine(child, "Local State"))) yield return child;
                    else next.Add(child);
                }
            level = next;
        }
    }

    private static bool IsLink(string dir)
    {
        try { return new DirectoryInfo(dir).Attributes.HasFlag(FileAttributes.ReparsePoint); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return true; }
    }

    /// <summary>"5319275A.WhatsAppDesktop_cv1g1gvanyjgm" reads as WhatsApp: the name part, or a better known name.</summary>
    internal static string StoreAppName(string packageFolder)
    {
        var identity = packageFolder.Split('_')[0];
        if (StoreAppNames.TryGetValue(identity, out var known)) return known;
        var dot = identity.IndexOf('.');
        var name = dot >= 0 ? identity[(dot + 1)..] : identity;
        return StoreAppNames.TryGetValue(name, out known) ? known : name;
    }

    /// <summary>
    /// Opera keeps its settings (Local State) in the roaming folder but its caches in the local one, in a folder named
    /// after the edition, with one profile. Each folder still has to have Chromium's own cache layout to count.
    /// </summary>
    public static readonly (string Name, string Folder)[] OperaEditions =
    [
        ("Opera", Path.Combine("Opera Software", "Opera Stable")),
        ("Opera GX", Path.Combine("Opera Software", "Opera GX Stable")),
    ];

    private static IEnumerable<ArtifactLocation> OperaCaches(string root, List<string> knownPaths)
    {
        foreach (var (name, edition) in OperaEditions)
            foreach (var (folder, kind) in CacheFolders)
            {
                var path = Path.Combine(root, edition, folder);
                if (!IsChromiumCache(path, folder) || !AtLeast(path, MinimumBytes)) continue;
                var normal = Normalise(path);
                if (knownPaths.Any(k => normal.Equals(k, StringComparison.OrdinalIgnoreCase))) continue;
                yield return new ArtifactLocation(IdPrefix + kind + ":" + normal.ToLowerInvariant(), name,
                    ArtifactCategory.PackageCache, path, RegeneratesAutomatically: true);
            }
    }

    /// <summary>A browser's own folders next to its profiles, by exact name, and the kind each is shown as.</summary>
    public static readonly (string Folder, string Kind)[] BrowserWideFolders =
    [
        ("ShaderCache", "shaders"),
        ("GrShaderCache", "shaders-gr"),
        ("GraphiteDawnCache", "shaders"),
        ("GPUPersistentCache", "graphics"),
        ("component_crx_cache", "updates"),
        ("extensions_crx_cache", "updates"),
        (Path.Combine("Crashpad", "reports"), "crashes"),
    ];

    /// <summary>Browsers keep one folder per profile (Default, Profile 1, Profile 2...), each with its own caches.</summary>
    public static readonly (string Name, string UserData)[] Browsers =
    [
        ("Chrome", Path.Combine("Google", "Chrome", "User Data")),
        ("Edge", Path.Combine("Microsoft", "Edge", "User Data")),
        ("Brave", Path.Combine("BraveSoftware", "Brave-Browser", "User Data")),
        ("Vivaldi", Path.Combine("Vivaldi", "User Data")),
        // Widely used where Chrome is not the default: Russia, Vietnam, China.
        ("Yandex Browser", Path.Combine("Yandex", "YandexBrowser", "User Data")),
        ("Coc Coc", Path.Combine("CocCoc", "Browser", "User Data")),
        ("360 Extreme Explorer", Path.Combine("360Chrome", "Chrome", "User Data")),
    ];

    /// <summary>
    /// Every profile's caches, not only Default's: people with a work and a personal profile have
    /// caches in each. A profile is a folder with Chromium's own Preferences file; caches are checked
    /// for Chromium's cache layout as everywhere else. Site data (Service Worker, IndexedDB) is never included.
    /// </summary>
    private static IEnumerable<ArtifactLocation> BrowserProfileCaches(string root, List<string> knownPaths)
    {
        foreach (var (browser, userData) in Browsers)
        {
            var dir = Path.Combine(root, userData);
            if (!File.Exists(Path.Combine(dir, "Local State"))) continue;

            // Browser-wide folders beside the profiles: shader caches (and the old_ShaderCache_N left when
            // one is replaced), downloaded component and extension updates, and crash reports. All are
            // recreated or re-downloaded as needed; none holds the person's browsing data.
            var wide = BrowserWideFolders.Select(f => (Path: Path.Combine(dir, f.Folder), f.Kind))
                .Concat(SafeDirs(dir).Where(d => Path.GetFileName(d).StartsWith("old_ShaderCache", StringComparison.OrdinalIgnoreCase))
                    .Select(d => (Path: d, Kind: "shaders")));
            foreach (var (path, kind) in wide)
            {
                if (!Directory.Exists(path) || !AtLeast(path, MinimumBytes)) continue;
                var normal = Normalise(path);
                if (knownPaths.Any(k => normal.Equals(k, StringComparison.OrdinalIgnoreCase))) continue;
                yield return new ArtifactLocation(IdPrefix + kind + ":" + normal.ToLowerInvariant(), browser,
                    ArtifactCategory.PackageCache, path, RegeneratesAutomatically: true);
            }

            var profileNames = ProfileNames(dir);
            foreach (var profile in SafeDirs(dir).Where(d => File.Exists(Path.Combine(d, "Preferences"))))
            {
                var profileFolder = Path.GetFileName(profile);
                var name = $"{browser} ({(profileNames.TryGetValue(profileFolder, out var shown) ? shown : profileFolder)})";
                foreach (var (folder, kind) in CacheFolders)
                {
                    var path = Path.Combine(profile, folder);
                    if (!IsChromiumCache(path, folder) || !AtLeast(path, MinimumBytes)) continue;
                    var normal = Normalise(path);
                    if (knownPaths.Any(k => normal.Equals(k, StringComparison.OrdinalIgnoreCase))) continue;
                    yield return new ArtifactLocation(IdPrefix + kind + ":" + normal.ToLowerInvariant(), name,
                        ArtifactCategory.PackageCache, path, RegeneratesAutomatically: true);
                }

                // Offline data websites saved (Service Worker storage): one web app can keep gigabytes.
                // Site data, not a cache: it can sign the person out or lose offline work, so it is
                // shown with the browser's own route and never offered.
                var siteData = Path.Combine(profile, "Service Worker");
                if (Directory.Exists(Path.Combine(siteData, "CacheStorage")) && AtLeast(siteData, SiteDataMinimumBytes))
                    yield return new ArtifactLocation(SiteDataPrefix + Normalise(siteData).ToLowerInvariant(), name,
                        ArtifactCategory.PackageCache, siteData, RegeneratesAutomatically: false);
            }
        }
    }

    /// <summary>
    /// The names people gave their profiles ("Work", "Personal"), from the browser's own Local State file, by profile
    /// folder. A name two profiles share keeps the folder name too, so rows stay told apart. Empty when unreadable.
    /// </summary>
    internal static Dictionary<string, string> ProfileNames(string userData)
    {
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var stream = Scanning.AccessTimePreservingFile.OpenRead(Path.Combine(userData, "Local State"));
            using var doc = System.Text.Json.JsonDocument.Parse(stream);
            if (!doc.RootElement.TryGetProperty("profile", out var profile) ||
                !profile.TryGetProperty("info_cache", out var cache) || cache.ValueKind != System.Text.Json.JsonValueKind.Object)
                return names;
            foreach (var p in cache.EnumerateObject())
                if (p.Value.ValueKind == System.Text.Json.JsonValueKind.Object &&
                    p.Value.TryGetProperty("name", out var n) && n.GetString() is { Length: > 0 and <= 60 } text)
                    names[p.Name] = text.Trim();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { return names; }

        foreach (var shared in names.GroupBy(kv => kv.Value, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).SelectMany(g => g).ToList())
            names[shared.Key] = $"{shared.Value}, {shared.Key}";
        return names;
    }

    /// <summary>The kind encoded in a location id from this provider, or null for any other location.</summary>
    public static string? KindOf(string locationId) =>
        locationId.StartsWith(IdPrefix, StringComparison.Ordinal) ? locationId[IdPrefix.Length..].Split(':')[0] : null;

    /// <summary>
    /// The English name for the command line and agents: a Chromium entry's own name is only the app or browser
    /// profile ("Chrome (Work)"), so the kind is added ("Chrome (Work): offline website data"). The window words the
    /// same kinds in the reader's language (LocationRowViewModel). Other entries keep their name.
    /// </summary>
    public static string Describe(string locationId, string displayName) => KindOf(locationId) switch
    {
        null => displayName,
        "web" => $"{displayName}: web cache",
        "code" => $"{displayName}: code cache",
        "graphics" => $"{displayName}: graphics cache",
        "sitedata" => $"{displayName}: offline website data",
        "updates" => $"{displayName}: downloaded updates",
        "crashes" => $"{displayName}: crash reports",
        _ => $"{displayName}: shader cache"
    };

    /// <summary>Chromium's own cache layout inside the folder, so a folder merely named "Cache" never counts.</summary>
    internal static bool IsChromiumCache(string path, string folder)
    {
        if (!Directory.Exists(path)) return false;
        bool Has(string name) => File.Exists(Path.Combine(path, name)) || Directory.Exists(Path.Combine(path, name));
        bool BlockFiles(string dir) => File.Exists(Path.Combine(dir, "index")) && File.Exists(Path.Combine(dir, "data_0"));
        return folder switch
        {
            "Cache" => Has("Cache_Data") || BlockFiles(path),
            "Code Cache" => Has("js") || Has("wasm"),
            _ => BlockFiles(path)
        };
    }

    /// <summary>Whether the folder holds at least this many bytes; stops counting once it does.</summary>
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

    /// <summary>
    /// An app that leaves a README in its data folder saying not to delete anything there (Claude's Claude-Data does)
    /// has its own way to free space; nothing inside is offered, even folders that look like a cache.
    /// </summary>
    internal static bool AskedNotToTouch(string appFolder)
    {
        foreach (var name in new[] { "README.txt", "README.md", "README" })
        {
            try
            {
                var file = Path.Combine(appFolder, name);
                if (!File.Exists(file)) continue;
                // Opened so its last-access date stays as it was, as every other read in the scan does.
                using var reader = new StreamReader(Scanning.AccessTimePreservingFile.OpenRead(file));
                var buffer = new char[4096];
                var text = new string(buffer, 0, reader.Read(buffer, 0, buffer.Length));
                if (text.Contains("do not delete", StringComparison.OrdinalIgnoreCase) ||
                    text.Contains("don't delete", StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return true; }
        }
        return false;
    }

    private static string AppName(string root, string candidate)
    {
        var relative = Path.GetRelativePath(root, candidate);
        // WebView2 apps keep their data in an EBWebView folder; reverse-domain folders (com.vendor.app) drop the prefix.
        var parts = relative.Split(Path.DirectorySeparatorChar).Where(x => !x.Equals("EBWebView", StringComparison.OrdinalIgnoreCase)).ToList();
        var name = string.Join(" ", parts);
        if (name.StartsWith("com.", StringComparison.OrdinalIgnoreCase)) name = name[4..];
        return name.Length > 0 ? char.ToUpperInvariant(name[0]) + name[1..] : name;
    }

    private static IReadOnlyList<string> DefaultRoots() =>
        OperatingSystem.IsWindows()
            ? [Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
               Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)]
            : [];

    private static IEnumerable<string> SafeDirs(string dir)
    {
        try { return Directory.GetDirectories(dir); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    private static string Normalise(string path)
    {
        try { return Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return ""; }
    }
}
