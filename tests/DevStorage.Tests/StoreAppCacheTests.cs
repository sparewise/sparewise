using DevStorage.Core.Locations;
using DevStorage.Core.Models;

namespace DevStorage.Tests;

/// <summary>
/// Microsoft Store apps built on WebView2 (WhatsApp, Clipchamp, Netflix...) keep Chromium caches inside their
/// package. Only Chromium's own cache layout counts; the app's data next to it never does.
/// </summary>
public sealed class StoreAppCacheTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("store-apps-").FullName;

    public void Dispose() { try { Directory.Delete(_root, true); } catch (IOException) { } }

    private string Make(params string[] parts)
    {
        var dir = Path.Combine([_root, .. parts]);
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void Sized(string file, long bytes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        using var f = File.Create(file);
        f.SetLength(bytes);
    }

    private string WebView(string package)
    {
        var webView = Make("Packages", package, "LocalCache", "EBWebView");
        File.WriteAllText(Path.Combine(webView, "Local State"), "{}");
        var profile = Make("Packages", package, "LocalCache", "EBWebView", "Default");
        File.WriteAllText(Path.Combine(profile, "Preferences"), "{}");
        Sized(Path.Combine(profile, "Cache", "Cache_Data", "data_1"), 8L << 20);
        Sized(Path.Combine(profile, "Service Worker", "CacheStorage", "x"), 900L << 20);   // site data
        Sized(Path.Combine(profile, "Local Storage", "leveldb", "000003.log"), 8L << 20);  // app data
        return webView;
    }

    [Fact]
    public void A_store_apps_web_cache_is_found_under_its_own_name_and_nothing_else_beside_it()
    {
        WebView("5319275A.WhatsAppDesktop_cv1g1gvanyjgm");

        var found = new ChromiumAppCacheProvider([], [_root]).GetLocations();

        var cache = Assert.Single(found);
        Assert.Equal("WhatsApp", cache.DisplayName);
        Assert.EndsWith(Path.Combine("Default", "Cache"), cache.PathTemplate);
        Assert.True(cache.RegeneratesAutomatically);
        Assert.DoesNotContain(found, l => l.PathTemplate.Contains("Service Worker") || l.PathTemplate.Contains("Local Storage"));
    }

    [Fact]
    public void A_store_app_a_fixed_entry_covers_is_left_to_that_entry()
    {
        var webView = WebView("MSTeams_8wekyb3d8bbwe");
        var teams = new ArtifactLocation("teams-cache", "Teams cache", ArtifactCategory.PackageCache, webView, RegeneratesAutomatically: true);

        Assert.Empty(new ChromiumAppCacheProvider([teams], [_root]).GetLocations());
    }

    [Fact]
    public void An_app_without_profile_folders_keeps_its_cache_beside_Local_State_and_it_is_found()
    {
        var root = Make("Packages", "Vendor.Chat_abc", "LocalCache", "Roaming", "Chat");
        File.WriteAllText(Path.Combine(root, "Local State"), "{}");
        Sized(Path.Combine(root, "Code Cache", "js", "index"), 7L << 20);
        Sized(Path.Combine(root, "IndexedDB", "x.leveldb", "000005.ldb"), 7L << 20);   // app data

        var cache = Assert.Single(new ChromiumAppCacheProvider([], [_root]).GetLocations());
        Assert.EndsWith("Code Cache", cache.PathTemplate);
        Assert.Equal("Chat", cache.DisplayName);
    }

    [Fact]
    public void A_folder_merely_named_Cache_does_not_count()
    {
        var webView = Make("Packages", "Some.App_123", "LocalCache", "EBWebView");
        File.WriteAllText(Path.Combine(webView, "Local State"), "{}");
        var profile = Make("Packages", "Some.App_123", "LocalCache", "EBWebView", "Default");
        File.WriteAllText(Path.Combine(profile, "Preferences"), "{}");
        Sized(Path.Combine(profile, "Cache", "my-notes.db"), 8L << 20);   // not Chromium's layout

        Assert.Empty(new ChromiumAppCacheProvider([], [_root]).GetLocations());
    }

    [Theory]
    [InlineData("5319275A.WhatsAppDesktop_cv1g1gvanyjgm", "WhatsApp")]
    [InlineData("Clipchamp.Clipchamp_yxz26nhyzhsrt", "Clipchamp")]
    [InlineData("4DF9E0F8.Netflix_mcm4njqhnhss8", "Netflix")]
    [InlineData("MSTeams_8wekyb3d8bbwe", "Teams")]
    public void Store_apps_read_by_their_name(string package, string name) =>
        Assert.Equal(name, ChromiumAppCacheProvider.StoreAppName(package));
}
