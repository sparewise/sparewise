using DevStorage.Core.Analysis;

namespace DevStorage.Tests;

public sealed class BrowserDataTests
{
    [Fact]
    public void Installed_browsers_are_found_with_their_data_size_and_own_clearing_screen()
    {
        if (!OperatingSystem.IsWindows()) return;   // Windows install paths
        using var s = new SandboxDirectory();
        string pf = Path.Combine(s.Root, "pf"), pf86 = Path.Combine(s.Root, "pf86"),
               local = Path.Combine(s.Root, "local"), roaming = Path.Combine(s.Root, "roaming");
        s.CreateFile(@"pf/Google/Chrome/Application/chrome.exe", 10);
        s.CreateFile(@"local/Google/Chrome/User Data/Default/History", 3000);
        s.CreateFile(@"local/Google/Chrome/User Data/Default/Cache/data_1", 7000);
        s.CreateFile(@"pf/Mozilla Firefox/firefox.exe", 10);
        s.CreateFile(@"roaming/Mozilla/Firefox/Profiles/abc.default/places.sqlite", 2000);
        // Edge's data without Edge installed: not listed.
        s.CreateFile(@"local/Microsoft/Edge/User Data/Default/History", 5000);

        var browsers = BrowserData.Read(pf, pf86, local, roaming);

        Assert.Equal(["chrome", "firefox"], browsers.Select(b => b.Id));
        var chrome = browsers[0];
        Assert.Equal(10_000, chrome.DataBytes);
        Assert.Equal("chrome://settings/clearBrowserData", chrome.Arguments);
        Assert.EndsWith("chrome.exe", chrome.Program);
        Assert.Equal("about:preferences#privacy", browsers[1].Arguments);
    }

    [Fact]
    public void Reading_browser_data_changes_nothing()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var s = new SandboxDirectory();
        s.CreateFile(@"pf/Google/Chrome/Application/chrome.exe", 10);
        var cookies = s.CreateFile(@"local/Google/Chrome/User Data/Default/Network/Cookies", 4000);
        var old = new DateTime(2024, 2, 3, 4, 5, 6, DateTimeKind.Utc);
        File.SetLastAccessTimeUtc(cookies, old);

        BrowserData.Read(Path.Combine(s.Root, "pf"), "", Path.Combine(s.Root, "local"), Path.Combine(s.Root, "roaming"));

        Assert.True(File.Exists(cookies));
        Assert.Equal(old, File.GetLastAccessTimeUtc(cookies));
    }
}
