using DevStorage.Core.Locations;
using DevStorage.Core.Models;

namespace DevStorage.Tests;

/// <summary>Chromium app caches found by structure, on generated folders only.</summary>
public sealed class ChromiumAppCacheTests
{
    private const int Big = 6 << 20;   // over the 5 MB floor

    private static void ChromiumApp(SandboxDirectory box, string app, bool web = true, bool code = true, bool gpu = true, int size = Big)
    {
        box.CreateFile($@"{app}\Local State", 10);
        if (web) box.CreateFile($@"{app}\Cache\Cache_Data\data_1", size);
        if (code) box.CreateFile($@"{app}\Code Cache\js\abc", size);
        if (gpu) { box.CreateFile($@"{app}\GPUCache\index", 10); box.CreateFile($@"{app}\GPUCache\data_0", size); }
        box.CreateFile($@"{app}\IndexedDB\https_app\000003.log", size);      // app data: never offered
        box.CreateFile($@"{app}\Local Storage\leveldb\000005.ldb", size);
    }

    [Fact]
    public void Finds_the_caches_of_any_Chromium_app_and_nothing_else()
    {
        using var box = new SandboxDirectory();
        ChromiumApp(box, "Chatter");
        ChromiumApp(box, @"Vendor\Designer", code: false);                 // one level in, as Vendor\App
        ChromiumApp(box, @"com.example.notes\EBWebView", gpu: false);      // a WebView2 app

        // A folder merely named Cache, in an app that is not Chromium: never offered.
        box.CreateFile(@"NotChromium\Cache\saved-work.dat", Big);
        // Chromium layout missing (an app's own "Cache" with its own files): not offered.
        box.CreateFile(@"Odd\Local State", 10);
        box.CreateFile(@"Odd\Cache\my-notes.txt", Big);
        // Too small to be worth a row.
        ChromiumApp(box, "Tiny", size: 1000);

        var found = new ChromiumAppCacheProvider([], [box.Root]).GetLocations();

        var rows = found.Select(l => (l.DisplayName, ChromiumAppCacheProvider.KindOf(l.Id))).OrderBy(r => r.DisplayName).ThenBy(r => r.Item2).ToList();
        Assert.Equal(
        [
            ("Chatter", "code"), ("Chatter", "graphics"), ("Chatter", "web"),
            ("Example.notes", "code"), ("Example.notes", "web"),
            ("Vendor Designer", "graphics"), ("Vendor Designer", "web"),
        ], rows);
        Assert.All(found, l => Assert.True(l.RegeneratesAutomatically));
        Assert.DoesNotContain(found, l => l.PathTemplate.Contains("IndexedDB") || l.PathTemplate.Contains("Local Storage"));
    }

    [Fact]
    public void Every_browser_profile_has_its_caches_found_but_never_its_site_data()
    {
        using var box = new SandboxDirectory();
        var chrome = Path.Combine("Google", "Chrome", "User Data");
        box.CreateFile(Path.Combine(chrome, "Local State"), 10);
        foreach (var profile in new[] { "Default", "Profile 7" })
        {
            box.CreateFile(Path.Combine(chrome, profile, "Preferences"), 10);
            box.CreateFile(Path.Combine(chrome, profile, "Cache", "Cache_Data", "data_1"), Big);
            box.CreateFile(Path.Combine(chrome, profile, "Code Cache", "js", "abc"), Big);
            box.CreateFile(Path.Combine(chrome, profile, "Service Worker", "CacheStorage", "x", "y"), Big);   // site data
        }
        box.CreateFile(Path.Combine(chrome, "Crashpad", "Cache", "Cache_Data", "data_1"), Big);   // not a profile
        var knownDefault = new ArtifactLocation("chrome-cache", "Chrome cache", ArtifactCategory.PackageCache,
            Path.Combine(box.Root, chrome, "Default", "Cache"), RegeneratesAutomatically: true);

        var found = new ChromiumAppCacheProvider([knownDefault], [box.Root]).GetLocations();

        Assert.Equal(
            [("Chrome (Default)", "code"), ("Chrome (Profile 7)", "code"), ("Chrome (Profile 7)", "web")],
            found.Select(l => (l.DisplayName, ChromiumAppCacheProvider.KindOf(l.Id))).OrderBy(r => r.DisplayName).ThenBy(r => r.Item2));
        Assert.DoesNotContain(found, l => l.PathTemplate.Contains("Service Worker") || l.PathTemplate.Contains("Crashpad"));
    }

