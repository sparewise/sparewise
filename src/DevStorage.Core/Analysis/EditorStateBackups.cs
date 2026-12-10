namespace DevStorage.Core.Analysis;

/// <summary>An editor's backup copy of its state database (chats, settings of the window state).</summary>
public sealed record EditorStateBackup(string Editor, string Path, long Bytes);

/// <summary>
/// VS Code and the editors built on it (Cursor, Windsurf, Antigravity) keep their state, including AI chat history,
/// in globalStorage\state.vscdb and a full second copy beside it, state.vscdb.backup, as a fallback. In Cursor the
/// database can reach many GB, so the copy doubles it (users report 30 GB and more). Only the copy is ever offered,
/// only while the live database is there, and it goes to the Recycle Bin, so it can be put back. The editor writes
/// a new copy when it needs one. File sizes only; nothing is opened.
/// </summary>
public static class EditorStateBackups
{
    public const string BackupName = "state.vscdb.backup";
    public const string LiveName = "state.vscdb";
    public const long ReportFromBytes = 100L * 1024 * 1024;

    /// <summary>Each editor's globalStorage folder under %AppData%.</summary>
    public static IReadOnlyList<(string Editor, string Folder)> DefaultFolders()
    {
        var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        return
        [
            ("Cursor", System.IO.Path.Combine(roaming, "Cursor", "User", "globalStorage")),
            ("VS Code", System.IO.Path.Combine(roaming, "Code", "User", "globalStorage")),
            ("VS Code Insiders", System.IO.Path.Combine(roaming, "Code - Insiders", "User", "globalStorage")),
            ("Windsurf", System.IO.Path.Combine(roaming, "Windsurf", "User", "globalStorage")),
            ("Antigravity", System.IO.Path.Combine(roaming, "Antigravity", "User", "globalStorage")),
        ];
    }

    /// <summary>Backup copies of 100 MB or more whose live database is beside them, largest first.</summary>
    public static IReadOnlyList<EditorStateBackup> Find(IReadOnlyList<(string Editor, string Folder)>? folders = null, long fromBytes = ReportFromBytes)
    {
        var found = new List<EditorStateBackup>();
        foreach (var (editor, folder) in folders ?? DefaultFolders())
        {
            var backup = new FileInfo(System.IO.Path.Combine(folder, BackupName));
            if (backup.Exists && backup.Length >= fromBytes && IsBackup(backup.FullName))
                found.Add(new EditorStateBackup(editor, backup.FullName, backup.Length));
        }
        return found.OrderByDescending(b => b.Bytes).ToList();
    }

    /// <summary>Checked again just before removal: the file is an editor's state backup and its live database is there.</summary>
    public static bool IsBackup(string path)
    {
        var file = new FileInfo(path);
        if (!file.Exists || (file.Attributes & FileAttributes.ReparsePoint) != 0) return false;
        if (!string.Equals(file.Name, BackupName, StringComparison.OrdinalIgnoreCase)) return false;
        if (!string.Equals(file.Directory?.Name, "globalStorage", StringComparison.OrdinalIgnoreCase)) return false;
        var live = new FileInfo(System.IO.Path.Combine(file.DirectoryName!, LiveName));
        return live.Exists && live.Length > 0;
    }
}
