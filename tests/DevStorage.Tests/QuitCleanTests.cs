using DevStorage.Core.Engine;
using DevStorage.Core.Locations;
using DevStorage.Core.Models;
using DevStorage.Core.Scanning;
using Xunit;

namespace DevStorage.Tests;

public sealed class QuitCleanTests : IDisposable
{
    private readonly string _root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "AppData", "Local", "Temp", "quitclean-" + Guid.NewGuid().ToString("N"));

    public void Dispose() { try { Directory.Delete(_root, true); } catch (IOException) { } }

    private sealed class MapResolver(Dictionary<string, string> map) : IPathResolver
    {
        public string? Resolve(string template) => map.TryGetValue(template, out var p) ? p : null;
    }

    [Fact]
    public void An_editor_that_closed_has_only_its_rebuilding_caches_set_aside()
    {
        var cache = Path.Combine(_root, "Code", "Cache");
        var extensions = Path.Combine(_root, "extensions");
        var other = Path.Combine(_root, "Cursor", "Cache");
        foreach (var d in new[] { cache, extensions, other }) { Directory.CreateDirectory(d); File.WriteAllBytes(Path.Combine(d, "f.bin"), new byte[60 * 1024 * 1024]); }
        var locations = new List<ArtifactLocation>
        {
            new("vscode-cache", "VS Code cache", ArtifactCategory.IdeCache, "VSC", null, RegeneratesAutomatically: true),
            new("vscode-extensions", "VS Code extensions", ArtifactCategory.IdeCache, "EXT", null, RegeneratesAutomatically: false),
            new("cursor-cache", "Cursor cache", ArtifactCategory.IdeCache, "CUR", null, RegeneratesAutomatically: true),
        };
        var resolver = new MapResolver(new() { ["VSC"] = cache, ["EXT"] = extensions, ["CUR"] = other });

        var steps = QuitClean.Steps("Code", locations, resolver, new DirectorySizer());

        var step = Assert.Single(steps);
        Assert.Equal("vscode-cache", step.ItemId);
        Assert.Equal(ActionKind.Hold, step.Action);          // the undo window, never the Recycle Bin
        Assert.True(QuitClean.Verdict(locations, resolver)("vscode-cache", cache).CanDelete);
        Assert.False(QuitClean.Verdict(locations, resolver)("vscode-cache", other).CanDelete);   // a path that is not the location
    }

    [Fact]
    public void Small_caches_are_left_alone()
    {
        var cache = Path.Combine(_root, "Code", "Cache");
        Directory.CreateDirectory(cache);
        File.WriteAllBytes(Path.Combine(cache, "f.bin"), new byte[1024]);
        var locations = new List<ArtifactLocation> { new("vscode-cache", "VS Code cache", ArtifactCategory.IdeCache, "VSC", null, RegeneratesAutomatically: true) };
        Assert.Empty(QuitClean.Steps("Code", locations, new MapResolver(new() { ["VSC"] = cache }), new DirectorySizer()));
    }

    [Fact]
    public void Closed_editors_and_the_setting()
    {
        var before = new HashSet<string>(["Code", "Cursor"], StringComparer.OrdinalIgnoreCase);
        var now = new HashSet<string>(["Cursor"], StringComparer.OrdinalIgnoreCase);
        Assert.Equal(["Code"], QuitClean.Closed(before, now));

        var file = Path.Combine(_root, "quit-clean.json");
        Assert.False(QuitClean.IsOn(file));     // off unless turned on
        QuitClean.Set(true, file);
        Assert.True(QuitClean.IsOn(file));
        QuitClean.Set(false, file);
        Assert.False(QuitClean.IsOn(file));
    }
}
