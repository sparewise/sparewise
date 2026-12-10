using DevStorage.Core.Locations;

namespace DevStorage.Tests;

/// <summary>A Chromium entry's own name is only the app or profile ("Chrome (ai)"); the CLI and agents add what it is.</summary>
public class ChromiumDescribeTests
{
    [Theory]
    [InlineData("chromium:sitedata:c:\\x\\service worker", "Chrome (ai)", "Chrome (ai): offline website data")]
    [InlineData("chromium:web:c:\\x\\cache", "Slack", "Slack: web cache")]
    [InlineData("npm-cache", "npm cache", "npm cache")]
    public void AddsTheKindToChromiumNamesOnly(string id, string name, string expected) =>
        Assert.Equal(expected, ChromiumAppCacheProvider.Describe(id, name));
}
