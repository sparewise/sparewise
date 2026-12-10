using DevStorage.Core.Analysis;

namespace DevStorage.Tests;

public sealed class BackupCheckTests
{
    private static readonly DateTime Now = new(2026, 10, 2, 12, 0, 0, DateTimeKind.Utc);

    private static readonly (string, string)[] Folders =
    [
        ("Desktop", @"C:\Users\pat\OneDrive\Desktop"),
        ("Documents", @"C:\Users\pat\OneDrive - School\Documents"),
        ("Pictures", @"C:\Users\pat\Pictures"),
        ("Videos", @"C:\Users\pat\Videos")
    ];

    private static readonly string[] OneDrive = [@"C:\Users\pat\OneDrive", @"C:\Users\pat\OneDrive - School"];

    [Fact]
    public void Folders_inside_OneDrive_are_backed_up_by_it_and_the_rest_are_not_seen_without_File_History()
    {
        var r = BackupCheck.Check(Folders, OneDrive, fileHistoryLastUtc: null, Now);

        Assert.Equal([BackupKind.OneDrive, BackupKind.OneDrive, BackupKind.NoneSeen, BackupKind.NoneSeen], r.Select(f => f.Kind));
    }

    [Fact]
    public void A_recent_File_History_backup_covers_the_folders_OneDrive_does_not()
    {
        var r = BackupCheck.Check(Folders, OneDrive, Now.AddDays(-3), Now);

        Assert.Equal(BackupKind.OneDrive, r[0].Kind);
        Assert.Equal(BackupKind.FileHistory, r[2].Kind);
        Assert.Equal(Now.AddDays(-3), r[2].LastBackupUtc);
    }

    [Fact]
    public void An_old_File_History_backup_or_a_lookalike_OneDrive_name_does_not_count()
    {
        var old = BackupCheck.Check(Folders, OneDrive, Now.AddDays(-45), Now);
        Assert.Equal(BackupKind.NoneSeen, old[2].Kind);

        // "OneDriveBackup" is not inside the "OneDrive" folder.
        var lookalike = BackupCheck.Check([("Pictures", @"C:\Users\pat\OneDriveBackup\Pictures")], [@"C:\Users\pat\OneDrive"], null, Now);
        Assert.Equal(BackupKind.NoneSeen, lookalike[0].Kind);
    }
}
