using DevStorage.App;
using DevStorage.App.ViewModels;
using DevStorage.Core.Cleanup;
using DevStorage.Core.Models;
using DevStorage.Core.Scanning;

namespace DevStorage.Tests;

/// <summary>Leftovers here, through the view model, on generated folders only.</summary>
public sealed class TidyPanelTests
{
    private sealed class EmptyScanner : IKnownLocationScanner
    {
        public Task<IReadOnlyList<ScanResult>> ScanAsync(IProgress<ScanProgress>? progress = null, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<ScanResult>>([]);
    }

    private sealed class FakeClipboard : IClipboard { public void SetText(string text) { } }

    private sealed class Answer(bool yes) : IConfirmation
    {
        public int Calls { get; private set; }
        public bool Confirm(string title, string message) { Calls++; return yes; }
    }

    /// <summary>Removes the folder for real (it is a generated, empty one) and records it.</summary>
    private sealed class RecordingRecycler : IRecycler
    {
        public List<string> Recycled { get; } = [];
        public bool TryRecycle(string path) { Directory.Delete(path, recursive: true); Recycled.Add(path); return true; }
    }

    private static async Task<MainViewModel> MapAndFind(SandboxDirectory s, IConfirmation confirm, IRecycler recycler)
    {
        var vm = new MainViewModel(new EmptyScanner(), null, new FakeClipboard(), confirmation: confirm)
        {
            MapHistoryFolder = Path.Combine(Path.GetTempPath(), "ds-maphist-" + Guid.NewGuid().ToString("N")),
            LeftoverRecycler = recycler,
            TidyProtectedRoots = []
        };
        vm.SetDriveMapSize(600, 300);
        vm.SelectedMapDrive = s.Root;
        await vm.MapDriveCommand.ExecuteAsync(null);
        await vm.FindLeftoversHereCommand.ExecuteAsync(null);
        return vm;
    }

    [Fact]
    public async Task Leftovers_are_grouped_and_only_empty_folders_are_offered_for_removal()
    {
        using var s = new SandboxDirectory();
        s.CreateFile("photos/a.jpg", 100);
        Directory.CreateDirectory(Path.Combine(s.Root, "old project", "build", "out"));
        var download = s.CreateFile("film.mp4.crdownload", 300);
        File.SetLastWriteTimeUtc(download, DateTime.UtcNow.AddDays(-20));

        var vm = await MapAndFind(s, new Answer(true), new RecordingRecycler());

        Assert.Equal(["1 empty folder", "1 download that never finished"], vm.TidyGroups.Select(g => g.Summary));
        Assert.True(vm.HasEmptyFolders);
        Assert.Contains("Nothing was changed", vm.TidyStatus);
        Assert.True(File.Exists(download));
    }

    [Fact]
    public async Task Removing_asks_first_rechecks_each_folder_and_leaves_one_that_gained_a_file()
    {
        using var s = new SandboxDirectory();
        Directory.CreateDirectory(Path.Combine(s.Root, "empty-a"));
        Directory.CreateDirectory(Path.Combine(s.Root, "empty-b", "deep"));
        s.CreateFile("keep.txt", 10);

        // Saying no changes nothing.
        var no = new Answer(false);
        var recycler = new RecordingRecycler();
        var vm = await MapAndFind(s, no, recycler);
        await vm.RemoveEmptyFoldersCommand.ExecuteAsync(null);
        Assert.Equal(1, no.Calls);
        Assert.Empty(recycler.Recycled);

        // Saying yes, after one folder gained a file since it was found.
        var yes = new Answer(true);
        vm = await MapAndFind(s, yes, recycler);
        s.CreateFile(Path.Combine("empty-b", "deep", "new.txt"), 1);
        await vm.RemoveEmptyFoldersCommand.ExecuteAsync(null);

        Assert.Equal([Path.Combine(s.Root, "empty-a")], recycler.Recycled);
        Assert.True(File.Exists(Path.Combine(s.Root, "empty-b", "deep", "new.txt")));
        Assert.True(File.Exists(Path.Combine(s.Root, "keep.txt")));
        Assert.StartsWith("Moved 1 empty folder to the Recycle Bin. 1 was left", vm.TidyStatus);
    }
}
