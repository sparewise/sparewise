using DevStorage.Core.Advice;
using DevStorage.Core.Models;

namespace DevStorage.Tests;

/// <summary>Before clearing: what comes back by downloading, and what is made again on this PC at no data cost.</summary>
public sealed class RedownloadTests
{
    [Theory]
    [InlineData("npm-cache", ArtifactCategory.PackageCache, false)]
    [InlineData("ollama-models", ArtifactCategory.AiModels, false)]
    [InlineData("vscode-extensions", ArtifactCategory.IdeCache, false)]
    [InlineData("go-build-cache", ArtifactCategory.PackageCache, true)]
    [InlineData("electron-builder-cache", ArtifactCategory.PackageCache, false)]
    [InlineData("directx-shader-cache", ArtifactCategory.PackageCache, true)]
    [InlineData("thumbnail-cache", ArtifactCategory.PackageCache, true)]
    [InlineData("jetbrains-cache", ArtifactCategory.IdeCache, true)]
    [InlineData("nvidia-dxcache", ArtifactCategory.PackageCache, true)]
    [InlineData("amd-glcache", ArtifactCategory.PackageCache, true)]
    [InlineData("amd-vkcache", ArtifactCategory.PackageCache, true)]
    [InlineData("acrobat-thumbcache", ArtifactCategory.PackageCache, true)]
    [InlineData("acrobat-cache", ArtifactCategory.PackageCache, true)]
    [InlineData("itunes-ipsw", ArtifactCategory.PackageCache, false)]
    [InlineData("epic-webcache", ArtifactCategory.PackageCache, false)]
    [InlineData("teams-classic-gpucache", ArtifactCategory.PackageCache, true)]
    [InlineData("teams-classic-code-cache", ArtifactCategory.PackageCache, true)]
    [InlineData("teams-classic-cache", ArtifactCategory.PackageCache, false)]
    [InlineData(@"chromium:web:c:\users\logan\appdata\local\app\default\cache", ArtifactCategory.PackageCache, false)]   // "log" in the path does not count
    [InlineData(@"chromium:code:c:\users\ana\appdata\local\app\default\code cache", ArtifactCategory.PackageCache, true)]
    [InlineData(@"chromium:graphics:c:\users\ana\appdata\local\app\gpucache", ArtifactCategory.PackageCache, true)]
    [InlineData(@"chromium:updates:c:\users\ana\appdata\local\app\component_crx_cache", ArtifactCategory.PackageCache, false)]
    public void Downloads_and_local_rebuilds_are_told_apart(string id, ArtifactCategory category, bool local) =>
        Assert.Equal(local, Redownload.IsBuiltLocally(id, category));

    [Fact]
    public void Only_downloaded_caches_count_toward_the_redownload()
    {
        var bytes = Redownload.AtMostBytes([
            ("npm-cache", ArtifactCategory.PackageCache, 3000),
            ("go-build-cache", ArtifactCategory.PackageCache, 5000),
            ("directx-shader-cache", ArtifactCategory.PackageCache, 1000)]);
        Assert.Equal(3000, bytes);
    }
}
