using DevStorage.Core.Analysis;

namespace DevStorage.Tests;

/// <summary>Editor workspace folders: a leftover only when its local project folder is gone; chats are never offered.</summary>
public sealed class EditorWorkspaceLeftoversTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "wsstore-" + Guid.NewGuid().ToString("N"));
    private static readonly DateTime Now = DateTime.UtcNow;

    public void Dispose() { try { Directory.Delete(_root, true); } catch (IOException) { } }

    private string Storage => Path.Combine(_root, "workspaceStorage");

    private string Workspace(string hash, string uri, bool chats = false, int daysOld = 60)
    {
        var dir = Path.Combine(Storage, hash);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "workspace.json"), $$"""{"folder":"{{uri}}"}""");
        File.WriteAllText(Path.Combine(dir, "state.vscdb"), "x");
        if (chats) Directory.CreateDirectory(Path.Combine(dir, "chatSessions"));
        Directory.SetLastWriteTimeUtc(dir, Now.AddDays(-daysOld));
        return dir;
    }

    private static string FileUri(string path) => new Uri(path).AbsoluteUri;

    [Fact]
    public void Only_folders_for_missing_local_projects_are_found_and_chats_are_never_removable()
    {
        var existing = Directory.CreateDirectory(Path.Combine(_root, "alive")).FullName;
        var gone = Path.Combine(_root, "deleted-project");
        var leftover = Workspace("a1", FileUri(gone));
        var withChats = Workspace("b2", FileUri(gone + "2"), chats: true);
        Workspace("c3", FileUri(existing));
        Workspace("d4", "vscode-remote://wsl+Ubuntu/home/me/app");     // remote: never judged
        Workspace("e5", FileUri(gone + "3"), daysOld: 1);              // too recent

        var found = EditorWorkspaceLeftovers.Find([("Cursor", Storage)], Now);

        Assert.Equal([leftover, withChats], found.Select(f => f.Path).OrderBy(p => p));
        Assert.True(EditorWorkspaceLeftovers.IsRemovable(leftover, Now));
        Assert.False(EditorWorkspaceLeftovers.IsRemovable(withChats, Now));
        Assert.True(found.Single(f => f.Path == withChats).HasChats);
    }
}
