using System.Text.Json;
using DevStorage.Core.Scanning;

namespace DevStorage.Core.Analysis;

/// <summary>One editor workspace folder whose project folder no longer exists.</summary>
/// <param name="HasChats">It holds AI chat sessions: those exist only here, so it is shown but never offered.</param>
public sealed record WorkspaceLeftover(string Editor, string Path, string Project, long Bytes, bool HasChats);

/// <summary>
/// VS Code, Cursor and Windsurf keep one folder per opened project under User\workspaceStorage (state, local history,
/// AI chats), named by a hash; workspace.json inside says which project. When the project folder is gone, the
/// editor keeps its workspace folder forever. Only local projects (file://) are judged; remote, WSL and container
/// workspaces are never called leftovers. Untouched for 30 days, too. workspace.json is read without changing its dates.
/// </summary>
public static class EditorWorkspaceLeftovers
{
    public static readonly TimeSpan MinimumAge = TimeSpan.FromDays(30);

    public static IReadOnlyList<(string Editor, string Folder)> DefaultFolders()
    {
        var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        return
        [
            ("VS Code", System.IO.Path.Combine(roaming, "Code", "User", "workspaceStorage")),
            ("Cursor", System.IO.Path.Combine(roaming, "Cursor", "User", "workspaceStorage")),
            ("Windsurf", System.IO.Path.Combine(roaming, "Windsurf", "User", "workspaceStorage")),
        ];
    }

    public static IReadOnlyList<WorkspaceLeftover> Find(IReadOnlyList<(string Editor, string Folder)>? folders = null, DateTime? nowUtc = null)
    {
        var now = nowUtc ?? DateTime.UtcNow;
        var found = new List<WorkspaceLeftover>();
        foreach (var (editor, folder) in folders ?? DefaultFolders())
        {
            if (!Directory.Exists(folder)) continue;
            List<DirectoryInfo> dirs;
            try { dirs = new DirectoryInfo(folder).EnumerateDirectories().ToList(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            foreach (var d in dirs)
                if (Judge(d, now) is { } project)
                    found.Add(new WorkspaceLeftover(editor, d.FullName, project, Cleanup.FolderMover.SizeOf(d.FullName),
                        Directory.Exists(System.IO.Path.Combine(d.FullName, "chatSessions")) ||
                        Directory.Exists(System.IO.Path.Combine(d.FullName, "chatEditingSessions"))));
        }
        return found.OrderByDescending(w => w.Bytes).ToList();
    }

    /// <summary>Checked again just before removal: still a leftover, and without chats.</summary>
    public static bool IsRemovable(string path, DateTime? nowUtc = null)
    {
        var d = new DirectoryInfo(System.IO.Path.GetFullPath(path).TrimEnd('\\', '/'));
        if (!d.Exists || !string.Equals(d.Parent?.Name, "workspaceStorage", StringComparison.OrdinalIgnoreCase)) return false;
        if (Directory.Exists(System.IO.Path.Combine(d.FullName, "chatSessions")) ||
            Directory.Exists(System.IO.Path.Combine(d.FullName, "chatEditingSessions"))) return false;
        return Judge(d, nowUtc ?? DateTime.UtcNow) is not null;
    }

    /// <summary>The missing local project this workspace folder was for; null when it is not a leftover.</summary>
    private static string? Judge(DirectoryInfo d, DateTime now)
    {
        if ((d.Attributes & FileAttributes.ReparsePoint) != 0 || now - d.LastWriteTimeUtc < MinimumAge) return null;
        var json = System.IO.Path.Combine(d.FullName, "workspace.json");
        if (!File.Exists(json)) return null;
        try
        {
            using var stream = AccessTimePreservingFile.OpenRead(json);
            using var doc = JsonDocument.Parse(stream);
            var uri = doc.RootElement.TryGetProperty("folder", out var f) ? f.GetString()
                : doc.RootElement.TryGetProperty("workspace", out var w) ? w.GetString() : null;
            if (uri is null || !uri.StartsWith("file:///", StringComparison.OrdinalIgnoreCase)) return null;
            var local = new Uri(uri).LocalPath;
            if (string.IsNullOrEmpty(local) || Directory.Exists(local) || File.Exists(local)) return null;
            // A drive that is not there (an unplugged USB disk) does not mean the project is gone.
            var root = System.IO.Path.GetPathRoot(local);
            return root is { Length: > 0 } && Directory.Exists(root) ? local : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or UriFormatException or InvalidOperationException) { return null; }
    }
}
