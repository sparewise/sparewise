using DevStorage.Core.Analysis;
using DevStorage.Core.Engine;

namespace DevStorage.Tests;

/// <summary>Editors' state.vscdb.backup: offered only beside a live database, from 100 MB, and checked again at removal.</summary>
public sealed class EditorStateBackupsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "vscdb-" + Guid.NewGuid().ToString("N"));

    public void Dispose() { try { Directory.Delete(_root, true); } catch (IOException) { } }

    private string Storage(string editor, long backupBytes, bool live = true)
    {
        var folder = Path.Combine(_root, editor, "User", "globalStorage");
        Directory.CreateDirectory(folder);
        using (var f = File.Create(Path.Combine(folder, EditorStateBackups.BackupName))) f.SetLength(backupBytes);
        if (live) File.WriteAllText(Path.Combine(folder, EditorStateBackups.LiveName), "db");
        return folder;
    }

    [Fact]
    public void A_large_backup_beside_its_database_is_offered_and_rechecked()
    {
        var cursor = Storage("Cursor", 500);
        var found = Assert.Single(EditorStateBackups.Find([("Cursor", cursor)], fromBytes: 100));
        Assert.Equal(500, found.Bytes);
        var step = Removals.EditorBackupAt(found.Path, found.Bytes, "Cursor");
        Assert.True(RemovalRules.Default.Check(step, DateTime.UtcNow)!.CanDelete);
    }

    [Fact]
    public void Small_copies_copies_without_their_database_and_other_files_stay()
    {
        var small = Storage("Code", 50);
        var orphan = Storage("Windsurf", 500, live: false);
        Assert.Empty(EditorStateBackups.Find([("Code", small), ("Windsurf", orphan)], fromBytes: 100));
        Assert.False(EditorStateBackups.IsBackup(Path.Combine(orphan, EditorStateBackups.BackupName)));
        Assert.False(EditorStateBackups.IsBackup(Path.Combine(small, EditorStateBackups.LiveName)));   // the database itself never
    }
}
