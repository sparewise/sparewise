using DevStorage.Core.Analysis;

namespace DevStorage.Tests;

public sealed class OneDriveSpaceTests
{
    private const FileAttributes Reparse = FileAttributes.ReparsePoint | FileAttributes.Archive;
    private static readonly FileAttributes Pinned = (FileAttributes)0x00080000;
    private static readonly FileAttributes Unpinned = (FileAttributes)0x00100000;
    private static readonly FileAttributes RecallOnDataAccess = (FileAttributes)0x00400000;
    private static readonly DateTime Now = new(2026, 10, 1, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Each_state_windows_records_is_read_correctly()
    {
        Assert.Equal(CloudState.NotCloud, OneDriveSpace.StateOf(FileAttributes.Archive));
        Assert.Equal(CloudState.Downloaded, OneDriveSpace.StateOf(Reparse));
        Assert.Equal(CloudState.AlwaysKept, OneDriveSpace.StateOf(Reparse | Pinned));
        Assert.Equal(CloudState.OnlineOnly, OneDriveSpace.StateOf(Reparse | RecallOnDataAccess | Unpinned));
        Assert.Equal(CloudState.OnlineOnly, OneDriveSpace.StateOf(Reparse | FileAttributes.Offline));
    }

    [Fact]
    public void Only_downloaded_files_unchanged_for_a_month_are_offered_and_kept_files_are_left_alone()
    {
        var files = new (string, FileAttributes, long, DateTime)[]
        {
            (@"C:\OD\old-video.mp4", Reparse, 4_000, Now.AddDays(-90)),
            (@"C:\OD\old-photo.jpg", Reparse, 1_000, Now.AddDays(-40)),
            (@"C:\OD\working.docx", Reparse, 500, Now.AddDays(-2)),                     // in use
            (@"C:\OD\keep.pdf", Reparse | Pinned, 700, Now.AddDays(-300)),             // "Always keep on this device"
            (@"C:\OD\cloud.zip", Reparse | RecallOnDataAccess, 9_000, Now.AddDays(-300)) // already online-only
        };

        var report = OneDriveSpace.Analyse(@"C:\OD", files, Now);

        Assert.True(report.FilesOnDemand);
        Assert.Equal([@"C:\OD\old-video.mp4", @"C:\OD\old-photo.jpg"], report.CanFree.Select(f => f.Path));
        Assert.Equal(5_000, report.CanFreeBytes);
        Assert.Equal(6_200, report.DownloadedBytes);
        Assert.Equal(9_000, report.OnlineOnlyBytes);
        Assert.Equal(700, report.KeptOnPurposeBytes);
    }

    [Fact]
    public void Without_files_on_demand_nothing_is_offered()
    {
        var report = OneDriveSpace.Analyse(@"C:\OD", [(@"C:\OD\a.mp4", FileAttributes.Archive, 4_000, Now.AddDays(-90))], Now);

        Assert.False(report.FilesOnDemand);
        Assert.Empty(report.CanFree);
    }

    [Fact]
    public void Making_online_only_sets_unpinned_clears_pinned_and_rechecks_each_file_first()
    {
        var current = new Dictionary<string, FileAttributes>
        {
            [@"C:\OD\a.mp4"] = Reparse,
            [@"C:\OD\b.mp4"] = Reparse | Pinned,      // pinned since the list was made: left alone
            [@"C:\OD\c.mp4"] = Reparse
        };
        var set = new Dictionary<string, int>();
        var files = current.Keys.Select(p => new CloudFile(p, 1, Now.AddDays(-90))).ToList();

        var (done, failed) = OneDriveSpace.MakeOnlineOnly(files, p => current[p], (p, a) => { set[p] = a; return p != @"C:\OD\c.mp4"; });

        Assert.Equal(1, done);
        Assert.Equal([@"C:\OD\b.mp4", @"C:\OD\c.mp4"], failed);
        Assert.Equal((int)(Reparse | Unpinned), set[@"C:\OD\a.mp4"]);
        Assert.False(set.ContainsKey(@"C:\OD\b.mp4"));
    }

    [Fact]
    public void Reading_a_real_folder_lists_without_changing_anything()
    {
        using var s = new SandboxDirectory();
        var path = s.CreateFile("docs/a.txt", 100);
        var before = File.GetLastAccessTimeUtc(path);

        var report = OneDriveSpace.Analyse(s.Root, DateTime.UtcNow);

        Assert.False(report.FilesOnDemand);   // ordinary files are not cloud files
        Assert.Equal(100, report.DownloadedBytes);
        Assert.Equal(before, File.GetLastAccessTimeUtc(path));
    }
}
