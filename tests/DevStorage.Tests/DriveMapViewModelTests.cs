using DevStorage.App;
using DevStorage.App.ViewModels;
using DevStorage.Core.Models;
using DevStorage.Core.Scanning;

namespace DevStorage.Tests;

public sealed class DriveMapViewModelTests
{
    private sealed class EmptyScanner : IKnownLocationScanner
    {
        public Task<IReadOnlyList<ScanResult>> ScanAsync(IProgress<ScanProgress>? progress = null, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<ScanResult>>([]);
    }

    private sealed class FakeClipboard : IClipboard { public void SetText(string text) { } }

    /// <summary>Map history for one test, never the owner's data folder.</summary>
    private static string NoHistory() => Path.Combine(Path.GetTempPath(), "ds-maphist-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task Mapping_a_folder_lists_it_by_size_and_opening_a_folder_drills_in_and_back_up()
    {
        using var s = new SandboxDirectory();
        s.CreateFile("videos/clip.bin", 6000);
        s.CreateFile("videos/old/raw.bin", 4000);
        s.CreateFile("games/save.bin", 2000);
        s.CreateFile("note.txt", 100);

        var vm = new MainViewModel(new EmptyScanner(), null, new FakeClipboard()) { MapHistoryFolder = NoHistory(), Rights = () => MainViewModel.AdminRights.None };   // the folder walk, whatever rights the test runs with
        vm.SetDriveMapSize(600, 300);
        vm.SelectedMapDrive = s.Root;

        await vm.MapDriveCommand.ExecuteAsync(null);

        Assert.True(vm.HasDriveMap);
        Assert.Equal(["videos", "games"], vm.DriveRows.Select(r => r.Name));
        Assert.Equal("9.8 KB", vm.DriveRows[0].Size);   // 10,000 bytes
        // Tiles: two folders plus the files sitting directly in the root.
        Assert.Equal(3, vm.DriveTiles.Count);
        Assert.Contains(vm.DriveTiles, t => t.Folder is null && t.Name == "Files in this folder");
        Assert.Contains("Nothing was changed", vm.DriveMapStatus);

        vm.OpenMapFolderCommand.Execute(vm.DriveRows[0].Folder);
        Assert.Equal(["old"], vm.DriveRows.Select(r => r.Name));
        Assert.Equal(2, vm.DriveTrail.Count);

        vm.MapUpCommand.Execute(null);
        Assert.Single(vm.DriveTrail);
        Assert.Equal(2, vm.DriveRows.Count);
    }

    [Fact]
    public async Task Duplicates_are_found_in_the_open_folder_and_nothing_is_removed()
    {
        using var s = new SandboxDirectory();
        var bytes = new byte[1_500_000];
        new Random(7).NextBytes(bytes);
        foreach (var p in new[] { "Camera/IMG_1.jpg", "Backup/IMG_1.jpg" })
        {
            var full = Path.Combine(s.Root, p);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllBytes(full, bytes);
        }

        var vm = new MainViewModel(new EmptyScanner(), null, new FakeClipboard()) { SelectedMapDrive = s.Root, MapHistoryFolder = NoHistory() };
        await vm.MapDriveCommand.ExecuteAsync(null);
        await vm.FindDuplicatesHereCommand.ExecuteAsync(null);

        var row = Assert.Single(vm.DuplicateRows);
        Assert.Equal(2, row.Paths.Count);
        Assert.Contains("2 copies", row.Title);
        Assert.Contains("Nothing was changed", vm.DuplicatesHereStatus);
        Assert.All(row.Paths, p => Assert.True(File.Exists(p)));
    }

    [Fact]
    public async Task Largest_files_are_listed_and_filtered_by_kind_and_age()
    {
        using var s = new SandboxDirectory();
        var oldVideo = s.CreateFile("Videos/2019.mp4", 9000);
        File.SetLastWriteTimeUtc(oldVideo, DateTime.UtcNow.AddDays(-400));
        s.CreateFile("Videos/new.mp4", 7000);
        s.CreateFile("Downloads/tool.exe", 8000);

        var vm = new MainViewModel(new EmptyScanner(), null, new FakeClipboard()) { SelectedMapDrive = s.Root, MapHistoryFolder = NoHistory() };
        await vm.MapDriveCommand.ExecuteAsync(null);
        await vm.FindLargeFilesHereCommand.ExecuteAsync(null);

        Assert.Equal(["2019.mp4", "tool.exe", "new.mp4"], vm.LargeFileRows.Select(r => r.Name));

        vm.LargeFileKindIndex = 1;   // Videos
        Assert.Equal(["2019.mp4", "new.mp4"], vm.LargeFileRows.Select(r => r.Name));

        vm.LargeFileAgeIndex = 3;    // not changed for a year
        Assert.Equal(["2019.mp4"], vm.LargeFileRows.Select(r => r.Name));
        Assert.Contains("Nothing was changed", vm.LargeFilesStatus);
    }

    [Fact]
    public async Task Mapping_again_a_week_later_shows_what_grew_and_colours_it()
    {
        using var s = new SandboxDirectory();
        using var history = new SandboxDirectory();
        s.CreateFile("games/a.bin", 60 * 1024 * 1024);
        s.CreateFile("photos/a.bin", 60 * 1024 * 1024);
        var now = new DateTime(2026, 9, 1, 9, 0, 0, DateTimeKind.Utc);
        MainViewModel Map() => new(new EmptyScanner(), null, new FakeClipboard())
            { SelectedMapDrive = s.Root, MapHistoryFolder = history.Root, UtcNow = () => now };

        var first = Map();
        await first.MapDriveCommand.ExecuteAsync(null);
        Assert.False(first.CanShowGrowth);
        Assert.Contains("Map again in a few days", first.DriveMapStatus);
        Assert.DoesNotContain("since", first.DriveRows[0].Detail);

        s.CreateFile("games/b.bin", 80 * 1024 * 1024);
        now = now.AddDays(7);
        var second = Map();
        await second.MapDriveCommand.ExecuteAsync(null);

        Assert.True(second.CanShowGrowth);
        Assert.Contains("changed since the map of", second.DriveMapStatus);
        Assert.Contains("+80.0 MB since", second.DriveRows.Single(r => r.Name == "games").Detail);
        Assert.Contains("about the same since", second.DriveRows.Single(r => r.Name == "photos").Detail);

        second.SetDriveMapSize(800, 400);
        second.ShowGrowth = true;
        Assert.Equal("#FFA5AEBB", second.DriveTiles.Single(t => t.Name == "photos").Colour);   // unchanged: grey
        Assert.NotEqual("#FFA5AEBB", second.DriveTiles.Single(t => t.Name == "games").Colour);  // grew: warm
    }

    [Fact]
    public async Task Opening_a_known_folder_explains_it_and_an_unknown_one_shows_nothing()
    {
        using var s = new SandboxDirectory();
        s.CreateFile("shop/node_modules/react/index.js", 500);
        s.CreateFile("shop/notes/week1/a.txt", 100);
        var vm = new MainViewModel(new EmptyScanner(), null, new FakeClipboard()) { SelectedMapDrive = s.Root, MapHistoryFolder = NoHistory() };
        await vm.MapDriveCommand.ExecuteAsync(null);
        vm.OpenMapFolderCommand.Execute(vm.DriveRows.Single(r => r.Name == "shop").Folder);

        vm.OpenMapFolderCommand.Execute(vm.DriveRows.Single(r => r.Name == "notes").Folder);
        Assert.False(vm.HasFolderAbout);

        vm.MapUpCommand.Execute(null);
        vm.OpenMapFolderCommand.Execute(vm.DriveRows.Single(r => r.Name == "node_modules").Folder);
        Assert.True(vm.HasFolderAbout);
        Assert.Equal("Rebuilds itself", vm.FolderVerdictText);
        Assert.Contains("npm install", vm.FolderAboutText);
    }

    [Fact]
    public async Task Every_subfolder_is_listed_even_in_a_folder_with_hundreds()
    {
        // A folder like node_modules holds thousands; the smallest must still be reachable.
        using var s = new SandboxDirectory();
        for (var i = 0; i < 250; i++) s.CreateFile($"many/f{i:000}/a.bin", 10 + i);
        var vm = new MainViewModel(new EmptyScanner(), null, new FakeClipboard()) { SelectedMapDrive = s.Root, MapHistoryFolder = NoHistory() };
        await vm.MapDriveCommand.ExecuteAsync(null);

        vm.OpenMapFolderCommand.Execute(vm.DriveRows.Single(r => r.Name == "many").Folder);

        Assert.Equal(250, vm.DriveRows.Count);
        Assert.Equal("f000", vm.DriveRows[^1].Name);   // the smallest, last
    }

    [Fact]
    public async Task Mapping_changes_nothing_in_the_folder()
    {
        using var s = new SandboxDirectory();
        var file = s.CreateFile("a/b.bin", 3000);
        var old = new DateTime(2023, 5, 6, 7, 8, 9, DateTimeKind.Utc);
        File.SetLastAccessTimeUtc(file, old);
        var before = Directory.GetFileSystemEntries(s.Root, "*", SearchOption.AllDirectories).Order().ToList();

        var vm = new MainViewModel(new EmptyScanner(), null, new FakeClipboard()) { SelectedMapDrive = s.Root, MapHistoryFolder = NoHistory() };
        await vm.MapDriveCommand.ExecuteAsync(null);

        Assert.Equal(before, Directory.GetFileSystemEntries(s.Root, "*", SearchOption.AllDirectories).Order().ToList());
        Assert.Equal(old, File.GetLastAccessTimeUtc(file));
    }

    private sealed class Picker(string folder) : IFolderPicker { public string? PickFolder(string title) => folder; }

    [Fact]
    public async Task Map_a_folder_maps_just_that_folder_and_it_stays_in_the_list_when_drives_are_read_again()
    {
        using var s = new SandboxDirectory();
        s.CreateFile("share/projects/a.bin", 7000);
        var share = Path.Combine(s.Root, "share");
        var vm = new MainViewModel(new EmptyScanner(), null, new FakeClipboard(), folderPicker: new Picker(share))
        {
            MapHistoryFolder = NoHistory()
        };
        vm.SetDriveMapSize(600, 300);

        await vm.MapFolderCommand.ExecuteAsync(null);

        Assert.True(vm.HasDriveMap);
        Assert.Equal(share, vm.SelectedMapDrive);
        Assert.Equal(["projects"], vm.DriveRows.Select(r => r.Name));

        vm.Navigate(AppSection.DriveMap);   // reads the drives again, as opening the page does
        Assert.Contains(share, vm.MapDrives);
        Assert.Equal(share, vm.SelectedMapDrive);
        Assert.Contains(vm.MapDrives, d => Path.GetPathRoot(d) == d);   // this PC's drives are listed too
    }

    [Fact]
    public async Task Moving_is_offered_only_inside_the_person_s_own_folders_and_a_same_drive_place_is_refused()
    {
        using var s = new SandboxDirectory();
        s.CreateFile("Users/pat/Pictures/2019/trip/beach.jpg", 5_000);
        s.CreateFile("Users/pat/AppData/Local/App/cache/x.bin", 5_000);
        var pictures = Path.Combine(s.Root, "Users", "pat", "Pictures");
        var vm = new MainViewModel(new EmptyScanner(), null, new FakeClipboard(), folderPicker: new Picker(s.CreateDirectory("Card")))
        {
            SelectedMapDrive = s.Root,
            MapHistoryFolder = NoHistory(),
            PersonalFolders = () => [("Pictures", pictures)],
            DownloadsFolder = Path.Combine(s.Root, "Users", "pat", "Downloads")
        };
        await vm.MapDriveCommand.ExecuteAsync(null);
        FolderNode Open(params string[] names)
        {
            foreach (var n in names) vm.OpenMapFolderCommand.Execute(vm.DriveRows.Single(r => r.Name == n).Folder);
            return null!;
        }

        Open("Users", "pat", "AppData", "Local");
        Assert.False(vm.CanMoveOpenFolder);                 // app data: never
        vm.MapUpCommand.Execute(null); vm.MapUpCommand.Execute(null);
        Open("Pictures");
        Assert.False(vm.CanMoveOpenFolder);                 // the personal folder itself: Windows' own Location tab
        Open("2019");
        Assert.True(vm.CanMoveOpenFolder);

        await vm.MoveFolderToDriveCommand.ExecuteAsync(null);
        Assert.Contains("different drive", vm.DriveMapStatus);
        Assert.True(File.Exists(Path.Combine(pictures, "2019", "trip", "beach.jpg")));
        Assert.False(Directory.Exists(Path.Combine(s.Root, "Card", "2019")));
    }
}
