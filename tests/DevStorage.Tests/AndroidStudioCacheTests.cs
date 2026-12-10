using DevStorage.Core.Locations;

namespace DevStorage.Tests;

public sealed class AndroidStudioCacheTests : IDisposable
{
    private readonly string _google = Path.Combine(Path.GetTempPath(), "google-" + Guid.NewGuid().ToString("N"));

    public AndroidStudioCacheTests() => Directory.CreateDirectory(_google);
    public void Dispose() { try { Directory.Delete(_google, true); } catch (IOException) { } }

    [Fact]
    public void Newest_version_is_current_and_older_ones_are_named_as_such()
    {
        Directory.CreateDirectory(Path.Combine(_google, "AndroidStudio2024.2"));
        Directory.CreateDirectory(Path.Combine(_google, "AndroidStudio2025.1"));
        Directory.CreateDirectory(Path.Combine(_google, "Chrome"));

        var found = new AndroidStudioCacheProvider(_google).GetLocations();

        Assert.Equal(2, found.Count);
        Assert.Equal("Android Studio caches (AndroidStudio2025.1)", found[0].DisplayName);
        Assert.Equal("Android Studio caches, older version (AndroidStudio2024.2)", found[1].DisplayName);
        Assert.All(found, l => Assert.False(l.RegeneratesAutomatically));
        Assert.All(found, l => Assert.NotNull(PlainLanguage.For(l.Id)));
        Assert.All(found, l => Assert.NotNull(UninstallRoutes.For(l.Id)));
    }

    [Fact]
    public void No_Google_folder_means_nothing_found()
        => Assert.Empty(new AndroidStudioCacheProvider(Path.Combine(_google, "missing")).GetLocations());
}
