using DevStorage.Core.Locations;
using Xunit;

namespace DevStorage.Tests;

public sealed class UpdaterCacheTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "updater-" + Guid.NewGuid().ToString("N"));

    public void Dispose() { try { Directory.Delete(_root, true); } catch (IOException) { } }

    private string Make(string name, params string[] files)
    {
        var dir = Path.Combine(_root, name);
        foreach (var f in files)
        {
            var path = Path.Combine(dir, f);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, new byte[10]);
        }
        return dir;
    }

    [Fact]
    public void Offers_only_folders_holding_nothing_but_update_installers()
    {
        Make("jan-updater", "installer.exe");
        Make("antigravity-updater", "installer.exe", "current.blockmap", "pending/Antigravity-x64.exe", "pending/update-info.json");
        Make("tool-updater", "installer.exe", "settings.json");     // keeps something else: never offered
        Make("empty-updater", "current.blockmap");                  // no installer
        Make("Jan", "installer.exe");                               // not an updater folder

        var found = new UpdaterCacheProvider(_root).GetLocations();

        Assert.Equal(["updater-cache:antigravity", "updater-cache:jan"], found.Select(l => l.Id).OrderBy(i => i).ToArray());
        Assert.All(found, l => Assert.True(l.RegeneratesAutomatically));
        Assert.All(found, l => Assert.StartsWith(PlainLanguage.SafePrefix, PlainLanguage.For(l.Id)));
    }
}
