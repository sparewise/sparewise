using DevStorage.Core.Analysis;
using DevStorage.Core.Scanning;
using Xunit;

namespace DevStorage.Tests;

public sealed class EditorExtensionLeftoversTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "extleft-" + Guid.NewGuid().ToString("N"));
    private string Extensions => Path.Combine(_root, "ext");
    private string User => Path.Combine(_root, "user");
    private IReadOnlyList<EditorExtensionLeftovers.Editor> Editors => [new("VS Code", Extensions, User)];

    public void Dispose() { try { Directory.Delete(_root, true); } catch (IOException) { } }

    private string Folder(string name, int daysOld = 10)
    {
        var dir = Path.Combine(Extensions, name);
        Directory.CreateDirectory(dir);
        File.WriteAllBytes(Path.Combine(dir, "main.js"), new byte[4096]);
        Directory.SetLastWriteTimeUtc(dir, DateTime.UtcNow.AddDays(-daysOld));
        return dir;
    }

    private static string List(params string[] folders) =>
        "[" + string.Join(",", folders.Select(f => $"{{\"relativeLocation\":\"{f}\"}}")) + "]";

    [Fact]
    public void Folders_no_profile_lists_are_leftovers()
    {
        Folder("ms-python.python-2025.1.0");
        Folder("ms-python.python-2025.2.0");
        Folder("github.copilot-1.0.0");
        Folder(".2f0ac1fc-388b-4382-9ad8-7bef78535f60");
        Folder("esbenp.prettier-vscode-11.0.0", daysOld: 0);   // too recent: may be installing now
        File.WriteAllText(Path.Combine(Extensions, "extensions.json"), List("ms-python.python-2025.2.0"));
        Directory.CreateDirectory(Path.Combine(User, "profiles", "work"));
        File.WriteAllText(Path.Combine(User, "profiles", "work", "extensions.json"), List("github.copilot-1.0.0"));

        var found = EditorExtensionLeftovers.Find(Editors, new DirectorySizer());

        Assert.Equal(["ms-python.python-2025.1.0", ".2f0ac1fc-388b-4382-9ad8-7bef78535f60"], found.Select(f => f.Name).OrderBy(n => n.StartsWith('.')).ToArray());
        Assert.Single(found, f => f.Unfinished);
        Assert.True(EditorExtensionLeftovers.IsLeftover(Path.Combine(Extensions, "ms-python.python-2025.1.0"), Editors));
        Assert.False(EditorExtensionLeftovers.IsLeftover(Path.Combine(Extensions, "github.copilot-1.0.0"), Editors));
        Assert.False(EditorExtensionLeftovers.IsLeftover(Path.Combine(_root, "elsewhere"), Editors));
    }

    [Fact]
    public void Nothing_is_claimed_when_a_list_cannot_be_read()
    {
        Folder("ms-python.python-2025.1.0");
        File.WriteAllText(Path.Combine(Extensions, "extensions.json"), "not json");
        Assert.Empty(EditorExtensionLeftovers.Find(Editors, new DirectorySizer()));
    }

    [Fact]
    public void Nothing_is_claimed_without_the_editor_list()
    {
        Folder("ms-python.python-2025.1.0");
        Assert.Empty(EditorExtensionLeftovers.Find(Editors, new DirectorySizer()));
    }
}
