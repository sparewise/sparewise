using DevStorage.Core.Locations;

namespace DevStorage.Tests;

/// <summary>Caches ordinary PCs fill (graphics drivers, iTunes, more browsers): only the cache folder, never its neighbours.</summary>
public sealed class MainstreamCacheTests
{
    [Fact]
    public void AMD_entries_are_the_four_shader_caches_and_never_the_settings_beside_them()
    {
        var amd = KnownLocations.All.Where(l => l.Id.StartsWith("amd-", StringComparison.Ordinal)).ToList();
        Assert.Equal(4, amd.Count);
        Assert.All(amd, l =>
        {
            Assert.True(l.RegeneratesAutomatically);
            Assert.Matches(@"^%LocalAppData%\\AMD\\(DxCache|DxcCache|VkCache|GLCache)$", l.PathTemplate);
        });
    }

    [Fact]
    public void ITunes_update_files_are_not_the_backups()
    {
        var ipsw = KnownLocations.All.Single(l => l.Id == "itunes-ipsw");
        var backups = KnownLocations.All.Single(l => l.Id == "iphone-backups-itunes");
        Assert.EndsWith(@"iPhone Software Updates", ipsw.PathTemplate);
        Assert.NotEqual(backups.PathTemplate, ipsw.PathTemplate);
        Assert.False(ipsw.PathTemplate.Contains("Backup", StringComparison.OrdinalIgnoreCase));
        var ipad = KnownLocations.All.Single(l => l.Id == "itunes-ipsw-ipad");
        Assert.EndsWith(@"iPad Software Updates", ipad.PathTemplate);
        Assert.NotEqual(backups.PathTemplate, ipad.PathTemplate);
        // iTunes from the Microsoft Store: the same two folders inside its package, never its backups.
        foreach (var id in new[] { "itunes-store-ipsw", "itunes-store-ipsw-ipad" })
        {
            var store = KnownLocations.All.Single(l => l.Id == id);
            Assert.Matches(@"\\Packages\\AppleInc\.iTunes_[^\\]+\\.*\\(iPhone|iPad) Software Updates$", store.PathTemplate);
            Assert.DoesNotContain("Backup", store.PathTemplate, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void Game_launcher_entries_are_only_web_pages_and_logs_never_games_saves_or_settings()
    {
        var ids = new[] { "epic-webcache", "epic-webcache-4147", "epic-webcache-4430", "epic-eos-cache", "epic-eos-code-cache", "epic-logs", "minecraft-webcache", "minecraft-logs", "intel-shadercache" };
        var entries = KnownLocations.All.Where(l => ids.Contains(l.Id)).ToList();
        Assert.Equal(ids.Length, entries.Count);
        Assert.All(entries, l =>
        {
            Assert.True(l.RegeneratesAutomatically);
            Assert.Matches(@"\\(webcache(_\d+)?|webcache2|Logs|logs|ShaderCache|Default\\Cache|Default\\Code Cache)$", l.PathTemplate);
            Assert.DoesNotMatch(@"(?i)\\(saves|Config|Data|screenshots|resourcepacks)\b", l.PathTemplate);
        });
    }

    [Fact]
    public void Acrobat_entries_never_reach_assistant_history_or_settings()
    {
        var ids = new[] { "acrobat-cache", "acrobat-thumbcache" };
        var entries = KnownLocations.All.Where(l => ids.Contains(l.Id)).ToList();
        Assert.Equal(ids.Length, entries.Count);
        Assert.All(entries, l =>
        {
            Assert.True(l.RegeneratesAutomatically);
            Assert.Matches(@"\\(Cache|ThumbCache)$", l.PathTemplate);
            Assert.DoesNotMatch(@"(?i)\\(Data|GenTech\w*|Security|Preferences)(\\|$)", l.PathTemplate);
        });
    }

    [Fact]
    public void LINE_is_shown_but_never_offered_because_old_chat_photos_may_exist_only_there()
    {
        var line = KnownLocations.All.Single(l => l.Id == "line-cache");
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        Assert.False(line.RegeneratesAutomatically);
        Assert.False(DevStorage.Core.Cleanup.CleanupSafety.Evaluate(line, Path.Combine(profile, "AppData", "Local", "LINE", "Cache")).CanDelete);
    }

    [Fact]
    public void Classic_Teams_is_only_its_three_caches_never_its_settings()
    {
        var classic = KnownLocations.All.Where(l => l.Id.StartsWith("teams-classic-", StringComparison.Ordinal)).ToList();
        Assert.Equal(3, classic.Count);
        Assert.All(classic, l => Assert.Matches(@"^%AppData%\\Microsoft\\Teams\\(Cache|Code Cache|GPUCache)$", l.PathTemplate));
    }

    [Theory]
    [InlineData("Yandex Browser")]
    [InlineData("Coc Coc")]
    [InlineData("360 Extreme Explorer")]
    public void More_browsers_are_read_profile_by_profile(string browser) =>
        Assert.Contains(ChromiumAppCacheProvider.Browsers, b => b.Name == browser && b.UserData.EndsWith("User Data", StringComparison.Ordinal));
}
