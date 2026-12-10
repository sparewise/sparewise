using DevStorage.Core.Locations;
using Xunit;

namespace DevStorage.Tests;

public sealed class GeckoAppCacheTests
{
    [Fact]
    public void Only_the_cache_of_each_Firefox_family_profile_is_found_never_the_profile()
    {
        using var box = new SandboxDirectory();
        var big = (int)ChromiumAppCacheProvider.MinimumBytes + 1;
        box.CreateFile(@"Mozilla\Firefox\Profiles\ab12cd.default-release\cache2\entries\0A1B", big);
        box.CreateFile(@"Thunderbird\Profiles\xy99.default\cache2\entries\FF00", big);
        box.CreateFile(@"Thunderbird\Profiles\xy99.default\cache2\doomed\x", 10);
        box.CreateFile(@"Zen\Profiles\small.default\cache2\entries\1", 1000);             // too small
        box.CreateFile(@"Other\Profiles\p.default\cache2\notmozilla.bin", big);            // no entries folder
        box.CreateFile(@"Mozilla\Firefox\Profiles\ab12cd.default-release\startupCache\s", big);

        var found = new GeckoAppCacheProvider([box.Root]).GetLocations();

        Assert.Equal(["Firefox cache (default-release)", "Thunderbird cache (default)"], found.Select(l => l.DisplayName).Order());
        Assert.All(found, l => Assert.True(l.RegeneratesAutomatically));
        Assert.All(found, l => Assert.EndsWith("cache2", l.PathTemplate));
    }
}
