using DevStorage.Core.Analysis;
using DevStorage.Core.Scanning;

namespace DevStorage.Tests;

/// <summary>JetBrains version folders: left behind only when a newer version of the same IDE exists and it sat unused 30 days.</summary>
public sealed class JetBrainsLeftoverTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "jetbrains-" + Guid.NewGuid().ToString("N"));
    private static readonly DateTime Now = DateTime.UtcNow;

    public void Dispose() { try { Directory.Delete(_root, true); } catch (IOException) { } }

    private string Version(string name, int daysAgo)
    {
        var dir = Path.Combine(_root, name);
        Directory.CreateDirectory(Path.Combine(dir, "caches"));
        var file = Path.Combine(dir, "caches", "index.dat");
        File.WriteAllText(file, "x");
        var when = Now.AddDays(-daysAgo);
        File.SetLastWriteTimeUtc(file, when);
        Directory.SetLastWriteTimeUtc(Path.Combine(dir, "caches"), when);
        Directory.SetLastWriteTimeUtc(dir, when);
        return dir;
    }

    private IReadOnlyList<ExtensionLeftover> Find() => EditorExtensionLeftovers.Find(editors: [], sizer: new DirectorySizer(), nowUtc: Now, jetBrainsFolder: _root);

    [Fact]
    public void An_old_version_replaced_by_a_newer_one_and_unused_for_30_days_is_left_behind()
    {
        var old = Version("PyCharm2024.3", 60);
        Version("PyCharm2025.1", 1);
        var found = Assert.Single(Find());
        Assert.Equal("JetBrains", found.Editor);
        Assert.Equal(old, found.Path);
        Assert.True(EditorExtensionLeftovers.IsLeftover(old, editors: [], nowUtc: Now, jetBrainsFolder: _root));
    }

    [Fact]
    public void The_newest_version_a_recently_used_old_one_and_other_folders_stay()
    {
        Version("Rider2024.2", 60);      // only version of Rider: in use
        Version("IntelliJIdea2024.3", 5); // older, but used 5 days ago
        Version("IntelliJIdea2025.1", 1);
        Version("Toolbox", 400);          // not a version folder
        Assert.Empty(Find());
    }

    [Fact]
    public void Versions_compare_by_number_not_text()
    {
        var old = Version("WebStorm2024.9", 90);
        Version("WebStorm2024.10", 2);
        Assert.Equal(old, Assert.Single(Find()).Path);
    }
}
