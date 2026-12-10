using DevStorage.Core.Analysis;

namespace DevStorage.Tests;

/// <summary>Browser profiles generated here, laid out as Chrome and Edge lay them out.</summary>
public sealed class BrowserExtensionsTests
{
    private const string Id1 = "aaaabbbbccccddddeeeeffffgggghhhh";
    private const string Id2 = "iiiijjjjkkkkllllmmmmnnnnoooopppp";

    private static void Write(SandboxDirectory s, string relative, string text)
    {
        var full = Path.Combine(s.Root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text);
    }

    [Fact]
    public void Extensions_are_named_from_their_manifest_and_every_kept_version_counts()
    {
        using var s = new SandboxDirectory();
        Write(s, $@"Edge\Default\Extensions\{Id1}\1.0_0\manifest.json", """{ "name": "Ad Blocker", "version": "1.0" }""");
        s.CreateFile($@"Edge\Default\Extensions\{Id1}\1.0_0\big.js", 3000);
        Write(s, $@"Edge\Default\Extensions\{Id1}\1.1_0\manifest.json", """{ "name": "Ad Blocker", "version": "1.1" }""");
        s.CreateFile($@"Edge\Default\Extensions\{Id1}\1.1_0\big.js", 3000);
        Write(s, $@"Edge\Profile 1\Extensions\{Id2}\2.0_0\manifest.json", """{ "name": "__MSG_appName__", "version": "2.0", "default_locale": "en" }""");
        Write(s, $@"Edge\Profile 1\Extensions\{Id2}\2.0_0\_locales\en\messages.json", """{ "appName": { "message": "Password Helper" } }""");
        Write(s, @"Edge\Default\Extensions\Temp\manifest.json", "{}");   // not an extension id: left out

        var found = BrowserExtensions.Find([("Edge", Path.Combine(s.Root, "Edge"))]);

        Assert.Equal(2, found.Count);
        var blocker = found.Single(e => e.Id == Id1);
        Assert.Equal(("Ad Blocker", "Default", 2), (blocker.Name, blocker.Profile, blocker.VersionsKept));
        Assert.True(blocker.Bytes >= 6000);
        Assert.Equal(("Password Helper", "Profile 1"), (found.Single(e => e.Id == Id2).Name, found.Single(e => e.Id == Id2).Profile));
    }

    [Fact]
    public void A_missing_browser_or_broken_manifest_is_skipped() =>
        Assert.Empty(BrowserExtensions.Find([("Chrome", Path.Combine(Path.GetTempPath(), "ds-no-chrome-" + Guid.NewGuid().ToString("N")))]));
}