    [Fact]
    public void Opera_caches_are_found_in_the_local_folder_only_with_chromiums_layout()
    {
        using var box = new SandboxDirectory();
        box.CreateFile(Path.Combine("Opera Software", "Opera Stable", "Cache", "Cache_Data", "data_1"), Big);
        box.CreateFile(Path.Combine("Opera Software", "Opera GX Stable", "Code Cache", "js", "abc"), Big);
        box.CreateFile(Path.Combine("Opera Software", "Opera Stable", "GPUCache", "notes.txt"), Big);   // a folder named GPUCache is not enough

        var found = new ChromiumAppCacheProvider([], [box.Root]).GetLocations()
            .Select(l => (l.DisplayName, ChromiumAppCacheProvider.KindOf(l.Id))).OrderBy(x => x.DisplayName).ToList();

        Assert.Equal([("Opera", "web"), ("Opera GX", "code")], found);
    }

    [Fact]
    public void Profiles_are_shown_by_the_name_people_gave_them()
    {
        using var box = new SandboxDirectory();
        var chrome = Path.Combine("Google", "Chrome", "User Data");
        box.CreateFile(Path.Combine(chrome, "Local State"), 10);
        File.WriteAllText(Path.Combine(box.Root, chrome, "Local State"),
            """{"profile":{"info_cache":{"Default":{"name":"Personal"},"Profile 3":{"name":"Work"},"Profile 4":{"name":"Work"}}}}""");
        foreach (var profile in new[] { "Default", "Profile 3", "Profile 4", "Profile 9" })
        {
            box.CreateFile(Path.Combine(chrome, profile, "Preferences"), 10);
            box.CreateFile(Path.Combine(chrome, profile, "Code Cache", "js", "abc"), Big);
        }

        var names = new ChromiumAppCacheProvider([], [box.Root]).GetLocations().Select(l => l.DisplayName).OrderBy(n => n).ToList();

        Assert.Equal(["Chrome (Personal)", "Chrome (Profile 9)", "Chrome (Work, Profile 3)", "Chrome (Work, Profile 4)"], names);
    }

    [Fact]
    public void Browser_wide_shader_caches_update_downloads_and_crash_reports_are_found()
    {
        using var box = new SandboxDirectory();
        var edge = Path.Combine("Microsoft", "Edge", "User Data");
        box.CreateFile(Path.Combine(edge, "Local State"), 10);
        box.CreateFile(Path.Combine(edge, "GrShaderCache", "data_0"), Big);
        box.CreateFile(Path.Combine(edge, "old_ShaderCache_000", "data_0"), Big);
        box.CreateFile(Path.Combine(edge, "component_crx_cache", "a.crx"), Big);
        box.CreateFile(Path.Combine(edge, "Crashpad", "reports", "r.dmp"), Big);
        box.CreateFile(Path.Combine(edge, "Crashpad", "settings.dat"), Big);   // Crashpad's own settings: not offered
        box.CreateFile(Path.Combine(edge, "ShaderCache", "tiny"), 10);          // too small to list

        var found = new ChromiumAppCacheProvider([], [box.Root]).GetLocations();

        Assert.Equal(["crashes", "shaders", "shaders-gr", "updates"],
            found.Select(l => ChromiumAppCacheProvider.KindOf(l.Id)!).OrderBy(k => k));
        Assert.All(found, l => Assert.Equal("Edge", l.DisplayName));
        Assert.DoesNotContain(found, l => l.PathTemplate.EndsWith("Crashpad"));
    }

    [Fact]
    public void A_cache_the_fixed_table_already_covers_is_left_to_it()
    {
        using var box = new SandboxDirectory();
        ChromiumApp(box, "Chatter");
        var known = new ArtifactLocation("chatter-cache", "Chatter cache", ArtifactCategory.IdeCache,
            Path.Combine(box.Root, "Chatter", "Cache"), RegeneratesAutomatically: true);

        var found = new ChromiumAppCacheProvider([known], [box.Root]).GetLocations();

        Assert.Equal(["code", "graphics"], found.Select(l => ChromiumAppCacheProvider.KindOf(l.Id)).Order());
    }

    [Fact]
    public void An_app_whose_readme_asks_that_nothing_be_deleted_has_nothing_offered()
    {
        using var box = new SandboxDirectory();
        // As Claude's Claude-Data: the app one level in, the README at the top.
        ChromiumApp(box, @"Keeper-Data\keeper_abc123");
        File.WriteAllText(Path.Combine(box.Root, "Keeper-Data", "README.txt"),
            "This folder holds your data.\nDo not delete, move, or rename this folder or anything in it.");
        // A README that says nothing of the kind changes nothing.
        ChromiumApp(box, "Chatter");
        File.WriteAllText(Path.Combine(box.Root, "Chatter", "README.txt"), "Chatter keeps its cache here.");

        var found = new ChromiumAppCacheProvider([], [box.Root]).GetLocations();

        Assert.DoesNotContain(found, l => l.PathTemplate.Contains("Keeper-Data"));
        Assert.Contains(found, l => l.DisplayName == "Chatter");
    }

    [Fact]
    public void Ids_from_elsewhere_have_no_kind() => Assert.Null(ChromiumAppCacheProvider.KindOf("npm-cache"));
}
