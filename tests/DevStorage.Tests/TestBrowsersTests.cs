using DevStorage.Core.Analysis;

namespace DevStorage.Tests;

public sealed class TestBrowsersTests
{
    [Fact]
    public void Only_the_newest_build_of_each_browser_is_marked_newest()
    {
        var found = TestBrowsers.FromFolders([
            ("Puppeteer", "chrome", "121.0.6167.85", "p1", 300),
            ("Puppeteer", "chrome", "147.0.7727.56", "p2", 400),
            ("Puppeteer", "chrome", "139.0.7258.154", "p3", 350),
            ("Puppeteer", "chrome-headless-shell", "121.0.6167.85", "p4", 200),
            ("Playwright", "chromium", "1200", "w1", 380),
            ("Playwright", "chromium", "1208", "w2", 390),
            ("Playwright", "firefox", "1509", "w3", 300)]);

        Assert.Equal(["147.0.7727.56", "139.0.7258.154", "121.0.6167.85"],
            found.Where(b => b.Browser == "chrome").Select(b => b.Version));
        Assert.True(found.Single(b => b.Version == "147.0.7727.56").Newest);
        Assert.True(found.Single(b => b.Browser == "chrome-headless-shell").Newest);   // only one: newest
        Assert.True(found.Single(b => b.Version == "1208").Newest);
        Assert.False(found.Single(b => b.Version == "1200").Newest);
        Assert.Equal(300 + 350 + 380, found.Where(b => !b.Newest).Sum(b => b.Bytes));
    }

    [Fact]
    public void Each_build_says_how_to_get_it_back()
    {
        var b = TestBrowsers.FromFolders([("Puppeteer", "chrome", "121.0.6167.85", "p", 1)]).Single();
        Assert.Equal("npx @puppeteer/browsers install chrome@121.0.6167.85", b.GetBackCommand);
    }
}
