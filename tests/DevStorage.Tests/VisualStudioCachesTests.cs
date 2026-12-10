using DevStorage.Core.Analysis;

namespace DevStorage.Tests;

/// <summary>Visual Studio's ComponentModelCache: only that folder, only inside a version folder, from 20 MB.</summary>
public sealed class VisualStudioCachesTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "vs-" + Guid.NewGuid().ToString("N"));

    public void Dispose() { try { Directory.Delete(_root, true); } catch (IOException) { } }

    private string Folder(string version, string name, long bytes)
    {
        var dir = Path.Combine(_root, version, name);
        Directory.CreateDirectory(dir);
        using (var f = File.Create(Path.Combine(dir, "Microsoft.VisualStudio.Default.cache"))) f.SetLength(bytes);
        return dir;
    }

    [Fact]
    public void Each_version_cache_is_found_and_nothing_else()
    {
        var cache = Folder("17.0_1a2b3c4d", VisualStudioCaches.CacheName, 30_000_000);
        Folder("17.0_1a2b3c4d", "Extensions", 90_000_000);          // never offered
        Folder("BackupFiles", VisualStudioCaches.CacheName, 90_000_000); // not a version folder
        Folder("16.0_9f8e7d6cExp", VisualStudioCaches.CacheName, 1_000); // under 20 MB

        var found = Assert.Single(VisualStudioCaches.Find(_root));
        Assert.Equal(cache, found.Path);
        Assert.Equal("17.0_1a2b3c4d", found.Version);
        Assert.True(VisualStudioCaches.IsCache(cache, _root));
        Assert.False(VisualStudioCaches.IsCache(Path.Combine(_root, "17.0_1a2b3c4d", "Extensions"), _root));
    }
}
