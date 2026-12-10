using DevStorage.Core.Scanning;

namespace DevStorage.Core.Analysis;

/// <summary>One browser build that Puppeteer or Playwright downloaded for automated tests.</summary>
public sealed record TestBrowser(string Tool, string Browser, string Version, string Path, long Bytes, bool Newest)
{
    /// <summary>How a project gets this build back if it still needs it: the tool downloads it again.</summary>
    public string GetBackCommand => Tool == "Puppeteer"
        ? $"npx @puppeteer/browsers install {Browser}@{Version}"
        : "npx playwright install";
}

/// <summary>
/// Browser builds for automated tests pile up: every Puppeteer or Playwright upgrade downloads a
/// new one (300-400 MB each) and keeps the old. The newest build of each browser is what current
/// projects use; older ones only serve projects still on an older Puppeteer or Playwright, which
/// can download it again with the install command. Report only: nothing is removed here.
/// </summary>
public static class TestBrowsers
{
    public static string PuppeteerRoot => System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cache", "puppeteer");
    public static string PlaywrightRoot => System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ms-playwright");

    /// <summary>
    /// Puppeteer: &lt;root&gt;\&lt;browser&gt;\&lt;platform&gt;-&lt;version&gt;. Playwright: &lt;root&gt;\&lt;browser&gt;-&lt;build&gt;.
    /// Pure over folder names and sizes, for tests.
    /// </summary>
    public static IReadOnlyList<TestBrowser> FromFolders(IEnumerable<(string Tool, string Browser, string Version, string Path, long Bytes)> found)
    {
        var list = found.ToList();
        return list
            .GroupBy(f => (f.Tool, f.Browser))
            .SelectMany(g =>
            {
                var newest = g.OrderByDescending(f => VersionKey(f.Version)).First().Version;
                return g.Select(f => new TestBrowser(f.Tool, f.Browser, f.Version, f.Path, f.Bytes, f.Version == newest));
            })
            .OrderBy(b => b.Tool).ThenBy(b => b.Browser).ThenByDescending(b => VersionKey(b.Version))
            .ToList();
    }

    /// <summary>"147.0.7727.56" or "1208" as comparable numbers.</summary>
    internal static Version VersionKey(string v) =>
        System.Version.TryParse(v.Contains('.') ? v : v + ".0", out var parsed) ? parsed : new Version(0, 0);

    public static async Task<IReadOnlyList<TestBrowser>> ListAsync(CancellationToken ct = default)
    {
        var found = new List<(string, string, string, string, long)>();
        var sizer = new DirectorySizer();
        foreach (var (tool, browser, version, path) in Folders())
        {
            var size = await sizer.MeasureAsync(path, ct);
            found.Add((tool, browser, version, path, size.SizeBytes));
        }
        return FromFolders(found);
    }

    private static IEnumerable<(string Tool, string Browser, string Version, string Path)> Folders()
    {
        if (Directory.Exists(PuppeteerRoot))
            foreach (var browserDir in SafeDirs(PuppeteerRoot))
                foreach (var build in SafeDirs(browserDir))
                {
                    var name = System.IO.Path.GetFileName(build);
                    var dash = name.IndexOf('-');
                    if (dash > 0) yield return ("Puppeteer", System.IO.Path.GetFileName(browserDir), name[(dash + 1)..], build);
                }
        if (Directory.Exists(PlaywrightRoot))
            foreach (var build in SafeDirs(PlaywrightRoot))
            {
                var name = System.IO.Path.GetFileName(build);
                var dash = name.LastIndexOf('-');
                if (dash > 0 && name[(dash + 1)..].All(char.IsDigit)) yield return ("Playwright", name[..dash], name[(dash + 1)..], build);
            }
    }

    private static IEnumerable<string> SafeDirs(string path)
    {
        try { return Directory.GetDirectories(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }
}
